using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WatermarkTool.App.Views;
using WatermarkTool.Core.Diagnostics;
using WatermarkTool.Core.Dlp;
using WatermarkTool.Core.Logging;
using WatermarkTool.Core.Media;

namespace WatermarkTool.App
{
    /// <summary>
    /// 应用入口。对应原版 <c>main.py::gui_main</c>：日志轮转、DPI 感知、
    /// 命令行传文件 / <c>--selftest</c>、未捕获异常兜底。
    /// </summary>
    public partial class App : Application
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("shcore.dll")]
        private static extern int SetProcessDpiAwareness(int value);

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // WPF 默认已是系统 DPI 感知；再显式设一次，失败（老系统 / 已设置过）不影响启动
            try
            {
                if (SetProcessDpiAwareness(1) != 0) SetProcessDPIAware(); // 1 = SystemDpiAware
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { /* XP 等老系统，忽略 */ }
            }

            Log.Info("[app] 启动，参数=" + string.Join(" ", e.Args));

            // 上一次进程被强杀 / 崩溃时 ProcessExit 不会执行，明文目录会留在 %TEMP%。
            // 靠目录里的独占锁判断归属：能拿到锁的就是孤儿，直接删；拿不到说明
            // 另一个实例还在用，跳过。失败只记 WARN，绝不阻塞启动。
            try
            {
                var cleaned = WatermarkTool.Core.Dlp.DlpLayer.CleanupOrphanPlaintexts();
                if (cleaned > 0) Log.Info("[app] 已清理 " + cleaned + " 个遗留明文目录");
            }
            catch (Exception ex)
            {
                Log.Warn("清理遗留明文目录失败：" + ex.Message);
            }

            // Costura 的释放目录继承 %TEMP% 的 ACL：共享 TEMP 上收紧一次，并把共享配置写进日志。
            // 失败只记 WARN，绝不阻塞启动。
            WatermarkTool.App.Services.TempDirGuard.Run();

            DispatcherUnhandledException += (_, args) =>
            {
                Log.Error("[app] UI 线程未捕获异常", args.Exception);
                MessageBox.Show("发生未处理的错误：\n" + args.Exception.Message +
                                "\n\n日志：" + Log.RuntimeLogPath,
                    "水印工具", MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                Log.Error("[app] 非 UI 线程未捕获异常", args.ExceptionObject as Exception);
            };

            var argv = e.Args;

            // 无界面自检：与 SmokeTest 走同一套 SelfTest，报告写到临时目录
            if (argv.Any(a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase)))
            {
                var outDir = Path.Combine(Path.GetTempPath(), "WatermarkTool", "selftest");
                var code = SelfTest.Run(outDir);
                Log.Info("[app] selftest 退出码=" + code + "，报告=" + Path.Combine(outDir, "selftest_report.txt"));
                Shutdown(code);
                return;
            }

            // 端到端界面自检：真的建窗口、真的走一遍预览 + 批处理。
            // 需要消息的 WPF 泵才能跑，所以不能塞进 SmokeTest（控制台）里。
            // 加 --headless 则不建 HWND（只跑布局 + RenderTargetBitmap），CI 没有桌面会话也能跑。
            if (argv.Any(a => string.Equals(a, "--uitest", StringComparison.OrdinalIgnoreCase)))
            {
                RunUiTest(argv, IsHeadless(argv));
                return;
            }

            // 开发期界面快照：不依赖屏幕截图，直接把窗口 visual 渲染成两张 PNG
            // （参数面板顶部 / 底部），用于核对自绘控件是否真的画出来了。
            if (argv.Any(a => string.Equals(a, "--uishot", StringComparison.OrdinalIgnoreCase)))
            {
                RunUiShot(argv, IsHeadless(argv));
                return;
            }

            var window = new MainWindow();
            MainWindow = window;
            window.Show();

            // 命令行 / 「打开方式」传进来的文件，直接进列表（DLP 探测在 VM 里做）
            var files = argv.Where(a => !a.StartsWith("--", StringComparison.Ordinal) &&
                                       (MediaCatalog.IsSupported(a) || Directory.Exists(a))).ToArray();
            if (files.Length > 0) window.Vm.AddFiles(files);
        }

        private static bool IsHeadless(string[] argv) =>
            argv.Any(a => string.Equals(a, "--headless", StringComparison.OrdinalIgnoreCase));

        private WatermarkTool.App.ViewModels.MainViewModel _uiTestVm;

        private void RunUiShot(string[] argv, bool headless)
        {
            var outDir = argv.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
                         ?? Path.Combine(Path.GetTempPath(), "WatermarkTool", "uishot");
            Directory.CreateDirectory(outDir);
            var window = new MainWindow();
            MainWindow = window;
            if (headless) window.LayoutOffscreen(1120, 740);
            else window.Show();

            var step = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            timer.Tick += (_, __) =>
            {
                step++;
                if (step == 1)
                {
                    window.SaveSnapshot(Path.Combine(outDir, "ui_top.png"));
                    window.SaveFieldSnapshot(Path.Combine(outDir, "ui_field.png"));
                }
                else if (step == 2)
                {
                    window.ScrollParamToEnd();
                    // 无头模式没有渲染循环，滚动后必须手动跑一次布局，否则快照还是顶部
                    if (headless) window.UpdateLayout();
                }
                else
                {
                    timer.Stop();
                    window.SaveSnapshot(Path.Combine(outDir, "ui_bottom.png"));
                    Log.Info("[app] uishot 输出=" + outDir);
                    Shutdown(0);
                }
            };
            timer.Start();
        }

        /// <summary>
        /// <c>--uitest &lt;文件&gt;</c>：建真窗口 → 加文件（含 DLP 探测）→ 等首帧 →
        /// 改一次角度，监控调参期间是否出现载入态 / 空白帧并确认新帧像素变化 →
        /// 点「开始添加水印」→ 等批处理结束 → 检查产物存在。
        /// 保存位置弹窗用注入的 <c>PickSaveLocation</c> 钩子替代，避免模态框卡住自动化。结果写
        /// <c>%TEMP%/WatermarkTool/uitest/uitest_report.txt</c>，退出码 0 = 通过。
        /// 供构建后验收 / CI 使用，不依赖任何人工点击。
        /// </summary>
        private void RunUiTest(string[] argv, bool headless)
        {
            var src = argv.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
            var reportDir = Path.Combine(Path.GetTempPath(), "WatermarkTool", "uitest");
            Directory.CreateDirectory(reportDir);
            var reportPath = Path.Combine(reportDir, "uitest_report.txt");
            var lines = new System.Collections.Generic.List<string>();

            void Finish(bool ok, string reason)
            {
                lines.Add((ok ? "[UITEST] PASS " : "[UITEST] FAIL ") + reason);
                var text = string.Join(Environment.NewLine, lines) + Environment.NewLine;
                try { File.WriteAllText(reportPath, text, System.Text.Encoding.UTF8); }
                catch { /* 报告写不了也要把退出码给出去 */ }
                Log.Info("[app] " + (ok ? "[UITEST] PASS " : "[UITEST] FAIL ") + reason);
                try { _uiTestVm?.Dispose(); } catch { /* 收尾失败不掩盖主因 */ }
                Shutdown(ok ? 0 : 1);
            }

            if (string.IsNullOrEmpty(src) || !File.Exists(src))
            {
                Finish(false, "需要一个存在的文件作为参数");
                return;
            }

            var window = new MainWindow();
            MainWindow = window;
            // 无头：只跑布局，不建 HWND；断言全是 VM 级的，窗口只用于承载布局与快照
            if (headless) window.LayoutOffscreen(1120, 740);
            else window.Show();
            var vm = window.Vm;
            _uiTestVm = vm;
            lines.Add("源文件=" + src);

            var dir = Path.GetDirectoryName(Path.GetFullPath(src)) ?? string.Empty;
            var stem = Path.GetFileNameWithoutExtension(src);
            var ext = Path.GetExtension(src);
            var expected = Path.Combine(dir, stem + "_水印版" + ext);
            // 自检要可重复跑：先清掉同名产物（输出「绝不覆盖」是硬契约）
            try { if (File.Exists(expected)) File.Delete(expected); } catch { /* 删不掉就让后面报错 */ }

            // 自动化流程不能弹模态对话框：注入钩子直接给出目标位置
            vm.PickSaveLocation = (suggested, names) => names.Count == 1 ? expected : dir;
            vm.AddFiles(new[] { src });

            // 阶段 1 专门回归「调参不闪」：改一次角度，全程监控是否出现载入态 /
            // 空白帧，并确认新帧像素确实变化（防止位图复用后画面不刷新）。
            var phase = 0;   // 0 等首帧，1 调参等新帧，2 等批处理
            var ticks = 0;
            string firstHash = null;
            var sawLoading = false;
            var sawBlank = false;
            var busyShotDone = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_, __) =>
            {
                ticks++;
                if (phase == 1)
                {
                    if (vm.IsLoading) sawLoading = true;
                    if (!vm.IsReady || vm.PreviewImage == null) sawBlank = true;
                }

                if (phase == 0)
                {
                    if (vm.IsError)
                    {
                        timer.Stop();
                        Finish(false, "预览失败：" + vm.ErrorText);
                        return;
                    }
                    if (vm.IsReady && vm.PreviewImage != null)
                    {
                        firstHash = FrameHash(vm.PreviewImage);
                        lines.Add("预览=" + vm.PreviewImage.PixelWidth + "x" + vm.PreviewImage.PixelHeight +
                                  " 信息=" + vm.InfoText + " 首帧哈希=" + firstHash);
                        // 触发 150ms 防抖 + 重渲染；等于用户拖了一次角度滑杆
                        vm.Param.Angle = 45;
                        phase = 1;
                        ticks = 0;
                    }
                }
                else if (phase == 1)
                {
                    if (vm.IsError)
                    {
                        timer.Stop();
                        Finish(false, "调参后预览失败：" + vm.ErrorText);
                        return;
                    }
                    if (vm.IsReady && vm.PreviewImage != null)
                    {
                        var hash = FrameHash(vm.PreviewImage);
                        if (hash != firstHash)
                        {
                            lines.Add("调参后帧哈希=" + hash +
                                      " 期间载入态=" + sawLoading + " 空白帧=" + sawBlank);
                            if (sawLoading || sawBlank)
                            {
                                timer.Stop();
                                Finish(false, "调参期间预览出现空白帧（载入态=" + sawLoading +
                                              "，图被隐藏=" + sawBlank + "）");
                                return;
                            }
                            phase = 2;
                            ticks = 0;
                            vm.StartCommand.Execute(null);
                            // 单按钮状态机：Execute 同步走完 StartBatch，此刻必须已切成「取消处理」
                            if (!vm.IsBusy ||
                                !ReferenceEquals(vm.PrimaryCommand, vm.CancelCommand) ||
                                vm.PrimaryButtonText != "取消处理")
                            {
                                timer.Stop();
                                Finish(false, "处理中主按钮未切换为「取消处理」");
                                return;
                            }
                            lines.Add("处理中主按钮=" + vm.PrimaryButtonText + " 命令=CancelCommand");
                        }
                    }
                }
                else
                {
                    // 批处理仍在进行时顺手留一张「处理中」快照，直观核对红底取消按钮。
                    // 纯附加产物：文件太小导致批处理一帧跑完也无所谓，不参与 PASS/FAIL。
                    if (vm.IsBusy && !busyShotDone)
                    {
                        busyShotDone = true;
                        try
                        {
                            window.SaveSnapshot(Path.Combine(reportDir, "ui_busy.png"));
                            lines.Add("处理中快照=ui_busy.png");
                        }
                        catch { /* 快照失败不掩盖主链路结果 */ }
                    }
                    if (!vm.IsBusy)
                    {
                        timer.Stop();
                        var ok = File.Exists(expected) && new FileInfo(expected).Length > 0;
                        var restored = ReferenceEquals(vm.PrimaryCommand, vm.StartCommand) &&
                                       vm.PrimaryButtonText == "开始添加水印";
                        lines.Add("输出=" + expected + " 存在=" + ok + " 状态=" + vm.StatusText +
                                  " 按钮恢复=" + restored);
                        Finish(ok && restored, ok && restored
                            ? "预览 + 调参无空白帧 + 批处理 + 单按钮状态切换链路通过"
                            : (ok ? "批处理结束但主按钮未恢复" : "批处理无产物：" + vm.StatusText));
                        return;
                    }
                }
                if (ticks > 400)
                {
                    timer.Stop();
                    Finish(false, "超时（阶段 " + phase + "，状态 " + vm.StatusText + "）");
                }
            };
            timer.Start();
        }

        /// <summary>取预览位图的采样指纹，用于自检确认「新帧确实贴上了」。</summary>
        private static string FrameHash(BitmapSource bmp)
        {
            if (bmp == null) return "null";
            var stride = (bmp.PixelWidth * bmp.Format.BitsPerPixel + 7) / 8;
            var buf = new byte[stride * bmp.PixelHeight];
            bmp.CopyPixels(buf, stride, 0);
            ulong acc = 14695981039346656037UL;
            for (var i = 0; i < buf.Length; i += 17)
            {
                acc ^= buf[i];
                acc *= 1099511628211UL;
            }
            return acc.ToString("X8");
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // 明文只落受控临时目录：退出时必须清干净
            try { DlpLayer.ReleaseAll(); }
            catch (Exception ex) { Log.Warn("[app] 清理明文失败：" + ex.Message); }
            Log.Info("[app] 退出，代码=" + e.ApplicationExitCode);
            base.OnExit(e);
        }
    }
}
