using System;
using System.Drawing;
using System.Threading;
using WatermarkTool.Core.Imaging;
using WatermarkTool.Core.Media;
using WatermarkTool.Core.Rendering;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.Core.Rendering
{
    /// <summary>预览结果：成功时带图像与页面尺寸，失败时带一条**可直接显示**的原因。</summary>
    public sealed class PreviewResult
    {
        public RgbaImage Image { get; set; }
        /// <summary>栅格化后的底图尺寸（合成水印层前）。</summary>
        public double PageWidth { get; set; }
        public double PageHeight { get; set; }
        /// <summary>页面原生尺寸：图片是像素，PDF 是「点」。信息行「原图 W×H」用它。</summary>
        public double NativeWidth { get; set; }
        public double NativeHeight { get; set; }
        /// <summary>总页数，供页码导航直接取用，无需再打开一次文档。</summary>
        public int PageCount { get; set; } = 1;
        public string Problem { get; set; }
        public bool Cancelled { get; set; }
    }

    /// <summary>
    /// 预览渲染（纯函数，无 UI 依赖）：打开文档 → 按画布尺寸 fit → 渲染底图与水印层并合成。
    ///
    /// 页面坐标系取**栅格化后的像素尺寸**：因为所有尺度参数都是短边百分比，只要底图与
    /// 水印层用同一套坐标，等比缩放后视觉与最终输出完全一致（无需任何补偿系数）。
    /// </summary>
    public static class PreviewRenderer
    {
        public static PreviewResult Render(string path, int page, WatermarkSpec spec,
            int canvasWidth, int canvasHeight, CancellationToken ct = default)
        {
            var problem = Dlp.DlpLayer.PlaintextProblem(path);
            if (problem != null) return new PreviewResult { Problem = problem };

            MediaDocument doc = null;
            try
            {
                ct.ThrowIfCancellationRequested();
                doc = new MediaDocument(path);

                var pad = 12;
                var availW = Math.Max(40, canvasWidth - 2 * pad);
                var availH = Math.Max(40, canvasHeight - 2 * pad);

                // 先按「点/像素」尺寸估一次显示倍率，再据此决定 PDF 的栅格 dpi
                var pagePoints = doc.PageSize(page);
                var guess = Math.Min(availW / Math.Max(1.0, pagePoints.Width),
                    availH / Math.Max(1.0, pagePoints.Height));
                guess = Math.Max(0.02, Math.Min(guess, 4.0));
                var dpi = doc.IsPdf ? Math.Max(30, Math.Min(240, (int)Math.Round(72 * guess))) : 96;

                ct.ThrowIfCancellationRequested();
                var baseImage = doc.PageImage(page, dpi);
                var pageW = baseImage.Width;
                var pageH = baseImage.Height;

                var scale = Math.Min(availW / Math.Max(1.0, pageW), availH / Math.Max(1.0, pageH));
                scale = Math.Max(0.02, Math.Min(scale, 4.0));
                var dispW = Math.Max(1, (int)Math.Round(pageW * scale));
                var dispH = Math.Max(1, (int)Math.Round(pageH * scale));

                if (baseImage.Width != dispW || baseImage.Height != dispH)
                    baseImage = baseImage.Resize(dispW, dispH);
                ct.ThrowIfCancellationRequested();

                var layer = WatermarkRenderer.RenderOverlay(pageW, pageH, spec, scale, ct);
                if (layer.Width != baseImage.Width || layer.Height != baseImage.Height)
                    layer = layer.Resize(baseImage.Width, baseImage.Height);

                baseImage.Blit(layer, 0, 0);
                return new PreviewResult
                {
                    Image = baseImage,
                    PageWidth = pageW,
                    PageHeight = pageH,
                    NativeWidth = pagePoints.Width,
                    NativeHeight = pagePoints.Height,
                    PageCount = Math.Max(1, doc.PageCount),
                    // 预览图带着 alpha 由界面合成到底色上：透明底 PNG 的预览更接近真实观感
                    Problem = null,
                };
            }
            catch (OperationCanceledException)
            {
                return new PreviewResult { Cancelled = true };
            }
            catch (PasswordRequiredException ex)
            {
                return new PreviewResult { Problem = ex.Message };
            }
            catch (TextBlockRenderer.BlockTooLargeException ex)
            {
                return new PreviewResult { Problem = ex.Message };
            }
            catch (Exception ex)
            {
                return new PreviewResult
                {
                    Problem = "预览渲染失败：" + ex.GetType().Name + "：" + ex.Message,
                };
            }
            finally
            {
                doc?.Dispose();
            }
        }
    }
}
