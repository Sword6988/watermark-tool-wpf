using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using Size = System.Drawing.Size;
using Color = System.Drawing.Color;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using WatermarkTool.Core.Imaging;

namespace WatermarkTool.Core.Media
{
    /// <summary>
    /// 源图片带过来的、应随输出带回的元数据。
    ///
    /// 丢掉 DPI 会让 300dpi 的扫描件输出后打印尺寸放大 4 倍；丢掉 ICC 会偏色。
    /// </summary>
    public sealed class ImageMeta
    {
        public ExifProfile Exif { get; set; }
        public IccProfile Icc { get; set; }
        public int? DpiX { get; set; }
        public int? DpiY { get; set; }

        /// <summary>ICC 只在源色彩模式可直传时保留（CMYK 的 profile 塞进 RGB 输出是错误标注）。</summary>
        public bool IccSafe { get; set; } = true;
    }

    /// <summary>图片读写（ImageSharp，纯托管，支持 WebP / TIFF / GIF 等）。</summary>
    public static class ImageIO
    {
        /// <summary>输出编码器支持写 DPI / ICC 的格式。</summary>
        public static readonly HashSet<string> MetaSaveExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".webp", ".tif", ".tiff",
        };

        /// <summary>懒解码的头部信息（只开文件、不常驻像素的替代方案：一次读到内存）。</summary>
        public sealed class LoadedImage
        {
            public RgbaImage Image;
            public ImageMeta Meta;
            public int FrameCount;
            public Size PixelSize;
        }

