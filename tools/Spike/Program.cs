using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SixLabors.ImageSharp.PixelFormats;

namespace Spike
{
    internal static class Program
    {
        private static readonly string Out = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "spike-out");

        private static void Main()
        {
            Directory.CreateDirectory(Out);
            try { TestImageSharp(); } catch (Exception e) { Console.WriteLine("[FAIL] imagesharp: " + e); }
            try { TestGdiText(); } catch (Exception e) { Console.WriteLine("[FAIL] gdi-text: " + e); }
            string pdf = null;
            try { pdf = TestPdfsharp(); } catch (Exception e) { Console.WriteLine("[FAIL] pdfsharp: " + e); }
            if (pdf != null)
            {
                try { TestPdfium(pdf); } catch (Exception e) { Console.WriteLine("[FAIL] pdfium: " + e); }
            }
        }

        private static void TestImageSharp()
        {
            string webp = Path.Combine(Out, "t.webp");
            using (var img = new SixLabors.ImageSharp.Image<Rgba32>(64, 48))
            {
                img[10, 10] = new Rgba32(211, 47, 47, 77);
                SixLabors.ImageSharp.ImageExtensions.SaveAsWebp(img, webp);
            }
            using (var back = SixLabors.ImageSharp.Image.Load<Rgba32>(webp))
            {
                var px = back[10, 10];
                Console.WriteLine($"[OK] imagesharp webp {back.Width}x{back.Height} px=({px.R},{px.G},{px.B},{px.A})");
            }
        }

        private static void TestGdiText()
        {
            const string family = "Microsoft YaHei";
            using (var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (var font = new Font(family, 40f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
                {
                    fmt.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                    var size = g.MeasureString("机密文件", font, int.MaxValue, fmt);
                    g.DrawString("机密文件", font, Brushes.Red, new System.Drawing.PointF(10, 10), fmt);
                    Console.WriteLine($"[OK] gdi-text font={font.Name} measure={size.Width:F1}x{size.Height:F1} height={font.Height}");
                }

                var rad = 30.0 * Math.PI / 180.0;
                double cos = Math.Abs(Math.Cos(rad)), sin = Math.Abs(Math.Sin(rad));
                int nw = (int)Math.Ceiling(bmp.Width * cos + bmp.Height * sin);
                int nh = (int)Math.Ceiling(bmp.Width * sin + bmp.Height * cos);
                using (var dst = new Bitmap(nw, nh, PixelFormat.Format32bppArgb))
                using (var dg = Graphics.FromImage(dst))
                {
                    dg.Clear(System.Drawing.Color.Transparent);
                    dg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    dg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    dg.TranslateTransform(nw / 2f, nh / 2f);
                    dg.RotateTransform(-30f);
                    dg.TranslateTransform(-bmp.Width / 2f, -bmp.Height / 2f);
                    dg.DrawImage(bmp, 0, 0, bmp.Width, bmp.Height);
                    dg.ResetTransform();
                    Console.WriteLine($"[OK] gdi-rotate {bmp.Width}x{bmp.Height} -> {nw}x{nh}");
                    dst.Save(Path.Combine(Out, "rot.png"), ImageFormat.Png);
                }
            }
        }

        private static string TestPdfsharp()
        {
            string png = Path.Combine(Out, "layer.png");
            using (var layer = new SixLabors.ImageSharp.Image<Rgba32>(595, 842, new Rgba32(0, 0, 0, 0)))
            {
                for (int y = 100; y < 300; y++)
                    for (int x = 100; x < 400; x++)
                        layer[x, y] = new Rgba32(211, 47, 47, 77);
                SixLabors.ImageSharp.ImageExtensions.SaveAsPng(layer, png);
            }

            string pdfPath = Path.Combine(Out, "out.pdf");
            var doc = new PdfDocument();
            doc.Version = 14; // transparency requires PDF 1.4
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(595);
            page.Height = XUnit.FromPoint(842);
            using (var gfx = XGraphics.FromPdfPage(page))
            using (var stream = File.OpenRead(png))
            {
                var ximg = XImage.FromStream(stream);
                gfx.DrawImage(ximg, 0, 0, 595, 842);
            }
            doc.Save(pdfPath);
            Console.WriteLine("[OK] pdfsharp saved " + pdfPath + " size=" + new FileInfo(pdfPath).Length);
            return pdfPath;
        }

        private static void TestPdfium(string pdfPath)
        {
            using (var doc = PdfiumViewer.PdfDocument.Load(pdfPath))
            {
                Console.WriteLine($"[OK] pdfium pages={doc.PageCount} size={doc.PageSizes[0]}");
                using (var img = doc.Render(0, 72, 72, false))
                using (var bmp = new Bitmap(img))
                {
                    var white = bmp.GetPixel(50, 50);
                    var inked = bmp.GetPixel(200, 200);
                    Console.WriteLine($"[ALPHA] white=({white.R},{white.G},{white.B}) inked=({inked.R},{inked.G},{inked.B})");
                    bmp.Save(Path.Combine(Out, "pdf-page0.png"), ImageFormat.Png);
                }
            }
        }
    }
}
