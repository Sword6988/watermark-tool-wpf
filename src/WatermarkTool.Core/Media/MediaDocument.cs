using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using PdfiumViewer;
using PdfSharp.Pdf.IO;
using WatermarkTool.Core.Imaging;

namespace WatermarkTool.Core.Media
{
    public enum MediaKind
    {
        Image,
        Pdf,
    }

    /// <summary>PDF 设有**打开口令**（用户口令），读不到任何页面内容。</summary>
    public sealed class PasswordRequiredException : Exception
    {
        public PasswordRequiredException(string message) : base(message) { }
    }

    /// <summary>
    /// 一个待处理的文件（图片或 PDF）。
    ///
    /// 图片的「页面坐标系」= 像素；PDF 的「页面坐标系」= 点（pt，**视觉尺寸**，即已应用 /Rotate）。
    /// <see cref="ReadPath"/> 是实际读取路径（加密文件解密后指向临时明文）；输出命名
    /// 一律用 <see cref="Path"/>。
    /// </summary>
    public sealed class MediaDocument : IDisposable
    {
        private readonly object _gate = new object();
        private readonly List<SizeF> _mediaSizes = new List<SizeF>();
        private readonly List<int> _rotations = new List<int>();
        private RgbaImage _image;
        private PdfDocument _pdf;
        private bool _disposed;

        /// <summary>
        /// 区分「真的是打开口令」与「环境 / 文件层面的其它失败」。
        /// 后者（native 组件缺失、程序集从内存加载导致位置为空、文件损坏、IO 错误）
        /// 必须原样上抛，不能伪装成密码提示。判定会向内检查 <see cref="Exception.InnerException"/>，
        /// 但环境 / 文件类异常的排除规则在内层同样生效。
        /// </summary>
        private static bool IsPasswordRelated(Exception ex)
        {
            if (ex == null) return false;
            if (ex is TypeInitializationException || ex is DllNotFoundException
                || ex is BadImageFormatException || ex is FileNotFoundException
                || ex is IOException || ex is UnauthorizedAccessException)
                return false;

            var msg = ex.Message ?? string.Empty;
            var hit = msg.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0
                      || msg.IndexOf("口令", StringComparison.Ordinal) >= 0
                      || msg.IndexOf("密码", StringComparison.Ordinal) >= 0
                      || msg.IndexOf("encrypted", StringComparison.OrdinalIgnoreCase) >= 0;
            if (hit) return true;

            // pdfium / CLR 有时把真正的口令错误包在外层异常里，外层只剩笼统描述。
            // 继续向内看，但上面那排环境 / 文件类异常的排除规则不放宽：
            // 递归进去仍会先做类型判断，不会把 native 加载失败又误判成口令问题。
            return ex.InnerException != null && IsPasswordRelated(ex.InnerException);
        }

        public MediaDocument(string path, string readPath = null)
        {
            Path = path ?? throw new ArgumentNullException(nameof(path));
            ReadPath = string.IsNullOrEmpty(readPath) ? path : readPath;
            Kind = MediaCatalog.KindOf(Path);
            if (Kind == null) throw new ArgumentException("不支持的文件类型：" + Path);

            Meta = new ImageMeta();
            FrameCount = 1;

            if (Kind == MediaKind.Pdf)
            {
                try
                {
                    _pdf = PdfDocument.Load(ReadPath);
                }
                catch (Exception first)
                {
                    // 只有确证是口令问题才走下面这条分支。native 库加载失败、文件损坏、
                    // 磁盘 IO 错误过去都会被套上「该 PDF 设有打开口令」，用户完全被误导；
                    // 单文件版首次暴露了这个误报，这里一律原样上抛。
                    if (!IsPasswordRelated(first)) throw;

                    // 先试空口令：只设了**所有者口令**（限制打印 / 编辑但允许打开）的 PDF 也能读，
                    // 不能误杀。仍然失败且仍是口令问题才判定为「需要打开口令」。
                    try
                    {
                        _pdf = PdfDocument.Load(ReadPath, string.Empty);
                    }
                    catch (Exception second)
                    {
                        if (IsPasswordRelated(second))
                            throw new PasswordRequiredException(
                                "该 PDF 设有打开口令，需要密码才能读取 —— 请先用其它工具解除口令保护，再添加此文件"
                                + "（原始错误：" + second.Message + "）");
                        throw new InvalidDataException("无法读取 PDF：" + second.Message, second);
                    }
                }

                PageCount = _pdf.PageCount;
                if (PageCount <= 0) throw new InvalidOperationException("文件不含任何页面（0 页）");
                ReadPageGeometry();
            }
            else
            {
                var loaded = ImageIO.Load(ReadPath);
                _image = loaded.Image;
                Meta = loaded.Meta;
                FrameCount = loaded.FrameCount;
                PageCount = 1;
            }
        }

