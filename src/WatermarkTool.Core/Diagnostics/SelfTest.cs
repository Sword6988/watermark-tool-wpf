using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Color = System.Drawing.Color;
using WatermarkTool.Core.Dlp;
using WatermarkTool.Core.Imaging;
using WatermarkTool.Core.Media;
using WatermarkTool.Core.Rendering;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.Core.Diagnostics
{
    /// <summary>
    /// 无界面自检：不创建窗口，跑通「图片 + PDF + 中文路径」核心链路，结果写
    /// <c>selftest_report.txt</c>，退出码表达成败。供构建后验收 / CI 使用。
    /// </summary>
    public static class SelfTest
    {
        public static int Run(string outDir)
        {
            var lines = new List<string>();
            var failures = new List<string>();

            void Check(string name, bool ok, string detail = "")
            {
                lines.Add((ok ? "[OK] " : "[FAIL] ") + name + (string.IsNullOrEmpty(detail) ? "" : " " + detail));
                if (!ok) failures.Add(name);
            }

            try
            {
                Directory.CreateDirectory(outDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] 自检输出目录不可用：" + ex.Message);
                Console.WriteLine("[SELFTEST] FAIL");
                return 1;
            }

            // 1) 依赖库
            try
            {
                var imageSharp = typeof(SixLabors.ImageSharp.Image).Assembly.GetName().Version;
                var pdfsharp = typeof(PdfDocument).Assembly.GetName().Version;
                Check("libs", true, "ImageSharp=" + imageSharp + " PDFsharp=" + pdfsharp);
            }
            catch (Exception ex)
            {
                Check("libs", false, ex.Message);
            }

            var cnDir = Path.Combine(outDir, "中文 目录");
            Directory.CreateDirectory(cnDir);
            // 每轮先清掉上轮产物：输出路径「绝不覆盖」是硬契约，残留会让本轮直接失败。
            // 清理本身也可能失败（上个进程仍锁着文件），不能让它把整份自检带崩：
            // 单文件跳过 + 所有输出路径再走一次 UniquePath，双保险。
            try
            {
                foreach (var stale in Directory.GetFiles(cnDir))
                {
                    try { File.Delete(stale); } catch { /* 被占用就靠 UniquePath 绕开 */ }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[WARN] 清理上轮产物失败：" + ex.Message);
            }
            var spec = WatermarkSpec.CreateDefault();

            // 2) 图片链路（中文目录 + 中文文件名）
            try
            {
                var srcPath = Path.Combine(cnDir, "测试图.png");
                var canvas = new RgbaImage(600, 400).Fill(Color.FromArgb(255, 250, 250, 252));
                using (var img = canvas.ToImageSharp()) img.Save(srcPath);

                var loaded = ImageIO.Load(srcPath);
                var output = WatermarkRenderer.RenderImage(loaded.Image, spec);
                var outPath = MediaCatalog.UniquePath(Path.Combine(cnDir, "测试图_水印版.png"));
                ImageIO.Save(output, outPath, loaded.Meta);

                var reloaded = ImageIO.Load(outPath);
                var sizeChanged = reloaded.Image.Width != loaded.Image.Width || reloaded.Image.Height != loaded.Image.Height;
                var changed = 0L;
                var total = (long)output.Width * output.Height;
                for (var i = 0; i < output.Pixels.Length; i += 4)
                {
                    if (output.Pixels[i] != 250 || output.Pixels[i + 1] != 250 || output.Pixels[i + 2] != 252)
                        changed++;
                }
                var ratio = changed / (double)Math.Max(1, total);
                Check("image", !sizeChanged && ratio > 0.005,
                    "尺寸=" + reloaded.Image.Width + "x" + reloaded.Image.Height +
                    " 改动像素占比=" + (ratio * 100).ToString("F2") + "%");
            }
            catch (Exception ex)
            {
                Check("image", false, ex.GetType().Name + "：" + ex.Message);
            }

            // 3) PDF 链路（逐页有墨迹）
            try
            {
                var pdfIn = Path.Combine(cnDir, "测试文档.pdf");
                using (var doc = new PdfDocument())
                {
                    for (var i = 0; i < 3; i++)
                    {
                        var page = doc.AddPage();
                        page.Width = XUnit.FromPoint(595);
                        page.Height = XUnit.FromPoint(842);
                        using (var gfx = XGraphics.FromPdfPage(page))
                        {
                            gfx.DrawString("selftest page " + (i + 1),
                                new XFont("Arial", 14), XBrushes.Black, new XPoint(72, 90));
                        }
                    }
                    doc.Save(pdfIn);
                }

                var pdfOut = MediaCatalog.UniquePath(Path.Combine(cnDir, "测试文档_水印版.pdf"));
                var pages = PdfWatermarkWriter.Write(pdfIn, pdfOut, spec);

                var inkPages = 0;
                // 用 MediaDocument 读回：pdfium 自动应用 /Rotate，栅格化尺寸与视觉尺寸一致
                using (var back = new MediaDocument(pdfOut))
                {
                    for (var i = 0; i < back.PageCount; i++)
                    {
                        var pageImage = back.PageImage(i, 72);
                        var ink = 0;
                        for (var p = 0; p < pageImage.Pixels.Length; p += 4)
                            if (pageImage.Pixels[p] < 250 || pageImage.Pixels[p + 1] < 250) ink++;
                        if (ink > 500) inkPages++;
                    }
                }
                Check("pdf", pages == 3 && inkPages == 3, "页数=" + pages + " 有墨迹页数=" + inkPages);
            }
            catch (Exception ex)
            {
                Check("pdf", false, ex.GetType().Name + "：" + ex.Message);
            }

            // 4-5) /Rotate 页（补偿方向正确性）：90 与 270 各占一项，前者发现过「漏一段」的缺陷
            //      本轮补上内容方向断言：只查水印四角墨迹抓不到「pdfium 已转一次、调用方又转一次」
            foreach (var deg in new[] { 90, 270 })
            {
                try
                {
                    var pdfIn = Path.Combine(cnDir, "旋转页" + deg + ".pdf");
                    using (var doc = new PdfDocument())
                    {
                        var page = doc.AddPage();
                        page.Width = XUnit.FromPoint(595);
                        page.Height = XUnit.FromPoint(842);
                        page.Rotate = deg;
                        using (var gfx = XGraphics.FromPdfPage(page))
                        {
                            // 左上角实心标记（60x60）：页转正后 /Rotate 90 应落在右上角、
                            // /Rotate 270 应落在左下角。文字放正中，避免污染四角象限。
                            gfx.DrawRectangle(XBrushes.Black, 0, 0, 60, 60);
                            gfx.DrawString("rotated", new XFont("Arial", 14), XBrushes.Black,
                                new XPoint(280, 420));
                        }
                        doc.Save(pdfIn);
                    }

                    // 方向断言：读**未加水印**的原始页，此时只有左上角标记有墨迹
                    var expectedCorner = deg == 90 ? 1 : 2; // 0=左上 1=右上 2=左下 3=右下
                    var dirOk = false;
                    string dirDetail = "方向检查未执行";
                    using (var raw = new MediaDocument(pdfIn))
                    {
                        var mark = raw.PageImage(0, 60);
                        var q = new[]
                        {
                            InkRatio(mark, 0, 0, mark.Width / 4, mark.Height / 4),
                            InkRatio(mark, mark.Width * 3 / 4, 0, mark.Width / 4, mark.Height / 4),
                            InkRatio(mark, 0, mark.Height * 3 / 4, mark.Width / 4, mark.Height / 4),
                            InkRatio(mark, mark.Width * 3 / 4, mark.Height * 3 / 4,
                                mark.Width / 4, mark.Height / 4),
                        };
                        dirOk = q[expectedCorner] > 0.01 &&
                                q.Where((r, k) => k != expectedCorner).All(r => r < 0.001);
                        dirDetail = "标记角=" + expectedCorner + " 四角=" +
                                    string.Join(",", q.Select(r => r.ToString("F4")));
                    }
                    var pdfOut = MediaCatalog.UniquePath(Path.Combine(cnDir, "旋转页" + deg + "_水印版.pdf"));
                    PdfWatermarkWriter.Write(pdfIn, pdfOut, spec);
                    using (var back = new MediaDocument(pdfOut))
                    {
                        var pageImage = back.PageImage(0, 60);
                        var corners = new[]
                        {
                            InkRatio(pageImage, 0, 0, pageImage.Width / 4, pageImage.Height / 4),
                            InkRatio(pageImage, pageImage.Width * 3 / 4, 0, pageImage.Width / 4, pageImage.Height / 4),
                            InkRatio(pageImage, 0, pageImage.Height * 3 / 4, pageImage.Width / 4, pageImage.Height / 4),
                            InkRatio(pageImage, pageImage.Width * 3 / 4, pageImage.Height * 3 / 4,
                                pageImage.Width / 4, pageImage.Height / 4),
                        };
                        // 视觉尺寸必须是 842x595（横过来），四角都有墨迹才算补偿正确
                        var expectedW = (int)Math.Round(842 * 60 / 72.0);
                        var ok = back.PageCount == 1 && pageImage.Width == expectedW &&
                                 corners.All(r => r > 0.001) && dirOk;
                        Check("pdf-rotate" + deg, ok, "视觉尺寸=" + pageImage.Width + "x" + pageImage.Height +
                                                      " 四角墨迹覆盖率=" +
                                                      string.Join(",", corners.Select(r => (r * 100).ToString("F2") + "%")) +
                                                      " | " + dirDetail);
                    }
                }
                catch (Exception ex)
                {
                    Check("pdf-rotate" + deg, false, ex.GetType().Name + "：" + ex.Message);
                }
            }

            // 6) 参数合法化边界：循环量 / 钳位 / 颜色 / 后缀净化 / 非法值不抛
            try
            {
                var ok = Math.Abs(SpecMath.WrapDeg(360)) < 1e-9
                         && Math.Abs(SpecMath.WrapDeg(350) + 10.0) < 1e-9
                         && Math.Abs(SpecMath.WrapDeg(-180) - 180.0) < 1e-9
                         && Math.Abs(SpecMath.WrapDeg(180) - 180.0) < 1e-9
                         && Math.Abs(SpecMath.OpacityFromPct(0) - SpecDefaults.OpacityMin) < 1e-9
                         && Math.Abs(SpecMath.OpacityFromPct(200) - SpecDefaults.OpacityMax) < 1e-9
                         && SpecMath.NormalizeColor("#abc") == "#aabbcc"
                         && SpecMath.SafeSuffix("..\\evil") == "..evil"
                         && SpecMath.SafeSuffix("   ") == SpecDefaults.Suffix;
                var defaults = WatermarkSpec.CreateDefault();
                ok &= defaults.Text == SpecDefaults.Text && Math.Abs(defaults.Angle - SpecDefaults.Angle) < 1e-9;
                var weird = new WatermarkSpec
                {
                    FontPct = double.NaN,
                    Opacity = double.PositiveInfinity,
                    Angle = 1e9,
                    Color = "not-a-color",
                };
                var normalized = weird.Normalized();
                ok &= normalized.FontPct >= SpecDefaults.FontPctMin
                      && normalized.Opacity <= SpecDefaults.OpacityMax
                      && normalized.Color == SpecDefaults.Color;
                Check("spec", ok, "循环量 / 钳位 / 颜色与后缀净化 / 非法值回退");
            }
            catch (Exception ex)
            {
                Check("spec", false, ex.GetType().Name + "：" + ex.Message);
            }

            // 7) 输出路径契约：绝不覆盖 + 唯一名 + 后缀不能穿越出目录
            try
            {
                var pathDir = Path.Combine(outDir, "paths");
                Directory.CreateDirectory(pathDir);
                var src = Path.Combine(pathDir, "same.png");
                File.WriteAllText(src, "original");
                var planned = MediaCatalog.PlanOutput(src, pathDir);
                var unique = MediaCatalog.UniquePath(src);
                var escaped = MediaCatalog.PlanOutput(src, pathDir, "..\\bad");
                var ok = planned != src && !File.Exists(planned)
                         && unique != src && File.ReadAllText(src) == "original"
                         && Path.GetFileName(planned).Contains(SpecDefaults.Suffix)
                         && Path.GetDirectoryName(escaped) == pathDir;
                Check("output-path", ok, "不覆盖原件 / 同名加序号 / 后缀净化");
            }
            catch (Exception ex)
            {
                Check("output-path", false, ex.GetType().Name + "：" + ex.Message);
            }

            // 8) DLP 明文生命周期：释放即刻删目录、普通文件绝不能被误删、计数不残留
            try
            {
                var before = DlpLayer.CurrentPlainBytes;
                var plain = DlpLayer.NewPlaintextPath("probe.bin");
                File.WriteAllBytes(plain, new byte[] { 1, 2, 3, 4 });
                var plainDir = Path.GetDirectoryName(plain);
                var problemBefore = DlpLayer.PlaintextProblem(plain);
                DlpLayer.Release(plain);
                var victim = Path.Combine(outDir, "release-guard.txt");
                File.WriteAllText(victim, "keep");
                DlpLayer.Release(victim);
                var ok = !File.Exists(plain) && !Directory.Exists(plainDir)
                         && problemBefore == null && DlpLayer.PlaintextProblem(plain) != null
                         && DlpLayer.CurrentPlainBytes <= before
                         && File.Exists(victim) && File.ReadAllText(victim) == "keep";
                Check("dlp-release", ok, "明文即刻清除 / 计数回退 / 普通路径是空操作");
            }
            catch (Exception ex)
            {
                Check("dlp-release", false, ex.GetType().Name + "：" + ex.Message);
            }

            // 8b) 强杀残留清理：孤儿删掉、活实例（独占锁）不碰、旧格式按时效。
            //     模拟的是「上一次进程被 taskkill /F，ProcessExit 没跑到」的场景。
            try
            {
                var tmp = Path.GetTempPath();
                string NewDir() => Path.Combine(tmp, "wm-dlp-" + Guid.NewGuid().ToString("N").Substring(0, 12));

                var orphan = NewDir();
                var live = NewDir();
                var staleOld = NewDir();
                var freshOld = NewDir();
                FileStream liveLock = null;
                try
                {
                    Directory.CreateDirectory(orphan);
                    File.WriteAllText(Path.Combine(orphan, "plain.txt"), "orphan");
                    File.WriteAllText(Path.Combine(orphan, DlpLayer.OwnerLockName), "released");

                    Directory.CreateDirectory(live);
                    File.WriteAllText(Path.Combine(live, "plain.txt"), "live");
                    liveLock = new FileStream(Path.Combine(live, DlpLayer.OwnerLockName),
                        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);

                    Directory.CreateDirectory(staleOld);
                    File.WriteAllText(Path.Combine(staleOld, "plain.txt"), "stale");
                    Directory.SetLastWriteTimeUtc(staleOld, DateTime.UtcNow - TimeSpan.FromHours(2));

                    Directory.CreateDirectory(freshOld);
                    File.WriteAllText(Path.Combine(freshOld, "plain.txt"), "fresh");

                    DlpLayer.CleanupOrphanPlaintexts();

                    var ok = !Directory.Exists(orphan) && Directory.Exists(live)
                             && !Directory.Exists(staleOld) && Directory.Exists(freshOld)
                             && File.ReadAllText(Path.Combine(live, "plain.txt")) == "live"
                             && File.ReadAllText(Path.Combine(freshOld, "plain.txt")) == "fresh";
                    Check("dlp-orphan", ok, "孤儿已删 / 独占锁目录保留 / 旧格式按时效");
                }
                finally
                {
                    liveLock?.Dispose();
                    foreach (var d in new[] { orphan, live, staleOld, freshOld })
                    {
                        try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { /* 清不掉留给下次 */ }
                    }
                }
            }
            catch (Exception ex)
            {
                Check("dlp-orphan", false, ex.GetType().Name + "：" + ex.Message);
            }

            // 9) 取消契约：预取消的批处理一个文件都不能落盘
            try
            {
                var cancelDir = Path.Combine(outDir, "cancel");
                Directory.CreateDirectory(cancelDir);
                foreach (var stale in Directory.GetFiles(cancelDir))
                {
                    try { File.Delete(stale); } catch { /* 占用就跳过 */ }
                }
                var src = Path.Combine(cnDir, "测试图.png");
                using (var cts = new CancellationTokenSource())
                {
                    cts.Cancel();
                    var result = BatchRunner.Run(new[] { src }, spec, cancelDir,
                        null, null, null, cts.Token);
                    var ok = result.Cancelled && result.Succeeded == 0
                             && result.Outputs.Count == 0
                             && Directory.GetFiles(cancelDir).Length == 0;
                    Check("batch-cancel", ok, "预取消 → Cancelled / 无成功 / 无产物");
                }
            }
            catch (Exception ex)
            {
                Check("batch-cancel", false, ex.GetType().Name + "：" + ex.Message);
            }

            // 10) 非口令类打开失败不得误报「该 PDF 设有打开口令」。
            // 单文件版曾因 pdfium 初始化失败被统一映射成口令提示，用户完全被误导。
            try
            {
                var bad = Path.Combine(cnDir, "损坏文档.pdf");
                File.WriteAllText(bad, "this is not a pdf");
                Exception captured = null;
                try
                {
                    using (var doc = new MediaDocument(bad)) { }
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
                var ok = captured != null
                         && !(captured is PasswordRequiredException)
                         && (captured.Message ?? string.Empty).IndexOf("打开口令", StringComparison.Ordinal) < 0;
                Check("pdf-open-error", ok, captured == null ? "未抛异常" : captured.GetType().Name);
            }
            catch (Exception ex)
            {
                Check("pdf-open-error", false, ex.GetType().Name + "：" + ex.Message);
            }

            // 11) 口令正向场景：真打开口令必须给友好提示，只设所有者口令的 PDF 必须能正常打开。
            // v1.0.1 改了 IsPasswordRelated 这条判定分支，却只加了负向用例（第 10 项）。
            // 一旦 pdfium 升级、异常消息变化，友好提示会静默退化，直接违背 README §八第 10 条承诺。
            try
            {
                var pwdDir = Path.Combine(outDir, "password");
                Directory.CreateDirectory(pwdDir);
                foreach (var stale in Directory.GetFiles(pwdDir))
                {
                    try { File.Delete(stale); } catch { /* 占用就靠 UniquePath 绕开 */ }
                }

                var userPwd = MediaCatalog.UniquePath(Path.Combine(pwdDir, "user-password.pdf"));
                var ownerPwd = MediaCatalog.UniquePath(Path.Combine(pwdDir, "owner-password.pdf"));
                using (var doc = new PdfDocument())
                {
                    var page = doc.AddPage();
                    page.Width = XUnit.FromPoint(595);
                    page.Height = XUnit.FromPoint(842);
                    using (var gfx = XGraphics.FromPdfPage(page))
                        gfx.DrawString("protected", new XFont("Arial", 14), XBrushes.Black, new XPoint(72, 90));
                    doc.SecuritySettings.UserPassword = "secret123";
                    doc.SecuritySettings.OwnerPassword = "owner456";
                    doc.Save(userPwd);
                }
                using (var doc = new PdfDocument())
                {
                    var page = doc.AddPage();
                    page.Width = XUnit.FromPoint(595);
                    page.Height = XUnit.FromPoint(842);
                    using (var gfx = XGraphics.FromPdfPage(page))
                        gfx.DrawString("owner only", new XFont("Arial", 14), XBrushes.Black, new XPoint(72, 90));
                    // 只设所有者口令：限制编辑 / 打印，但空用户口令仍可打开，不能误杀
                    doc.SecuritySettings.OwnerPassword = "owner456";
                    doc.Save(ownerPwd);
                }

                Exception captured = null;
                try { using (var blocked = new MediaDocument(userPwd)) { } }
                catch (Exception ex) { captured = ex; }
                var blockedOk = captured is PasswordRequiredException
                                && (captured.Message ?? string.Empty).IndexOf("打开口令", StringComparison.Ordinal) >= 0;

                var ownerPages = -1;
                try { using (var allowed = new MediaDocument(ownerPwd)) ownerPages = allowed.PageCount; }
                catch { /* 记为失败，下面一并断言 */ }
                var ownerEncrypted = Encoding.ASCII.GetString(File.ReadAllBytes(ownerPwd))
                    .IndexOf("/Encrypt", StringComparison.Ordinal) >= 0;

                // 加密标记也做硬断言：若 PDFsharp 哪天不再加密，这个正向用例就退化成「普通 PDF 能打开」
                Check("pdf-password", blockedOk && ownerPages == 1 && ownerEncrypted,
                    "真口令=" + (blockedOk ? "友好拒绝" : captured == null ? "未抛异常" : captured.GetType().Name) +
                    " 仅所有者口令页数=" + ownerPages + " 该 PDF 已加密=" + ownerEncrypted);
            }
            catch (Exception ex)
            {
                Check("pdf-password", false, ex.GetType().Name + "：" + ex.Message);
            }

            // 12) BigTIFF 必须在入口被拒：ImageSharp 2.1.11 对该格式有「IFD 条目数不推进」
            // 的死循环（GHSA-wmxv-xphr-5c9g），24 字节的畸形文件就能让解码线程永不返回，
            // 而解码发生在重试循环内部，取消令牌插不进去 —— 表现为界面卡死。
            // 反向断言同样重要：普通 TIFF 不能被这条魔数嗅探误杀。
            try
            {
                var tiDir = Path.Combine(outDir, "tiff-guard");
                Directory.CreateDirectory(tiDir);

                var bad = Path.Combine(tiDir, "bigtiff.tif");
                var bytes = new byte[24];
                bytes[0] = 0x49; bytes[1] = 0x49; bytes[2] = 0x2B; bytes[3] = 0x00; // II + 43
                bytes[4] = 0x08; bytes[5] = 0x00;                                   // 8 字节偏移
                BitConverter.GetBytes((ulong)16).CopyTo(bytes, 8);                  // 首个 IFD 偏移
                BitConverter.GetBytes(5000000000UL).CopyTo(bytes, 16);              // 失控的条目数
                File.WriteAllBytes(bad, bytes);

                var sniffed = ImageIO.IsBigTiff(bad);
                Exception captured = null;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try { ImageIO.Load(bad); }
                catch (Exception ex) { captured = ex; }
                sw.Stop();

                // 正常 tiff 仍要能读：魔数嗅探只认 0x2B，经典 TIFF 头是 0x2A
                var good = MediaCatalog.UniquePath(Path.Combine(tiDir, "normal.tif"));
                var canvas = new RgbaImage(40, 30).Fill(Color.White);
                using (var img = canvas.ToImageSharp()) img.Save(good);
                var goodRead = ImageIO.Load(good);
                var goodOk = !ImageIO.IsBigTiff(good) && goodRead.Image.Width == 40;

                Check("bigtiff-reject",
                    sniffed && goodOk && captured is NotSupportedException && sw.ElapsedMilliseconds < 3000,
                    "魔数识别=" + sniffed + " 拒绝=" + (captured == null ? "未拒绝" : captured.GetType().Name) +
                    " 耗时=" + sw.ElapsedMilliseconds + "ms 普通TIFF可读=" + goodOk);
            }
            catch (Exception ex)
            {
                Check("bigtiff-reject", false, ex.GetType().Name + "：" + ex.Message);
            }

            var passed = lines.Count(l => l.StartsWith("[OK]", StringComparison.Ordinal));
            lines.Add(string.Empty);
            lines.Add("总计 " + (passed + failures.Count) + " 项 | 失败 " + failures.Count + " 项");
            lines.Add("[SELFTEST] " + (failures.Count == 0 ? "PASS" : "FAIL"));

            var text = string.Join(Environment.NewLine, lines) + Environment.NewLine;
            try { File.WriteAllText(Path.Combine(outDir, "selftest_report.txt"), text, Encoding.UTF8); }
            catch { /* 报告写不了也要把结果打到 stdout */ }
            Console.WriteLine(text);
            return failures.Count == 0 ? 0 : 1;
        }

        private static double InkRatio(RgbaImage image, int x0, int y0, int w, int h)
        {
            var x1 = Math.Min(image.Width, x0 + w);
            var y1 = Math.Min(image.Height, y0 + h);
            var ink = 0L;
            var total = 0L;
            for (var y = Math.Max(0, y0); y < y1; y++)
            {
                for (var x = Math.Max(0, x0); x < x1; x++)
                {
                    var i = image.Index(x, y);
                    total++;
                    if (image.Pixels[i] < 250 || image.Pixels[i + 1] < 250 || image.Pixels[i + 2] < 250)
                        ink++;
                }
            }
            return total == 0 ? 0 : ink / (double)total;
        }
    }
}
