using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WatermarkTool.App.Infrastructure;
using WatermarkTool.App.Services;
using WatermarkTool.Core.Dlp;
using WatermarkTool.Core.Logging;
using WatermarkTool.Core.Media;
using WatermarkTool.Core.Rendering;
using Color = System.Drawing.Color;

namespace WatermarkTool.App.ViewModels
{
    public enum PreviewState
    {
        Empty,
        Loading,
        Ready,
        Error,
    }

    /// <summary>
    /// 主窗口视图模型。对应原版 <c>wm/ui/app.py::WatermarkApp</c> 的编排职责：
    /// 文件列表 / 参数 / 预览 / 批处理 / 保存位置 / 状态。
    ///
    /// 线程模型与原版一致：
    ///   * 预览与批处理都在**后台线程**跑，结果切回 UI 线程再动界面；
    ///   * 预览用 <c>generation</c> 计数丢弃过期帧（快速拖滑块时只贴最新一帧）；
    ///   * 调参时**保留上一帧**（对齐原版 <c>_need_loading</c>）：不切载入态、
    ///     不清信息行，同尺寸原地复用 <c>WriteableBitmap</c> 写像素，中间没有空白帧；
    ///   * 参数变化防抖 150ms、画布 resize 防抖 90ms；
    ///   * 批处理期间取消预览并冻结参数面板，避免两份全分辨率图像并存。
    ///
    /// 保存流程：不再预选输出目录。产物先落到受控暂存目录，处理完成后由视图弹出
    /// 「选择保存位置」，确认后才写入目标；取消则不落盘，暂存目录随即清理。
    /// </summary>
    public sealed class MainViewModel : ObservableObject, IDisposable
    {
        private const int SpecDebounceMs = 150;
        private const int ResizeDebounceMs = 90;

        private readonly Dispatcher _dispatcher;
        private readonly PreviewService _preview;
        private readonly DispatcherTimer _specTimer;
        private readonly DispatcherTimer _resizeTimer;

        private long _generation;
        private int _canvasW = 800;
        private int _canvasH = 520;
        private int _pageIndex;
        private FileItemViewModel _selectedFile;
        private string _stagingDir;
        private string _statusText = "就绪";
        private string _lastLog = string.Empty;
        private bool _isBusy;
        private CancellationTokenSource _batchCts;
        private bool _disposed;

        private BitmapSource _previewImage;
        /// <summary>预览位图复用槽：同尺寸只 WritePixels，不再每帧新建 BitmapSource。</summary>
        private WriteableBitmap _writeable;
        private PreviewState _previewState = PreviewState.Empty;
        private string _placeholderText = "把文件拖到这里，或点击「选择文件」";
        private string _errorText = string.Empty;
        private string _infoText = string.Empty;
        private string _pageText = "1 / 1";

        public MainViewModel(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            Param = new ParamPanelViewModel();
            Param.SpecChanged += (_, __) => SchedulePreview(SpecDebounceMs);

            _preview = new PreviewService();
            _preview.Rendered += OnPreviewRendered;

            _specTimer = NewTimer(SpecDebounceMs, () => RequestPreview());
            _resizeTimer = NewTimer(ResizeDebounceMs, () => RequestPreview());

            AddFilesCommand = new RelayCommand(_ =>
            {
                var picked = PickFiles?.Invoke();
                if (picked != null) AddFiles(picked);
            });
            RemoveSelectedCommand = new RelayCommand(p => RemoveSelected(p as System.Collections.IList), _ => Files.Count > 0 && !IsBusy);
            ClearFilesCommand = new RelayCommand(_ => ClearFiles(), _ => Files.Count > 0 && !IsBusy);
            ResetDefaultsCommand = new RelayCommand(_ => Param.RestoreDefaults(), _ => !IsBusy);
            StartCommand = new RelayCommand(_ => StartBatch(), _ => !IsBusy && Files.Count > 0);
            CancelCommand = new RelayCommand(_ => CancelBatch(), _ => IsBusy);
            PrevPageCommand = new RelayCommand(_ => StepPage(-1), _ => !IsBusy && _pageIndex > 0);
            NextPageCommand = new RelayCommand(_ => StepPage(1), _ => !IsBusy && _pageIndex + 1 < CurrentPageCount);

            ShowEmpty();
        }