        /// <summary>原路径（输出命名与文件列表用）。</summary>
        public string Path { get; }

        /// <summary>实际读取路径（加密文件解密后的临时明文）。</summary>
        public string ReadPath { get; }

        public MediaKind? Kind { get; }

        public int PageCount { get; }

        /// <summary>多帧图（动画 GIF / 多页 TIFF）的总帧数；PDF 恒为 1。</summary>
        public int FrameCount { get; }

        public ImageMeta Meta { get; }

        public bool IsPdf => Kind == MediaKind.Pdf;

        /// <summary>
        /// 读每页的 MediaBox 与 /Rotate（PDFsharp 只解析结构，不解码页面内容）。
        ///
        /// 为什么需要：pdfium 的 <c>Render</c> **不会**自动应用 /Rotate，必须由调用方把
        /// rotate 参数传进去。否则「视觉是 842×595 的页」会被按 595×842 栅格化后横向
        /// 拉伸，预览的水印网格与页面内容对不上。
        /// </summary>
        private void ReadPageGeometry()
        {
            try
            {
                using (var doc = PdfSharp.Pdf.IO.PdfReader.Open(ReadPath, PdfDocumentOpenMode.InformationOnly))
                {
                    foreach (var page in doc.Pages)
                    {
                        var box = page.MediaBox;
                        _mediaSizes.Add(new SizeF((float)box.Width, (float)box.Height));
                        _rotations.Add(((page.Rotate % 360) + 360) % 360);
                    }
                }
            }
            catch
            {
                // 解析失败就退回 pdfium 报告的尺寸（没有旋转补偿，但至少能显示）
                _mediaSizes.Clear();
                _rotations.Clear();
            }

            if (_mediaSizes.Count < PageCount)
            {
                try
                {
                    var sizes = _pdf.PageSizes;
                    for (var i = _mediaSizes.Count; i < PageCount && i < sizes.Count; i++)
                    {
                        _mediaSizes.Add(new SizeF(sizes[i].Width, sizes[i].Height));
                        _rotations.Add(0);
                    }
                }
                catch
                {
                    // 尺寸拿不到就不填，PageSize 会退回 pdfium 的 PageSizes
                }
            }
        }

        /// <summary>页面**视觉**尺寸（PDF = 点；图片 = 像素）。已应用 /Rotate。</summary>
        public SizeF PageSize(int index = 0)
        {
            ThrowIfDisposed();
            if (!IsPdf)
            {
                var img = EnsureImage();
                return new SizeF(img.Width, img.Height);
            }
            CheckIndex(index);
            if (index < _mediaSizes.Count)
            {
                var media = _mediaSizes[index];
                var rot = _rotations[index];
                var swap = rot == 90 || rot == 270;
                return swap
                    ? new SizeF(media.Height, media.Width)
                    : new SizeF(media.Width, media.Height);
            }
            return _pdf.PageSizes[index];
        }

        /// <summary>页面 MediaBox 尺寸（未应用旋转）。</summary>
        public SizeF PageMediaSize(int index = 0)
        {
            ThrowIfDisposed();
            if (!IsPdf || index >= _mediaSizes.Count) return PageSize(index);
            return _mediaSizes[index];
        }

        /// <summary>页面 /Rotate（0/90/180/270）。</summary>
        public int PageRotation(int index = 0)
        {
            if (!IsPdf) return 0;
            CheckIndex(index);
            return index < _rotations.Count ? _rotations[index] : 0;
        }

