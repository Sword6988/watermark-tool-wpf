using System;
using System.Threading;
using WatermarkTool.Core.Rendering;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.App.Services
{
    /// <summary>
    /// 预览后台线程：对应原版 <c>wm/ui/preview_job.py</c> + <c>app.py</c> 的
    /// 「后台线程算 → 结果进队列 → 主线程轮询」模型。
    ///
    /// 这里用「**单槽待办 + 单工作线程**」而不是每改一次参数就起一个任务：
    /// 新的请求直接覆盖旧待办，旧任务通过 <see cref="CancellationToken"/> 尽快退出，
    /// 于是拖动滑块时不会堆积几十个渲染任务把 CPU / 内存打满。
    /// </summary>
    public sealed class PreviewService : IDisposable
    {
        public sealed class Request
        {
            public string Path;
            public int Page;
            public WatermarkSpec Spec;
            public int CanvasWidth;
            public int CanvasHeight;
            public long Generation;
        }

        private readonly object _gate = new object();
        private readonly Thread _worker;
        private Request _pending;
        private CancellationTokenSource _currentCts;
        private volatile bool _stop;

        /// <summary>在工作线程上触发。订阅方负责切回 UI 线程。</summary>
        public event Action<PreviewResult, long> Rendered;

        public PreviewService()
        {
            _worker = new Thread(Loop)
            {
                IsBackground = true,
                Name = "WatermarkTool.Preview",
            };
            _worker.Start();
        }

        /// <summary>
        /// 投递请求；同槽内未开工的请求会被直接替换（防抖后的最后一次生效）。
        ///
        /// 新参数一到就 <c>Cancel</c> 正在跑的旧帧：渲染内部按 token 布置了检查点
        /// （<c>PreviewRenderer.Render</c> / <c>RenderOverlay</c>），旧帧会尽早返回
        /// <c>Cancelled</c> 而不是跑满整块大图。否则连续拖滑块时每个旧帧都要算完，
        /// CPU 空转、最终帧还得排队，手感发黏。过期结果由调用方的 generation 检查丢弃。
        /// </summary>
        public void Enqueue(Request request)
        {
            if (_stop) return;
            lock (_gate)
            {
                _pending = request;
                // _currentCts 只在 worker 的 finally 内置 null 后才 Dispose；此处仍在锁内，
                // 读到的若非 null 就一定还没被 Dispose，Cancel 是安全的。
                _currentCts?.Cancel();
                Monitor.Pulse(_gate);
            }
        }

        /// <summary>取消当前渲染并清空待办（切换文件 / 开始批处理时用）。</summary>
        public void Cancel()
        {
            lock (_gate)
            {
                _pending = null;
                _currentCts?.Cancel();
            }
        }

        private void Loop()
        {
            while (true)
            {
                Request request;
                lock (_gate)
                {
                    while (_pending == null && !_stop) Monitor.Wait(_gate, 200);
                    if (_stop) return;
                    request = _pending;
                    _pending = null;
                }
                if (request == null) continue;

                // 每次开工前把上一轮的 token 作废；新请求会把旧渲染尽早打断
                CancellationTokenSource cts;
                lock (_gate)
                {
                    _currentCts?.Cancel();
                    cts = new CancellationTokenSource();
                    _currentCts = cts;
                }

                PreviewResult result;
                try
                {
                    result = PreviewRenderer.Render(request.Path, request.Page, request.Spec,
                        request.CanvasWidth, request.CanvasHeight, cts.Token);
                }
                catch (Exception ex)
                {
                    result = new PreviewResult { Problem = "预览渲染失败：" + ex.GetType().Name + "：" + ex.Message };
                }
                finally
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(_currentCts, cts)) _currentCts = null;
                    }
                    cts.Dispose();
                }

                Rendered?.Invoke(result, request.Generation);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _stop = true;
                _pending = null;
                _currentCts?.Cancel();
                Monitor.PulseAll(_gate);
            }
            _worker.Join(2000);
        }
    }
}
