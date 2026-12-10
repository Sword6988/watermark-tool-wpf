using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WatermarkTool.App.ViewModels;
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

        /// <summary>把整个窗口渲染成 PNG（不依赖屏幕截图，控件自绘内容也在内）。</summary>
        public void SaveSnapshot(string path)
        {
            var w = Math.Max(1, (int)Math.Round(ActualWidth));
            var h = Math.Max(1, (int)Math.Round(ActualHeight));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(this);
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

            // 直接 Render(box) 会丢掉 TextBox / 自绘 Stepper 的内容（实测只剩白底），
            // 所以先按 4 倍 DPI 渲染整窗，再按 box 在窗口中的位置裁剪。
            const int scale = 4;
            var fullW = (int)Math.Ceiling(ActualWidth) * scale;
            var fullH = (int)Math.Ceiling(ActualHeight) * scale;
            var rtb = new RenderTargetBitmap(fullW, fullH, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(this);

            var origin = box.TransformToAncestor(this).Transform(new Point(0, 0));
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