        /// <summary>
        /// 取该页位图（RGBA）。图片返回原图；PDF 按 dpi 栅格化（**带上 /Rotate**，
        /// 因此返回图与 <see cref="PageSize"/> 的宽高比一致）。
        /// </summary>
        public RgbaImage PageImage(int index = 0, int dpi = 150)
        {
            ThrowIfDisposed();
            if (!IsPdf) return EnsureImage().Clone();

            CheckIndex(index);
            var safeDpi = Math.Max(20, Math.Min(600, dpi));
            var visual = PageSize(index);
            var w = Math.Max(1, (int)Math.Round(visual.Width * safeDpi / 72.0));
            var h = Math.Max(1, (int)Math.Round(visual.Height * safeDpi / 72.0));
            var rotation = ToPdfRotation(PageRotation(index));
            using (var rendered = _pdf.Render(index, w, h, safeDpi, safeDpi, rotation, PdfRenderFlags.None))
            using (var bitmap = rendered as Bitmap ?? new Bitmap(rendered))
            {
                return RgbaImage.FromGdiBitmap(bitmap);
            }
        }

        private static PdfRotation ToPdfRotation(int rotate)
        {
            switch (((rotate % 360) + 360) % 360)
            {
                case 90: return PdfRotation.Rotate90;
                case 180: return PdfRotation.Rotate180;
                case 270: return PdfRotation.Rotate270;
                default: return PdfRotation.Rotate0;
            }
        }

        private void CheckIndex(int index)
        {
            if (index < 0 || index >= PageCount) throw new ArgumentOutOfRangeException(nameof(index));
        }

        private RgbaImage EnsureImage()
        {
            lock (_gate)
            {
                if (_image != null) return _image;
                var loaded = ImageIO.Load(ReadPath);
                _image = loaded.Image;
                return _image;
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MediaDocument));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _image = null;
            if (_pdf != null)
            {
                try { _pdf.Dispose(); }
                finally { _pdf = null; }
            }
        }
    }

    /// <summary>文件类型识别与输出路径规划。</summary>
    public static class MediaCatalog
    {
        public static readonly HashSet<string> ImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff", ".gif",
        };

        public static readonly HashSet<string> PdfExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf",
        };

        public static string ExtOf(string path)
        {
            return string.IsNullOrEmpty(path) ? string.Empty : System.IO.Path.GetExtension(path).ToLowerInvariant();
        }

        public static MediaKind? KindOf(string path)
        {
            var ext = ExtOf(path);
            if (ImageExts.Contains(ext)) return MediaKind.Image;
            if (PdfExts.Contains(ext)) return MediaKind.Pdf;
            return null;
        }

        public static bool IsSupported(string path) => KindOf(path) != null;

        /// <summary>若目标路径已存在，追加 (1) / (2) … 直到不冲突。</summary>
        public static string UniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            var dir = System.IO.Path.GetDirectoryName(path) ?? string.Empty;
            var root = System.IO.Path.GetFileNameWithoutExtension(path);
            var ext = System.IO.Path.GetExtension(path);
            for (var i = 1; i < 100000; i++)
            {
                var candidate = System.IO.Path.Combine(dir, root + "(" + i + ")" + ext);
                if (!File.Exists(candidate)) return candidate;
            }
            throw new IOException("无法为输出文件生成唯一名称：" + path);
        }

        /// <summary>规划输出路径：默认同目录 + 后缀，**绝不覆盖原文件**。</summary>
        public static string PlanOutput(string src, string outDir, string suffix = Spec.SpecDefaults.Suffix)
        {
            var safeSuffix = Spec.SpecMath.SafeSuffix(suffix);
            var directory = string.IsNullOrEmpty(outDir)
                ? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(src))
                : outDir;
            if (string.IsNullOrEmpty(directory)) directory = Environment.CurrentDirectory;
            Directory.CreateDirectory(directory);
            var root = System.IO.Path.GetFileNameWithoutExtension(src);
            var ext = System.IO.Path.GetExtension(src);
            return UniquePath(System.IO.Path.Combine(directory, root + safeSuffix + ext));
        }
    }
}
