using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using PdfSharp.Drawing;
using PdfSharp.Pdf.IO;
using SixLabors.ImageSharp.Formats.Png;
using WatermarkTool.Core.Imaging;
using WatermarkTool.Core.Rendering;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.Core.Media
{
    /// <summary>
    /// PDF 输出：每页插入**一张**按页面尺寸缓存的透明图层，而不是几千次矢量文字绘制。
    ///
    /// 两个必须守住的性质：
    ///   * **alpha 必须保留**：图层是带 alpha 的 PNG，PDFsharp 会写成 SMask；若丢失会表现为
    ///     「整页被不透明层盖住」。因此文档版本至少要 1.4。
    ///   * **/Rotate 页必须补偿**：PDF 的绘制坐标系是 MediaBox（未旋转），而用户看到的是旋转
    ///     后的视觉页。这里采取「**在 MediaBox 坐标系里按（角度 − rotate）渲染**」：图层不旋转、
    ///     像素不重采样，平铺网格天然铺满整页；显示时阅读器把页面转正，角度正好回到用户设定值。
    ///     比「渲染视觉尺寸图层再旋转图片」更稳（后者实测会整体偏向一侧、末行被切）。
    ///
    /// PDFsharp 1.50 的坑（实测，见 <c>tools/DiagRotate</c>）：<c>PdfPage.Width/Height</c> 在
    /// /Rotate 90 时返回**视觉尺寸**（842×595），<c>XGraphics</c> 的坐标系就是这套视觉尺寸、
    /// y 轴向下、只做一次「高度 = 视觉高」的翻转，**不含任何旋转矩阵** —— 内容流始终活在
    /// MediaBox 坐标系里。所以按 MediaBox 尺寸画 595×842 的图会被平移 <c>0 -247</c>
    /// （= 视觉高 595 − MediaBox 高 842），整体漏掉一段。修正：把这一偏移显式补回去。
    /// 顺带说明 <c>page.Rotate = 0</c> 无效（<c>Width/Height</c> 已缓存），别走那条路。
    /// </summary>
    public static class PdfWatermarkWriter
    {
        private const long LayerCacheBytes = 256L * 1024 * 1024;

        private sealed class CachedLayer
        {
            public XImage Image;
            public MemoryStream Stream;
            public long Cost;
            public long Stamp;
        }

        /// <summary>逐页加水印并写出新文件，返回页数。</summary>
        public static int Write(string srcPath, string dstPath, WatermarkSpec spec,
            Action<int, int, string> progress = null, CancellationToken ct = default)
        {
            var doc = PdfReader.Open(srcPath, PdfDocumentOpenMode.Modify);
            var cache = new Dictionary<string, CachedLayer>(StringComparer.Ordinal);
            var totalCost = 0L;
            var stamp = 0L;
            var specKey = spec.RenderKey();
            var partPath = dstPath + ".part";
            var pageCount = doc.PageCount;

            try
            {
                // 透明度（alpha 图层）需要 PDF 1.4+；只升不降，避免把新文件降级
                if (doc.Version < 14) doc.Version = 14;

                for (var index = 0; index < pageCount; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    var page = doc.Pages[index];
                    var box = page.MediaBox;
                    var mediaW = box.Width;
                    var mediaH = box.Height;
                    var rot = ((page.Rotate % 360) + 360) % 360;

                    // 大页面自动降倍率（A0 2× -> 1×）：版式不受影响，只降光栅密度
                    var effScale = WatermarkRenderer.PdfEffectiveScale(mediaW, mediaH);
                    var key = specKey + "|" + rot + "|" + effScale.ToString("F2") + "|" +
                              (int)Math.Round(mediaW) + "x" + (int)Math.Round(mediaH);

                    if (!cache.TryGetValue(key, out var cached))
                    {
                        // 显示时会被顺时针转 rot 度，所以绘制角度先减掉 rot，转正后回到用户设定值
                        var drawn = spec;
                        if (rot != 0)
                        {
                            drawn = spec.Clone();
                            drawn.Angle = SpecMath.WrapDeg(spec.Angle - rot);
                        }

                        var layer = WatermarkRenderer.RenderLayer(mediaW, mediaH, drawn, effScale, ct);
                        var stream = new MemoryStream();
                        using (var image = layer.ToImageSharp())
                        {
                            image.Save(stream, new PngEncoder { ColorType = PngColorType.RgbWithAlpha });
                        }
                        stream.Position = 0;
                        cached = new CachedLayer
                        {
                            Image = XImage.FromStream(stream),
                            Stream = stream,
                            Cost = stream.Length * 4,
                            Stamp = ++stamp,
                        };
                        cache[key] = cached;
                        totalCost += cached.Cost;

                        // 预算裁剪：正在用的这条永不淘汰，其余按插入顺序淘汰
                        if (totalCost > LayerCacheBytes && cache.Count > 1)
                        {
                            string oldestKey = null;
                            var oldestStamp = long.MaxValue;
                            foreach (var pair in cache)
                            {
                                if (ReferenceEquals(pair.Value, cached)) continue;
                                if (pair.Value.Stamp < oldestStamp)
                                {
                                    oldestStamp = pair.Value.Stamp;
                                    oldestKey = pair.Key;
                                }
                            }
                            if (oldestKey != null)
                            {
                                totalCost -= cache[oldestKey].Cost;
                                cache.Remove(oldestKey);
                            }
                        }
                    }

                    // PDFsharp 的坐标空间是「视觉尺寸 + y 向下」，而内容流落在 MediaBox 坐标系。
                    // 两者高度差（rotate 90/270 时非零）必须补上，否则图层整体漏一段。
                    var visualH = page.Height.Point;
                    var offsetY = visualH - box.Y1 - mediaH;
                    using (var gfx = XGraphics.FromPdfPage(page))
                    {
                        gfx.DrawImage(cached.Image, box.X1, offsetY, mediaW, mediaH);
                    }

                    progress?.Invoke(index + 1, pageCount, "第 " + (index + 1) + "/" + pageCount + " 页");
                }

                // 先写 .part 再替换：写坏 / 中断只影响 .part，绝不留下半成品
                doc.Save(partPath);
            }
            catch
            {
                Discard(partPath);
                throw;
            }
            finally
            {
                foreach (var pair in cache) pair.Value.Stream?.Dispose();
                cache.Clear();
                doc.Close();
            }

            try
            {
                // 目标已存在就让 Move 抛错 —— 「绝不覆盖原文件」是硬契约，不做静默删除
                File.Move(partPath, dstPath);
            }
            catch
            {
                Discard(partPath);
                throw;
            }
            return pageCount;
        }

        private static void Discard(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // 残留清理失败不能掩盖真正的原因
            }
        }
    }
}