        // -- 视图注入的钩子（ViewModel 不碰系统对话框） -----------------------
        public Func<IReadOnlyList<string>> PickFiles { get; set; }

        /// <summary>
        /// 水印添加完成后选择保存位置。参数：建议初始目录、本次产物文件名列表；
        /// 返回：单文件时为完整目标文件路径，多文件时为目标目录；<c>null</c> = 用户取消。
        /// </summary>
        public Func<string, IReadOnlyList<string>, string> PickSaveLocation { get; set; }

        public Action<string, string> ShowMessage { get; set; }

        public ParamPanelViewModel Param { get; }
        public ObservableCollection<FileItemViewModel> Files { get; } = new ObservableCollection<FileItemViewModel>();

        public RelayCommand AddFilesCommand { get; }
        public RelayCommand RemoveSelectedCommand { get; }
        public RelayCommand ClearFilesCommand { get; }
        public RelayCommand ResetDefaultsCommand { get; }
        public RelayCommand StartCommand { get; }
        public RelayCommand CancelCommand { get; }
        public RelayCommand PrevPageCommand { get; }
        public RelayCommand NextPageCommand { get; }

        private int CurrentPageCount => _selectedFile?.PageCount ?? 1;

        // -- 文件列表 ---------------------------------------------------------

        public FileItemViewModel SelectedFile
        {
            get => _selectedFile;
            set
            {
                if (!Set(ref _selectedFile, value)) return;
                _pageIndex = 0;
                UpdatePageNav();
                // 切文件：旧帧属于别的文件，不能留在屏幕上，走载入态
                RequestPreview(true);
            }
        }

        public string FileCountText => Files.Count + " 个文件";

