using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Color = System.Drawing.Color;
using Rectangle = System.Drawing.Rectangle;
using Size = System.Drawing.Size;

namespace WatermarkTool.Core.Imaging
{
    /// <summary>
    /// 一张 32 位 RGBA 位图（**直通 alpha**，非预乘），内存布局为 R,G,B,A 逐字节。
    ///
    /// 为什么不用 System.Drawing.Bitmap 当主容器：
    ///   * GDI+ 的 alpha 合成行为在「半透明叠半透明」时与 Python Pillow 的
    ///     ``alpha_composite`` 并不完全等价，而本工具的「预览 = 输出」「图片 = PDF」
    ///     两条契约都要求逐像素可控；
    ///   * 按带合成（大图省内存）用裸字节数组实现最直接；
    ///   * 旋转 / 裁切 / 缩放全部集中在这里，上层不碰 GDI+。
    ///
    /// GDI+ 只用于一件事：把文字栅格化（<see cref="Imaging.TextBlockRenderer"/>）。
    /// </summary>
    public sealed class RgbaImage
    {
        public int Width { get; }
        public int Height { get; }

        /// <summary>RGBA 字节，行优先，长度 = Width * Height * 4。</summary>
        public byte[] Pixels { get; }

        public RgbaImage(int width, int height)
            : this(width, height, new byte[Math.Max(1, width) * Math.Max(1, height) * 4])
        {
        }

        public RgbaImage(int width, int height, byte[] pixels)
        {
            Width = Math.Max(1, width);
            Height = Math.Max(1, height);
            Pixels = pixels ?? throw new ArgumentNullException(nameof(pixels));
            if (Pixels.Length < Width * Height * 4)
                throw new ArgumentException("像素缓冲长度不足", nameof(pixels));
        }

        public static RgbaImage Transparent(int width, int height)
        {
            return new RgbaImage(width, height);
        }

        public RgbaImage Clone()
        {
            var copy = new byte[Width * Height * 4];
            Buffer.BlockCopy(Pixels, 0, copy, 0, copy.Length);
            return new RgbaImage(Width, Height, copy);
        }

        public int Index(int x, int y) => (y * Width + x) * 4;

        public Color GetPixel(int x, int y)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return Color.Transparent;
            var i = Index(x, y);
            return Color.FromArgb(Pixels[i + 3], Pixels[i], Pixels[i + 1], Pixels[i + 2]);
        }