        /// <summary>
        /// BigTIFF（64 位偏移的 TIFF 扩展，魔数 <c>0x2B</c>）在 ImageSharp 2.1.11 的解码器里
        /// 有「IFD 条目数按 64 位读取、截断后既不推进流也不退出循环」的死循环
        /// （GHSA-wmxv-xphr-5c9g / CVE-2026-106116，修复版 3.2.0 无 net48 程序集）。
        /// 实测一个 24 字节的畸形 BigTIFF 就能让 <c>Image.Load</c> 无限期不返回；
        /// 解码发生在重试循环内部，取消令牌插不进去，界面表现为卡死。
        ///
        /// 只能按魔数在入口挡掉：扫描仪 / 相机 / 系统打印基本不产 BigTIFF（单文件 &lt; 4 GB
        /// 的经典 TIFF 足够覆盖），代价接近零。
        /// </summary>
        public static bool IsBigTiff(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    var head = new byte[4];
                    if (stream.Read(head, 0, head.Length) < head.Length) return false;
                    return (head[0] == 0x49 && head[1] == 0x49 && head[2] == 0x2B && head[3] == 0x00)
                           || (head[0] == 0x4D && head[1] == 0x4D && head[2] == 0x00 && head[3] == 0x2B);
                }
            }
            catch
            {
                // 读不了就不下结论：让下游按原样尝试并抛它自己的错误
                return false;
            }
        }

        public static LoadedImage Load(string path)
        {
            if (IsBigTiff(path))
                throw new NotSupportedException(
                    "不支持 BigTIFF（64 位 TIFF 扩展）：当前 .NET Framework 版的解码器对该格式存在死循环缺陷，" +
                    "请另存为普通 TIFF 或 PNG 后重试");

            using (var image = SixLabors.ImageSharp.Image.Load<Rgba32>(path))
            {
                var meta = new ImageMeta();
                var frames = image.Frames.Count;
                var info = image.Metadata;

                meta.Icc = info.IccProfile;
                var dpiX = ReadDpi(info.HorizontalResolution);
                var dpiY = ReadDpi(info.VerticalResolution);
                meta.DpiX = dpiX;
                meta.DpiY = dpiY;

                var exif = info.ExifProfile;
                if (exif != null)
                {
                    var orientation = exif.GetValue(ExifTag.Orientation);
                    if (orientation != null && orientation.Value >= 2 && orientation.Value <= 8)
                    {
                        image.Mutate(x => x.AutoOrient());
                        // 转正后方向标签失效，改成 1（正常），否则看图软件会再转一次
                        exif.SetValue(ExifTag.Orientation, (ushort)1);
                    }
                    meta.Exif = exif;
                }

                var frame = frames > 1 ? image.Frames.CloneFrame(0) : image.Clone();
                try
                {
                    var rgba = RgbaImage.FromImageSharp(frame);
                    return new LoadedImage
                    {
                        Image = rgba,
                        Meta = meta,
                        FrameCount = Math.Max(1, frames),
                        PixelSize = new Size(rgba.Width, rgba.Height),
                    };
                }
                finally
                {
                    if (frames > 1) frame.Dispose();
                }
            }
        }

        private static int? ReadDpi(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return null;
            var rounded = (int)Math.Round(value);
            // 非正数与本机默认值都不算「源图真分辨率」：写进输出反而会造成荒谬的打印尺寸
            if (rounded < 8 || rounded > 100000) return null;
            return rounded;
        }

        /// <summary>
        /// 按输出扩展名保存（有损 / 无 alpha 格式先压平到白底）。
        /// 元数据写不进去时会**逐个剥离后重试**：水印是主产物，元数据是附加项。
        /// </summary>
        public static void Save(RgbaImage image, string dst, ImageMeta meta)
        {
            var ext = Path.GetExtension(dst).ToLowerInvariant();
            var opaque = ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".gif";
            var source = opaque ? image.Flatten(Color.White) : image;

            using (var img = source.ToImageSharp())
            {
                ApplyMeta(img, ext, meta);
                try
                {
                    img.Save(dst, EncoderFor(ext));
                    return;
                }
                catch (Exception first)
                {
                    if (!StripAndRetry(img, dst, ext))
                        throw new IOException(
                            "保存失败（" + Path.GetFileName(dst) + "）：目标路径不可写、磁盘已满或该格式不支持当前像素模式｜"
                            + first.GetType().Name + ": " + first.Message, first);
                }
            }
        }

        private static void ApplyMeta(SixLabors.ImageSharp.Image<Rgba32> img, string ext, ImageMeta meta)
        {
            if (meta == null) return;
            if (meta.Exif != null && ext != ".bmp" && ext != ".gif") img.Metadata.ExifProfile = meta.Exif;
            if (meta.Icc != null && meta.IccSafe && MetaSaveExts.Contains(ext)) img.Metadata.IccProfile = meta.Icc;
            if (meta.DpiX.HasValue && meta.DpiY.HasValue && MetaSaveExts.Contains(ext))
            {
                img.Metadata.HorizontalResolution = meta.DpiX.Value;
                img.Metadata.VerticalResolution = meta.DpiY.Value;
            }
        }

        private static bool StripAndRetry(SixLabors.ImageSharp.Image<Rgba32> img, string dst, string ext)
        {
            foreach (var step in new[] { "exif", "icc", "dpi" })
            {
                try
                {
                    switch (step)
                    {
                        case "exif": img.Metadata.ExifProfile = null; break;
                        case "icc": img.Metadata.IccProfile = null; break;
                        default:
                            img.Metadata.HorizontalResolution = 96;
                            img.Metadata.VerticalResolution = 96;
                            break;
                    }
                    img.Save(dst, EncoderFor(ext));
                    return true;
                }
                catch
                {
                    // 继续剥下一项
                }
            }
            return false;
        }

        private static IImageEncoder EncoderFor(string ext)
        {
            switch (ext)
            {
                case ".jpg":
                case ".jpeg":
                    return new JpegEncoder { Quality = 95 };
                case ".bmp":
                    return new BmpEncoder();
                case ".gif":
                    return new GifEncoder();
                case ".webp":
                    return new WebpEncoder { Quality = 95 };
                case ".tif":
                case ".tiff":
                    return new TiffEncoder();
                default:
                    return new PngEncoder { ColorType = PngColorType.RgbWithAlpha };
            }
        }
    }
}