        /// <summary>
        /// 把文件（或文件夹里的文件）加入列表。**先探测再解密**：DLP 解密可能耗时，
        /// 放到线程池里做，UI 不卡；结果统一切回 UI 线程再进集合。
        /// </summary>
        public void AddFiles(IReadOnlyList<string> paths)
        {
            if (paths == null || paths.Count == 0) return;
            var fresh = new List<string>();
            var existing = new HashSet<string>(Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            foreach (var raw in paths)
            {
                var p = Path.GetFullPath(raw);
                if (Directory.Exists(p))
                {
                    foreach (var child in Directory.EnumerateFiles(p))
                        if (MediaCatalog.IsSupported(child) && existing.Add(child)) fresh.Add(child);
                }
                else if (MediaCatalog.IsSupported(p) && existing.Add(p))
                {
                    fresh.Add(p);
                }
            }
            if (fresh.Count == 0) return;

            StatusText = "正在探测文件…";
            Task.Run(() =>
            {
                var resolved = new List<(string Path, string Read, string Note, int Pages, string Error)>();
                foreach (var path in fresh)
                {
                    try
                    {
                        var r = DlpLayer.Resolve(path);
                        if (!r.Ok)
                        {
                            resolved.Add((path, path, "解密失败", 1, r.Message ?? "受加密保护，无法解密"));
                            continue;
                        }
                        var read = r.ReadPath ?? path;
                        var note = r.State == DlpState.Decrypted
                            ? "已解密"
                            : r.State == DlpState.Direct ? "直接读取" : string.Empty;
                        int pages;
                        using (var doc = new MediaDocument(path, read)) pages = Math.Max(1, doc.PageCount);
                        resolved.Add((path, read, note, pages, null));
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("[files] 探测失败 " + path + "：" + ex.Message);
                        resolved.Add((path, path, "无法打开", 1, ex.Message));
                    }
                }
                try
                {
                    _dispatcher.BeginInvoke(new Action(() =>
                    {
                        // 窗口可能在 DLP 探测（最长可达分钟级）期间被关闭：那时 VM 已 Dispose，
                        // 再往 Files 里塞条目会访问已停用的 PreviewService，必须直接丢弃。
                        if (_disposed) return;
                        try { FinishAdd(resolved); }
                        catch (Exception ex) { Log.Error("[files] 完成添加时异常", ex); }
                    }));
                }
                catch (Exception ex)
                {
                    Log.Warn("[files] 探测完成但窗口已关闭：" + ex.Message);
                }
            });
        }

        private void FinishAdd(List<(string Path, string Read, string Note, int Pages, string Error)> resolved)
        {
            var failures = new List<string>();
            foreach (var item in resolved)
            {
                var vm = new FileItemViewModel(item.Path)
                {
                    ReadPath = item.Read,
                    DlpText = item.Note,
                    PageCount = item.Pages,
                };
                Files.Add(vm);
                if (item.Error != null) failures.Add(Path.GetFileName(item.Path) + "：" + item.Error);
            }
            Raise(nameof(FileCountText));
            RefreshCommands();
            if (SelectedFile == null && Files.Count > 0) SelectedFile = Files[0];
            StatusText = failures.Count == 0
                ? "已添加 " + resolved.Count + " 个文件"
                : "已添加 " + (resolved.Count - failures.Count) + " 个，失败 " + failures.Count + " 个";
            if (failures.Count > 0)
                ShowMessage?.Invoke("部分文件无法添加", string.Join(Environment.NewLine, failures.Take(8)));
        }

        private void RemoveSelected(System.Collections.IList selected)
        {
            if (selected == null) return;
            var victims = selected.Cast<FileItemViewModel>().ToList();
            foreach (var v in victims)
            {
                Files.Remove(v);
                // 加密文件的 ReadPath 指向解密出的临时明文：移除即立刻删，不能等退出才清。
                // DlpLayer.Release 只认 wm-dlp- 目录，普通文件传进去是空操作，不会碰原件。
                DlpLayer.Release(v.ReadPath);
            }
            if (SelectedFile != null && !Files.Contains(SelectedFile))
                SelectedFile = Files.FirstOrDefault();
            Raise(nameof(FileCountText));
            RefreshCommands();
            StatusText = "已删除 " + victims.Count + " 个文件";
        }

        private void ClearFiles()
        {
            _preview.Cancel();
            _generation++;
            foreach (var file in Files) DlpLayer.Release(file.ReadPath);
            Files.Clear();
            SelectedFile = null;
            _pageIndex = 0;
            _previewImage = null;
            _writeable = null;
            Raise(nameof(PreviewImage), nameof(FileCountText));
            ShowEmpty();
            RefreshCommands();
            StatusText = "已清空文件列表";
        }

        // -- 预览 -------------------------------------------------------------

        public BitmapSource PreviewImage
        {
            get => _previewImage;
            private set => Set(ref _previewImage, value);
        }

        public PreviewState PreviewState
        {
            get => _previewState;
            private set
            {
                if (!Set(ref _previewState, value)) return;
                Raise(nameof(IsEmpty), nameof(IsLoading), nameof(IsReady), nameof(IsError));
            }
        }

        public bool IsEmpty => _previewState == PreviewState.Empty;
        public bool IsLoading => _previewState == PreviewState.Loading;
        public bool IsReady => _previewState == PreviewState.Ready;
        public bool IsError => _previewState == PreviewState.Error;
        public bool ShowPageNav => (_selectedFile?.PageCount ?? 1) > 1;

        public string PlaceholderText { get => _placeholderText; private set => Set(ref _placeholderText, value); }
        public string ErrorText { get => _errorText; private set => Set(ref _errorText, value); }
        public string InfoText { get => _infoText; private set => Set(ref _infoText, value); }
        public string PageText { get => _pageText; private set => Set(ref _pageText, value); }

        private DispatcherTimer NewTimer(int ms, Action tick)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (_, __) => { timer.Stop(); tick(); };
            return timer;
        }

        /// <summary>排一次预览。批处理期间一律不排（预览与批处理会叠加两份全分辨率图像）。</summary>
        public void SchedulePreview(int delayMs)
        {
            if (IsBusy) return;
            var timer = delayMs <= ResizeDebounceMs ? _resizeTimer : _specTimer;
            timer.Stop();
            timer.Start();
        }