        public void SetPixel(int x, int y, Color color)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return;
            var i = Index(x, y);
            Pixels[i] = color.R;
            Pixels[i + 1] = color.G;
            Pixels[i + 2] = color.B;
            Pixels[i + 3] = color.A;
        }

        /// <summary>整幅填成不透明底色。</summary>
        public RgbaImage Fill(Color color)
        {
            for (var i = 0; i < Pixels.Length; i += 4)
            {
                Pixels[i] = color.R;
                Pixels[i + 1] = color.G;
                Pixels[i + 2] = color.B;
                Pixels[i + 3] = color.A;
            }
            return this;
        }

        /// <summary>
        /// 把 <paramref name="src"/> 以 <b>直通 alpha 的 source-over</b> 合成到本图
        /// （左上角落在 dx,dy）。公式与 Pillow 的 <c>Image.alpha_composite</c> 一致：
        /// <code>
        /// outA = sa + da*(1-sa)
        /// outC = (srcC*sa + dstC*da*(1-sa)) / outA
        /// </code>
        /// 越界部分自动裁掉。
        /// </summary>
        public void Blit(RgbaImage src, int dx, int dy)
        {
            if (src == null) return;
            var x0 = Math.Max(0, dx);
            var y0 = Math.Max(0, dy);
            var x1 = Math.Min(Width, dx + src.Width);
            var y1 = Math.Min(Height, dy + src.Height);
            if (x1 <= x0 || y1 <= y0) return;

            for (var y = y0; y < y1; y++)
            {
                var sy = y - dy;
                var dstRow = y * Width * 4;
                var srcRow = sy * src.Width * 4;
                for (var x = x0; x < x1; x++)
                {
                    var sx = x - dx;
                    var si = srcRow + sx * 4;
                    var sa = src.Pixels[si + 3];
                    if (sa == 0) continue;
                    var di = dstRow + x * 4;
                    if (sa == 255)
                    {
                        Pixels[di] = src.Pixels[si];
                        Pixels[di + 1] = src.Pixels[si + 1];
                        Pixels[di + 2] = src.Pixels[si + 2];
                        Pixels[di + 3] = 255;
                        continue;
                    }

                    var da = Pixels[di + 3];
                    var srcA = sa / 255.0;
                    var dstA = da / 255.0;
                    var outA = srcA + dstA * (1.0 - srcA);
                    if (outA <= 0)
                    {
                        Pixels[di] = Pixels[di + 1] = Pixels[di + 2] = Pixels[di + 3] = 0;
                        continue;
                    }

                    Pixels[di] = (byte)Math.Round((src.Pixels[si] * srcA + Pixels[di] * dstA * (1.0 - srcA)) / outA);
                    Pixels[di + 1] = (byte)Math.Round((src.Pixels[si + 1] * srcA + Pixels[di + 1] * dstA * (1.0 - srcA)) / outA);
                    Pixels[di + 2] = (byte)Math.Round((src.Pixels[si + 2] * srcA + Pixels[di + 2] * dstA * (1.0 - srcA)) / outA);
                    Pixels[di + 3] = (byte)Math.Round(outA * 255.0);
                }
            }
        }

        /// <summary>裁到指定矩形（越界自动夹紧）。</summary>
        public RgbaImage Crop(Rectangle rect)
        {
            var x0 = Math.Max(0, rect.X);
            var y0 = Math.Max(0, rect.Y);
            var x1 = Math.Min(Width, rect.X + rect.Width);
            var y1 = Math.Min(Height, rect.Y + rect.Height);
            var w = Math.Max(1, x1 - x0);
            var h = Math.Max(1, y1 - y0);
            var dst = new RgbaImage(w, h);
            for (var y = 0; y < h; y++)
            {
                var srcOffset = ((y0 + y) * Width + x0) * 4;
                Buffer.BlockCopy(Pixels, srcOffset, dst.Pixels, y * w * 4, w * 4);
            }
            return dst;
        }

        /// <summary>alpha 通道的非零包围盒（等价于 Pillow 的 <c>getbbox()</c>）；全透明返回空。</summary>
        public Rectangle InkBounds()
        {
            int minX = Width, minY = Height, maxX = -1, maxY = -1;
            for (var y = 0; y < Height; y++)
            {
                var row = y * Width * 4;
                for (var x = 0; x < Width; x++)
                {
                    if (Pixels[row + x * 4 + 3] == 0) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
            if (maxX < minX || maxY < minY) return Rectangle.Empty;
            return new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }

        /// <summary>整幅拉伸到目标尺寸（LANCZOS3，与 Pillow 的 LANCZOS 同量级）。</summary>
        public RgbaImage Resize(int width, int height)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            if (width == Width && height == Height) return this;
            using (var image = ToImageSharp())
            using (var resized = image.Clone(ctx => ctx.Resize(width, height, KnownResamplers.Lanczos3)))
            {
                return FromImageSharp(resized);
            }
        }

        /// <summary>
        /// 顺时针旋转 <paramref name="degrees"/> 并按旋转后的包围盒扩展画布。
        /// 90 / 180 / 270 走**无损下标置换**，其它角度走 GDI+ 高质量插值。
        /// </summary>
        public RgbaImage RotateCw(double degrees)
        {
            var normalized = ((degrees % 360.0) + 360.0) % 360.0;
            if (normalized < 1e-6 || Math.Abs(normalized - 360.0) < 1e-6) return Clone();
            if (Math.Abs(normalized - 90.0) < 1e-6) return RotateCw90(this);
            if (Math.Abs(normalized - 180.0) < 1e-6) return RotateCw90(RotateCw90(this));
            if (Math.Abs(normalized - 270.0) < 1e-6) return RotateCw90(RotateCw90(RotateCw90(this)));

            var rad = normalized * Math.PI / 180.0;
            double cos = Math.Abs(Math.Cos(rad)), sin = Math.Abs(Math.Sin(rad));
            var nw = Math.Max(1, (int)Math.Ceiling(Width * cos + Height * sin));
            var nh = Math.Max(1, (int)Math.Ceiling(Width * sin + Height * cos));

            using (var src = ToGdiBitmap())
            using (var dst = new Bitmap(nw, nh, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(dst))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TranslateTransform(nw / 2f, nh / 2f);
                    g.RotateTransform((float)normalized);   // GDI+ 正角 = 屏幕坐标系里顺时针
                    g.TranslateTransform(-Width / 2f, -Height / 2f);
                    g.DrawImage(src, 0, 0, Width, Height);
                    g.ResetTransform();
                }
                return FromGdiBitmap(dst);
            }
        }

        private static RgbaImage RotateCw90(RgbaImage src)
        {
            var w = src.Height;
            var h = src.Width;
            var dst = new RgbaImage(w, h);
            for (var sy = 0; sy < src.Height; sy++)
            {
                for (var sx = 0; sx < src.Width; sx++)
                {
                    var dx = src.Height - 1 - sy;
                    var dy = sx;
                    var si = (sy * src.Width + sx) * 4;
                    var di = (dy * w + dx) * 4;
                    dst.Pixels[di] = src.Pixels[si];
                    dst.Pixels[di + 1] = src.Pixels[si + 1];
                    dst.Pixels[di + 2] = src.Pixels[si + 2];
                    dst.Pixels[di + 3] = src.Pixels[si + 3];
                }
            }
            return dst;
        }

        // -- 与其它图像容器的互转 ------------------------------------------

        public Bitmap ToGdiBitmap()
        {
            var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly,
                PixelFormat.Format32bppArgb);
            try
            {
                var stride = Math.Abs(data.Stride);
                var row = new byte[stride];
                for (var y = 0; y < Height; y++)
                {
                    Array.Clear(row, 0, row.Length);
                    var srcRow = y * Width * 4;
                    for (var x = 0; x < Width; x++)
                    {
                        row[x * 4 + 0] = Pixels[srcRow + x * 4 + 2];
                        row[x * 4 + 1] = Pixels[srcRow + x * 4 + 1];
                        row[x * 4 + 2] = Pixels[srcRow + x * 4 + 0];
                        row[x * 4 + 3] = Pixels[srcRow + x * 4 + 3];
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row, 0,
                        new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), row.Length);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return bmp;
        }

        public static RgbaImage FromGdiBitmap(Bitmap bmp)
        {
            var w = bmp.Width;
            var h = bmp.Height;
            var dst = new RgbaImage(w, h);
            if (bmp.PixelFormat != PixelFormat.Format32bppArgb && bmp.PixelFormat != PixelFormat.Format32bppPArgb)
            {
                using (var converted = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(converted))
                    {
                        g.Clear(Color.Transparent);
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.DrawImage(bmp, 0, 0, bmp.Width, bmp.Height);
                    }
                    return FromGdiBitmap(converted);
                }
            }

            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly,
                bmp.PixelFormat);
            try
            {
                var stride = Math.Abs(data.Stride);
                var row = new byte[stride];
                var premultiplied = bmp.PixelFormat == PixelFormat.Format32bppPArgb;
                for (var y = 0; y < h; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(
                        new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), row, 0, row.Length);
                    var dstRow = y * w * 4;
                    for (var x = 0; x < w; x++)
                    {
                        var b = row[x * 4 + 0];
                        var g2 = row[x * 4 + 1];
                        var r = row[x * 4 + 2];
                        var a = row[x * 4 + 3];
                        if (premultiplied && a > 0 && a < 255)
                        {
                            r = (byte)Math.Min(255, r * 255 / a);
                            g2 = (byte)Math.Min(255, g2 * 255 / a);
                            b = (byte)Math.Min(255, b * 255 / a);
                        }
                        dst.Pixels[dstRow + x * 4 + 0] = r;
                        dst.Pixels[dstRow + x * 4 + 1] = g2;
                        dst.Pixels[dstRow + x * 4 + 2] = b;
                        dst.Pixels[dstRow + x * 4 + 3] = a;
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return dst;
        }

        public SixLabors.ImageSharp.Image<Rgba32> ToImageSharp()
        {
            var image = SixLabors.ImageSharp.Image.LoadPixelData<Rgba32>(Pixels, Width, Height);
            return image;
        }

        public static RgbaImage FromImageSharp(SixLabors.ImageSharp.Image<Rgba32> image)
        {
            var dst = new RgbaImage(image.Width, image.Height);
            image.CopyPixelDataTo(dst.Pixels);
            return dst;
        }

        /// <summary>不透明底合成（JPEG / BMP / GIF 等无 alpha 格式用）。</summary>
        public RgbaImage Flatten(Color background)
        {
            var dst = new RgbaImage(Width, Height).Fill(Color.FromArgb(255, background.R, background.G, background.B));
            dst.Blit(this, 0, 0);
            for (var i = 3; i < dst.Pixels.Length; i += 4) dst.Pixels[i] = 255;
            return dst;
        }
    }
}
