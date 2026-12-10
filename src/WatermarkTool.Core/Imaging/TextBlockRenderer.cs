using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using WatermarkTool.Core.Fonts;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.Core.Imaging
{
    /// <summary>
    /// 把「多行文字」栅格化成一张旋转后的透明 RGBA 块。
    ///
    /// 用 GDI+ 而不是 PIL 等价物：Windows 上 GDI+ 就是系统的字形栅格器，
    /// 能直接用**已安装系统字体**的家族名绘制，且能精确控制抗锯齿与旋转插值。
    ///
    /// 与 Python 原实现逐项对应：
    ///   * 行高 = 字体的 ascent + descent（GDI+ 的 <c>Font.Height</c>）；
    ///   * 行距 = <c>LineSpacing(1.15)</c>；
    ///   * 块内边距 = <c>max(2, round(行高 * 0.08))</c>，只为避开旋转重采样在块边缘的裁切；
    ///   * 旋转角**顺时针为正**（与界面圆盘一致）。
    /// </summary>
    public static class TextBlockRenderer
    {
        /// <summary>单个水印块旋转后的包围盒像素上限，防极端参数把内存打死。</summary>
        public const double MaxBlockPixels = 165_000_000;

        private static readonly object MeasureLock = new object();

        /// <summary>块过大时抛出（消息面向用户，可直接显示）。</summary>
        public sealed class BlockTooLargeException : Exception
        {
            public BlockTooLargeException(string message) : base(message) { }
        }

        /// <summary>
        /// 渲染一个水印块。
        /// </summary>
        /// <param name="lines">按换行拆好的文本行。</param>
        /// <param name="fontFamily">字体家族名（英文原名，GDI+ 认这个名字）。</param>
        /// <param name="sizePx">字号（像素）。</param>
        /// <param name="angleDeg">旋转角，顺时针为正。</param>
        /// <param name="color">文字颜色。</param>
        /// <param name="opacity">不透明度 0.05–1.0（决定 alpha）。</param>
        public static RgbaImage Render(string[] lines, string fontFamily, double sizePx,
            double angleDeg, Color color, double opacity)
        {
            var size = Math.Max(1.0, sizePx);
            var safeLines = (lines == null || lines.Length == 0) ? new[] { SpecDefaults.Text } : lines;
            var alpha = (int)Math.Round(SpecMath.Clamp(opacity, 0.0, 1.0) * 255.0);
            var rgba = Color.FromArgb(alpha, color.R, color.G, color.B);

            using (var font = FontCatalog.CreateFont(fontFamily, (float)size))
            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                fmt.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                fmt.Trimming = StringTrimming.None;
                fmt.Alignment = StringAlignment.Near;
                fmt.LineAlignment = StringAlignment.Near;

                var lineHeight = Math.Max(1f, font.Height > 0 ? font.Height : size * 1.4f);
                var extra = lineHeight * Math.Max(0.0, SpecDefaults.LineSpacing - 1.0);
                var count = Math.Max(1, safeLines.Length);

                var widths = new List<float>(count);
                using (var measureBmp = new Bitmap(1, 1, PixelFormat.Format32bppArgb))
                using (var measureG = Graphics.FromImage(measureBmp))
                {
                    measureG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    lock (MeasureLock)
                    {
                        foreach (var line in safeLines)
                            widths.Add(measureG.MeasureString(line ?? string.Empty, font, int.MaxValue, fmt).Width);
                    }
                }
                var textWidth = widths.Count == 0 ? 1.0 : Math.Max(1.0, widths.Max());
                var textHeight = lineHeight * count + extra * (count - 1);

                var blockPad = Math.Max(2, (int)Math.Round(lineHeight * 0.08));
                var width = Math.Max(1, (int)Math.Ceiling(textWidth) + blockPad * 2);
                var height = Math.Max(1, (int)Math.Ceiling(textHeight) + blockPad * 2);

                var pixels = RotatedPixelEstimate(width, height, angleDeg);
                if (pixels > MaxBlockPixels)
                {
                    throw new BlockTooLargeException(
                        "水印块过大（旋转后需要约 " + (pixels / 1e6).ToString("F0") + " 百万像素，上限 "
                        + (MaxBlockPixels / 1e6).ToString("F0")
                        + " 百万）：文字太长或字号太大，请减少文字、增加行数换行，或降低字号");
                }

                using (var canvas = new Bitmap(width, height, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(canvas))
                    {
                        g.Clear(Color.Transparent);
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (var brush = new SolidBrush(rgba))
                        {
                            var y = (float)blockPad;
                            foreach (var line in safeLines)
                            {
                                g.DrawString(line ?? string.Empty, font, brush,
                                    new PointF(blockPad, y), fmt);
                                y += (float)(lineHeight + extra);
                            }
                        }
                    }

                    var block = RgbaImage.FromGdiBitmap(canvas);
                    if (Math.Abs(angleDeg) > 1e-6) block = block.RotateCw(angleDeg);
                    return block;
                }
            }
        }

        /// <summary>解析估算 <c>rotate(expand=True)</c> 后的包围盒像素数。</summary>
        public static double RotatedPixelEstimate(int width, int height, double angleDeg)
        {
            var rad = angleDeg * Math.PI / 180.0;
            double cos = Math.Abs(Math.Cos(rad)), sin = Math.Abs(Math.Sin(rad));
            return (width * cos + height * sin) * (width * sin + height * cos);
        }
    }
}