        /// <summary>画布尺寸变化：90ms 防抖，比参数变化更跟手。</summary>
        public void SetCanvasSize(int width, int height)
        {
            _canvasW = Math.Max(40, width);
            _canvasH = Math.Max(40, height);
            if (Files.Count > 0) SchedulePreview(ResizeDebounceMs);
        }

        public void StepPage(int delta)
        {
            var max = CurrentPageCount;
            var next = Math.Min(max - 1, Math.Max(0, _pageIndex + delta));
            if (next == _pageIndex) return;
            _pageIndex = next;
            UpdatePageNav();
            // 翻页同切文件：显示的是另一页，旧帧必须让位
            RequestPreview(true);
        }

        private void UpdatePageNav()
        {
            var total = Math.Max(1, CurrentPageCount);
            PageText = (_pageIndex + 1) + " / " + total;
            Raise(nameof(ShowPageNav));
            RefreshCommands();
        }

        /// <summary>
        /// 排一帧预览。<paramref name="forceLoading"/> 只在「首次 / 切文件 / 翻页 /
        /// 从错误态恢复」时为 true —— 对应原版 <c>_need_loading</c> 的置位时机。
        ///
        /// **调参与画布缩放一律保留上一帧**：不切 Loading、不清信息行、不隐藏
        /// <c>PreviewImage</c>，新帧到了原地替换。原 Python 版正是这么做的
        /// （<c>_on_spec_change</c> 只调 <c>_schedule_preview</c>，从不碰
        /// <c>_need_loading</c>），所以拖滑杆时看到的是「旧帧 → 新帧」一次替换；
        /// 若每次都切载入态，Image 的 Visibility 会 Visible→Collapsed→Visible，
        /// 中间那帧空白就是用户说的「一闪一闪」。
        /// </summary>
        private void RequestPreview(bool forceLoading = false)
        {
            if (IsBusy) return;
            _generation++;
            var item = SelectedFile;
            if (item == null)
            {
                ShowEmpty();
                return;
            }

            var hasFrame = _previewState == PreviewState.Ready && _previewImage != null;
            if (forceLoading || !hasFrame)
            {
                InfoText = string.Empty;
                PreviewState = PreviewState.Loading;
                PlaceholderText = "正在生成预览…";
            }

            _preview.Enqueue(new PreviewService.Request
            {
                // 预览与批处理都读「明文路径」：加密文件在添加阶段已解密到受控临时目录
                Path = item.ReadPath ?? item.Path,
                Page = _pageIndex,
                Spec = Param.Spec,
                CanvasWidth = _canvasW,
                CanvasHeight = _canvasH,
                Generation = _generation,
            });
        }

        private void OnPreviewRendered(PreviewResult result, long generation)
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                // 过期帧（含被取消的）既不能贴图也不能当错误处理，否则拖滑块时预览区反复闪红
                if (generation != _generation || result.Cancelled || IsBusy) return;
                if (result.Problem != null)
                {
                    ShowError(result.Problem);
                    return;
                }
                if (result.Image == null)
                {
                    ShowError("预览渲染失败：文件无法打开或页面不存在");
                    return;
                }

                // 同尺寸复用 WriteableBitmap：原地写像素，Image.Source 不换对象
                var bitmap = BitmapBridge.ToBitmapSource(result.Image, Color.White, ref _writeable);
                PreviewImage = bitmap;
                if (_selectedFile != null && result.PageCount > 0 && _selectedFile.PageCount != result.PageCount)
                {
                    _selectedFile.PageCount = result.PageCount;
                    UpdatePageNav();
                }

