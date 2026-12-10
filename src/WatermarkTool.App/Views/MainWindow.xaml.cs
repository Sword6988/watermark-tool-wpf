using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WatermarkTool.App.ViewModels;
using WatermarkTool.Core.Logging;
using WatermarkTool.Core.Media;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace WatermarkTool.App.Views
{
    /// <summary>
    /// 主窗口：只负责「摆控件 + 系统对话框 + 拖拽 + 把画布尺寸喂给 VM」。
    /// 业务全在 <see cref="MainViewModel"/>，这里不碰渲染、不碰文件处理。
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer _loadingTimer;
        private int _dots;

        public MainWindow()
        {
            InitializeComponent();

            var vm = new MainViewModel(Dispatcher);
            DataContext = vm;
            Vm = vm;

            vm.PickFiles = PickFiles;
            vm.PickSaveLocation = PickSaveLocation;
            vm.ShowMessage = (title, text) => MessageBox.Show(this, text, title,
                MessageBoxButton.OK, title.Contains("失败") ? MessageBoxImage.Warning : MessageBoxImage.Information);

            // 载入态省略号：400ms 一个点，对应原版预览画布的 loading 动画
            _loadingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _loadingTimer.Tick += (_, __) =>
            {
                _dots = (_dots + 1) % 4;
                if (vm.IsLoading) LoadingText.Text = "正在生成预览" + Dots(_dots);
            };
            _loadingTimer.Start();

            Closed += (_, __) =>
            {
                _loadingTimer.Stop();
                vm.Dispose();
            };
        }

        public MainViewModel Vm { get; }

        private static string Dots(int n) => n == 0 ? "" : n == 1 ? "." : n == 2 ? ".." : "...";

        private IReadOnlyList<string> PickFiles()
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择要添加水印的图片或 PDF",
                Multiselect = true,
                CheckFileExists = true,
                Filter = BuildFilter(),
            };
            return dlg.ShowDialog(this) == true ? dlg.FileNames : null;
        }

        private static string BuildFilter()
        {
            var imageExts = string.Join(";", MediaCatalog.ImageExts.Select(e => "*" + e));
            var pdfExts = string.Join(";", MediaCatalog.PdfExts.Select(e => "*" + e));
            return "支持的文件|" + imageExts + ";" + pdfExts + "|" +
                   "图片|" + imageExts + "|" +
                   "PDF 文档|" + pdfExts + "|" +
                   "所有文件|*.*";
        }

        /// <summary>
        /// 水印添加完成后选择保存位置：单文件走「另存为」（可改文件名），
        /// 多文件走「选文件夹」。取消返回 null，调用方不落盘。
        /// </summary>
        private string PickSaveLocation(string suggested, IReadOnlyList<string> names)
        {
            if (names == null || names.Count == 0) return null;
            var initial = !string.IsNullOrEmpty(suggested) && Directory.Exists(suggested)
                ? suggested
                : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

            if (names.Count == 1)
            {
                var name = names[0];
                var ext = Path.GetExtension(name).TrimStart('.');
                var filter = string.IsNullOrEmpty(ext)
                    ? "所有文件|*.*"
                    : ext.ToUpperInvariant() + " 文件|*." + ext.ToLowerInvariant() + "|所有文件|*.*";
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "选择保存位置",
                    FileName = name,
                    InitialDirectory = initial,
                    Filter = filter,
                    AddExtension = true,
                    ValidateNames = true,
                    // 同名由 MediaCatalog.UniquePath 加 (1)/(2)，绝不覆盖
                    OverwritePrompt = false,
                };
                return dlg.ShowDialog(this) == true ? dlg.FileName : null;
            }

            using (var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "选择保存位置（共 " + names.Count + " 个水印文件）",
                SelectedPath = initial,
                ShowNewFolderButton = true,
            })
            {
                return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK
                    ? dlg.SelectedPath
                    : null;
            }
        }

        /// <summary>把参数面板滚到底。用于 <c>--uishot</c> 导出下半部分的界面快照。</summary>
        public void ScrollParamToEnd() => ParamScroll.ScrollToEnd();

        private FrameworkElement OffscreenRoot => Content as FrameworkElement;

        /// <summary>
        /// 无头布局：**不创建 HWND**，按给定尺寸把内容树跑完 Measure / Arrange / UpdateLayout。
        /// 供 <c>--uitest --headless</c> / <c>--uishot --headless</c> 在没有桌面会话的 CI 里出图 ——
        /// WPF 的布局与 <see cref="RenderTargetBitmap"/> 不依赖显示设备，只有 Window 自身需要。
        /// 覆盖不到：窗口 chrome、DPI 感知、合成器、真实命中测试；发版前仍要跑一次 Show() 版本。
        /// </summary>
        public void LayoutOffscreen(double width, double height)
        {
            Width = width;
            Height = height;
            var root = OffscreenRoot;
            if (root == null) return;
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
        }

        /// <summary>
        /// 快照的渲染目标与尺寸：已 Show 的窗口渲染自身；未 Show（无头）时 ActualWidth 是 0，
        /// 改渲染内容根 —— 直接 Render 一个没有 HWND 的 Window 只会得到空图。
        /// </summary>
        private Visual SnapshotTarget(out double width, out double height)
        {
            var root = OffscreenRoot;
            if (root != null && (ActualWidth < 1 || ActualHeight < 1))
            {
                width = root.ActualWidth;
                height = root.ActualHeight;
                return root;
            }
            width = ActualWidth;
            height = ActualHeight;
            return this;
        }

        /// <summary>把整个窗口渲染成 PNG（不依赖屏幕截图，控件自绘内容也在内）。</summary>
        public void SaveSnapshot(string path)
        {
            double width, height;
            var target = SnapshotTarget(out width, out height);
            if (width < 1 || height < 1)
            {
                // 没跑过布局就别写 1×1 的假图：宁可没产物，也不要「看起来通过」
                Log.Warn("[shot] 窗口尚未布局，跳过快照：" + System.IO.Path.GetFileName(path));
                return;
            }
            var w = (int)Math.Round(width);
            var h = (int)Math.Round(height);
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(target);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using (var stream = File.Create(path)) encoder.Save(stream);
        }

        /// <summary>
        /// 把第一个数字框按 6 倍分辨率单独导出（<c>--uishot</c> 的第三张产物）。
        /// 整窗快照里数字框只有约 80×32 像素，步进三角看不清，必须放大核对。
        /// </summary>
        public void SaveFieldSnapshot(string path)
        {
            var field = FindVisualChild<SliderField>(ParamRoot);
            var box = (field?.FindName("EntryBox") as FrameworkElement)
                      ?? (field != null ? FindVisualChild<System.Windows.Controls.Border>(field) : null);
            if (box == null || box.ActualWidth < 1 || box.ActualHeight < 1) return;

            double baseW, baseH;
            var ancestor = SnapshotTarget(out baseW, out baseH);
            if (baseW < 1 || baseH < 1) return;

            // 直接 Render(box) 会丢掉 TextBox / 自绘 Stepper 的内容（实测只剩白底），
            // 所以先按 4 倍 DPI 渲染整窗，再按 box 在窗口中的位置裁剪。
            const int scale = 4;
            var fullW = (int)Math.Ceiling(baseW) * scale;
            var fullH = (int)Math.Ceiling(baseH) * scale;
            var rtb = new RenderTargetBitmap(fullW, fullH, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(ancestor);

            var origin = box.TransformToAncestor(ancestor).Transform(new Point(0, 0));
            var x = Math.Max(0, Math.Min((int)Math.Round(origin.X * scale), fullW - 1));
            var y = Math.Max(0, Math.Min((int)Math.Round(origin.Y * scale), fullH - 1));
            var w = Math.Min((int)Math.Ceiling(box.ActualWidth * scale), fullW - x);
            var h = Math.Min((int)Math.Ceiling(box.ActualHeight * scale), fullH - y);
            if (w < 1 || h < 1) return;

            var crop = new CroppedBitmap(rtb, new Int32Rect(x, y, w, h));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(crop));
            using (var stream = File.Create(path)) encoder.Save(stream);
        }

        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            var count = VisualTreeHelper.GetChildrenCount(parent);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T hit) return hit;
                var nested = FindVisualChild<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        // -- 事件 -------------------------------------------------------------

        private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e)
        {
            Vm.SetCanvasSize((int)Math.Round(e.NewSize.Width), (int)Math.Round(e.NewSize.Height));
        }

        private void OnRemoveSelected(object sender, RoutedEventArgs e)
        {
            Vm.RemoveSelectedCommand.Execute(FileList.SelectedItems.Cast<FileItemViewModel>().ToList());
        }

        private void OnEmptyClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // 空态里的「选择文件」按钮自己执行命令；冒泡到此处时跳过，避免弹两次对话框
            if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
            Vm.AddFilesCommand.Execute(null);
        }

        private static bool IsInsideButton(DependencyObject node)
        {
            while (node != null)
            {
                if (node is System.Windows.Controls.Button) return true;
                node = VisualTreeHelper.GetParent(node);
            }
            return false;
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }

        protected override void OnDrop(DragEventArgs e)
        {
            base.OnDrop(e);
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
                Vm.AddFiles(paths);
            e.Handled = true;
        }
    }
}