                var nativeW = result.NativeWidth > 0 ? result.NativeWidth : result.PageWidth;
                var nativeH = result.NativeHeight > 0 ? result.NativeHeight : result.PageHeight;
                var factor = nativeW > 0 ? bitmap.PixelWidth / nativeW : 1.0;
                InfoText = "原图 " + Math.Round(nativeW) + "×" + Math.Round(nativeH) +
                           " · 预览 " + (factor * 100).ToString("F0") + "%";
                PreviewState = PreviewState.Ready;
                // 不再每帧刷状态栏：状态文字跟着变也会造成「闪」的观感
            }), DispatcherPriority.Background);
        }

        private void ShowEmpty()
        {
            _previewImage = null;
            _writeable = null;
            Raise(nameof(PreviewImage));
            InfoText = string.Empty;
            ErrorText = string.Empty;
            PlaceholderText = "把文件拖到这里，或点击「选择文件」";
            PreviewState = PreviewState.Empty;
        }

        private void ShowError(string message)
        {
            _previewImage = null;
            _writeable = null;
            Raise(nameof(PreviewImage));
            InfoText = string.Empty;
            ErrorText = message;
            PreviewState = PreviewState.Error;
        }

        // -- 批处理 -----------------------------------------------------------

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (!Set(ref _isBusy, value)) return;
                Param.IsFrozen = value;
                // 底部只有一个按钮：状态一变，文案和命令一起换，界面才有「原地变形」的反馈
                Raise(nameof(PrimaryCommand), nameof(PrimaryButtonText));
                RefreshCommands();
            }
        }

        /// <summary>
        /// 单按钮状态机：空闲 = 开始，处理中 = 取消。
        /// 原版那个独立的「取消」按钮 99% 时间是灰的、能点的窗口又太短（§3.12），已删除。
        /// </summary>
        public RelayCommand PrimaryCommand => IsBusy ? CancelCommand : StartCommand;
        public string PrimaryButtonText => IsBusy ? "取消处理" : "开始添加水印";

        public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
        public string LastLog { get => _lastLog; private set => Set(ref _lastLog, value); }

        private void StartBatch()
        {
            if (Files.Count == 0)
            {
                ShowMessage?.Invoke("提示", "请先添加要处理的文件。");
                return;
            }

            // 先作废在飞的预览：避免两份全分辨率图像并存
            _preview.Cancel();
            _generation++;
            _specTimer.Stop();
            _resizeTimer.Stop();

            // 产物先写受控暂存目录：用户还没选保存位置，绝不能先落到原目录
            CleanStaging();
            var staging = Path.Combine(Path.GetTempPath(), "WatermarkTool", "staging",
                Guid.NewGuid().ToString("N"));
            _stagingDir = staging;

            var snapshot = Files.ToList();
            var readMap = snapshot.ToDictionary(f => f.Path, f => f.ReadPath ?? f.Path, StringComparer.OrdinalIgnoreCase);
            var spec = Param.Spec;
            var cts = new CancellationTokenSource();
            _batchCts = cts;

            IsBusy = true;
            StatusText = "正在处理…";
            LastLog = string.Empty;

            Task.Run(() =>
            {
                BatchResult result;
                try
                {
                    result = BatchRunner.Run(
                        snapshot.Select(f => f.Path).ToList(),
                        spec,
                        staging,
                        p => readMap.TryGetValue(p, out var rp) ? rp : p,
                        p => _dispatcher.BeginInvoke(new Action(() =>
                        {
                            // 进度条已移除：状态文字是唯一反馈，空标签补「第 i / n 个」
                            StatusText = string.IsNullOrEmpty(p.Label)
                                ? "正在处理 " + (p.FileIndex + 1) + " / " + p.FileCount
                                : p.Label;
                        })),
                        msg => _dispatcher.BeginInvoke(new Action(() => LastLog = msg)),
                        cts.Token);
                }
                catch (Exception ex)
                {
                    Log.Error("[batch] 批处理异常", ex);
                    result = new BatchResult();
                    result.Failed.Add(("批处理", ex.Message));
                }
                _dispatcher.BeginInvoke(new Action(() => FinishBatch(result)));
            });
        }

        private void CancelBatch()
        {
            _batchCts?.Cancel();
            StatusText = "正在取消…";
        }

        /// <summary>
        /// 批处理结束：有产物就弹「选择保存位置」，确认后写入；取消则全部丢弃。
        /// 暂存目录无论成败都清理，失败明细照旧弹框。
        /// </summary>
        private void FinishBatch(BatchResult result)
        {
            _batchCts?.Dispose();
            _batchCts = null;
            IsBusy = false;

            var outputs = result.Outputs.Where(File.Exists).ToList();
            var savedCount = 0;
            string savedTo = null;
            string saveError = null;

            try
            {
                if (!result.Cancelled && outputs.Count > 0)
                {
                    var names = outputs.Select(Path.GetFileName).ToList();
                    var target = PickSaveLocation?.Invoke(SuggestedDir(), names);
                    if (!string.IsNullOrEmpty(target))
                        savedCount = SaveOutputs(outputs, target, out savedTo);
                }
            }
            catch (Exception ex)
            {
                Log.Error("[batch] 保存产物失败", ex);
                saveError = ex.Message;
            }
            finally
            {
                CleanStaging();
            }

            if (result.Cancelled)
            {
                StatusText = "已取消，未保存文件";
            }
            else if (saveError != null)
            {
                StatusText = "保存失败：" + saveError;
                ShowMessage?.Invoke("保存失败", saveError);
            }
            else if (savedCount > 0)
            {
                StatusText = "完成：已保存 " + savedCount + " 个文件 → " + savedTo;
            }
            else if (outputs.Count > 0)
            {
                StatusText = "处理完成：已取消保存，未写入文件";
            }
            else
            {
                StatusText = "完成：成功 0 个，失败 " + result.Failed.Count + " 个";
            }

            if (result.Failed.Count > 0)
            {
                var detail = string.Join(Environment.NewLine,
                    result.Failed.Take(10).Select(f => Path.GetFileName(f.Path) + "：" + f.Error));
                ShowMessage?.Invoke("部分文件处理失败", detail);
            }

            // 批处理结束后重新排一次预览，让画布回到当前参数
            SchedulePreview(SpecDebounceMs);
        }

        private string SuggestedDir()
        {
            var first = Files.FirstOrDefault();
            if (first != null)
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(first.Path));
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
            }
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }

        /// <summary>把暂存产物搬到选定位置；同名自动加序号，绝不覆盖。</summary>
        private static int SaveOutputs(IList<string> outputs, string target, out string location)
        {
            // 单文件：视图给的是完整目标路径（可改文件名）；多文件：给的是目录。
            var explicitFile = outputs.Count == 1 && !Directory.Exists(target);
            var dir = explicitFile
                ? Path.GetDirectoryName(Path.GetFullPath(target))
                : Path.GetFullPath(target);
            if (string.IsNullOrEmpty(dir)) dir = Path.GetPathRoot(Path.GetFullPath(target));
            Directory.CreateDirectory(dir);
            location = dir;

            var moved = 0;
            foreach (var src in outputs)
            {
                var dst = explicitFile
                    ? Path.GetFullPath(target)
                    : Path.Combine(dir, Path.GetFileName(src));
                dst = MediaCatalog.UniquePath(dst);
                MoveOrCopy(src, dst);
                moved++;
            }
            return moved;
        }

        private static void MoveOrCopy(string src, string dst)
        {
            try
            {
                File.Move(src, dst);
            }
            catch (IOException)
            {
                // 跨卷时 .NET Framework 的 File.Move 不支持，退化为复制 + 删除
                File.Copy(src, dst, false);
                try { File.Delete(src); } catch { /* 暂存目录随后整体清理 */ }
            }
            catch (UnauthorizedAccessException)
            {
                File.Copy(src, dst, false);
                try { File.Delete(src); } catch { /* 同上 */ }
            }
        }

        private void CleanStaging()
        {
            var dir = _stagingDir;
            _stagingDir = null;
            if (string.IsNullOrEmpty(dir)) return;
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch (Exception ex)
            {
                Log.Warn("[batch] 清理暂存目录失败 " + dir + "：" + ex.Message);
            }
        }

        private void RefreshCommands()
        {
            AddFilesCommand.Refresh();
            RemoveSelectedCommand.Refresh();
            ClearFilesCommand.Refresh();
            ResetDefaultsCommand.Refresh();
            StartCommand.Refresh();
            CancelCommand.Refresh();
            PrevPageCommand.Refresh();
            NextPageCommand.Refresh();
        }

        public void Dispose()
        {
            if (_disposed) return;   // 窗口 Closed 与自检收尾可能各调一次，必须幂等
            _disposed = true;
            _specTimer.Stop();
            _resizeTimer.Stop();
            _batchCts?.Cancel();
            _preview.Dispose();
            CleanStaging();
            DlpLayer.ReleaseAll();
        }
    }
}
