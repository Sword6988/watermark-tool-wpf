using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using WatermarkTool.Core.Imaging;
using WatermarkTool.Core.Layout;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.Core.Rendering
{
    /// <summary>
    /// 渲染层：透明全页水印层（预览 / PDF / 图片共用同一份版式结果）。
    ///
    /// 统一走「透明全页 RGBA 水印层」的好处：
    ///   * 版式与各输出路径逐像素同构；
    ///   * PDF 每页只插入**一张**按页面尺寸缓存的图层，避免几千次矢量文字绘制；
    ///   * 块数与间距恒在原生 1:1 页面坐标系计算，<c>scale</c> 只影响块位图的光栅密度，
    ///     所以「图片 = PDF」「预览 = 输出」两条契约在任何倍率下都成立。
    /// </summary>
    public static class WatermarkRenderer
    {
        /// <summary>小图的光栅超采样倍率（超采样后降采样回原尺寸，边缘更平滑）。</summary>
        public const double ImageRenderScale = 2.0;

        /// <summary>图片超采样的像素预算：源图超过这个像素数就直接用 1×。</summary>
        public const long ImageSsMaxPixels = 8_000_000;

        /// <summary>预览水印层的像素预算（超过就降光栅倍率，版式不受影响）。</summary>
        public const long PreviewSsMaxPixels = 16_000_000;

        /// <summary>PDF 光栅倍率上限（72dpi * 2 = 144dpi）。</summary>
        public const double PdfRenderScale = 2.0;

        /// <summary>PDF 图层的像素预算：单页 2× 图层超过它就降倍率。</summary>
        public const long PdfSsMaxPixels = 8_000_000;

        public const double PdfMinRenderScale = 1.0;
        public const double PdfScaleQuantum = 0.5;

        /// <summary>一次渲染所需的「版式 + 块位图」，供整层合成复用。</summary>
        private sealed class Prepared
        {
            public List<PointF> Placements;
            public RgbaImage InkBlock;
            public double InkX;
            public double InkY;
        }

        private static Prepared Prepare(double nativeW, double nativeH, WatermarkSpec spec, double scale,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (nativeW <= 0 || nativeH <= 0) return null;

            var size = LayoutEngine.FontPx(spec, nativeW, nativeH);
            var geometry = LayoutEngine.Geometry(spec, size);
            var placements = LayoutEngine.ComputePlacements(nativeW, nativeH,
                geometry.BlockWidth, geometry.BlockHeight, spec, geometry.Ink);

            var block = LayoutEngine.RenderBlock(spec, size * scale);
            ct.ThrowIfCancellationRequested();

            // 裁到自身墨迹 bbox 再**精确拉伸**到 round(墨迹 × scale)：字形外接框并非严格线性
            // 缩放，只按「缩放块自身 bbox」对齐会让对面边漂移，破坏「贴边」的精确性。
            var bounds = block.InkBounds();
            var inkBlock = bounds.IsEmpty ? block : block.Crop(bounds);
            var targetW = Math.Max(1, (int)Math.Round(geometry.Ink.Width * scale));
            var targetH = Math.Max(1, (int)Math.Round(geometry.Ink.Height * scale));
            if (inkBlock.Width != targetW || inkBlock.Height != targetH)
                inkBlock = inkBlock.Resize(targetW, targetH);

            return new Prepared
            {
                Placements = placements,
                InkBlock = inkBlock,
                InkX = geometry.Ink.X,
                InkY = geometry.Ink.Y,
            };
        }

        /// <summary>
        /// 渲染透明水印层：版式恒按原生（1:1）页面坐标系计算，只有块位图按 <paramref name="scale"/>
        /// 光栅化并按自身墨迹 bbox 对齐。返回的图层尺寸 = <c>页面尺寸 × scale</c>。
        /// </summary>
        public static RgbaImage RenderLayer(double pageW, double pageH, WatermarkSpec spec, double scale,
            CancellationToken ct = default)
        {
            var s = Math.Max(1e-3, scale);
            var layerW = Math.Max(1, (int)Math.Round(pageW * s));
            var layerH = Math.Max(1, (int)Math.Round(pageH * s));
            var layer = RgbaImage.Transparent(layerW, layerH);
            if (pageW <= 0 || pageH <= 0) return layer;

            var prepared = Prepare(pageW, pageH, spec, s, ct);
            if (prepared == null) return layer;

            var index = 0;
            foreach (var placement in prepared.Placements)
            {
                if ((index++ & 63) == 0) ct.ThrowIfCancellationRequested();
                var x = (int)Math.Round((placement.X + prepared.InkX) * s);
                var y = (int)Math.Round((placement.Y + prepared.InkY) * s);
                layer.Blit(prepared.InkBlock, x, y);
            }
            return layer;
        }

        /// <summary>
        /// 预览 / 通用入口：整层按 1:1 渲染后整体缩放到 <c>页面 × scale</c>。
        ///
        /// 这样字形**密度**与「全分辨率输出再缩放到同一尺寸」完全一致（预览即所见）。
        /// 若改为按缩放字号直接光栅化块，短边小 / 缩放比极端时字形密度会偏移。
        /// </summary>
        public static RgbaImage RenderOverlay(double pageW, double pageH, WatermarkSpec spec, double scale,
            CancellationToken ct = default)
        {
            var s = Math.Max(1e-3, scale);
            var layerW = Math.Max(1, (int)Math.Round(pageW * s));
            var layerH = Math.Max(1, (int)Math.Round(pageH * s));
            if (pageW <= 0 || pageH <= 0 || double.IsNaN(pageW) || double.IsNaN(pageH))
                return RgbaImage.Transparent(layerW, layerH);

            var nativeScale = Math.Min(1.0, PreviewLayerScale(pageW, pageH));
            var native = RenderLayer(pageW, pageH, spec, nativeScale, ct);
            if (native.Width == layerW && native.Height == layerH) return native;
            return native.Resize(layerW, layerH);
        }

        /// <summary>预览用的水印层光栅倍率：把整层像素压进 <see cref="PreviewSsMaxPixels"/>。</summary>
        public static double PreviewLayerScale(double pageW, double pageH)
        {
            var area = pageW * pageH;
            if (double.IsNaN(area) || double.IsInfinity(area) || area <= 0) return 1.0;
            if (area <= PreviewSsMaxPixels) return 1.0;
            return Math.Max(1e-3, Math.Sqrt(PreviewSsMaxPixels / area));
        }

        /// <summary>
        /// 给图片加水印并返回新图。光栅倍率按源图像素数自适应：
        /// 小图 2× 超采样保边缘精度，大图 1× 换性能与内存。
        /// </summary>
        public static RgbaImage RenderImage(RgbaImage source, WatermarkSpec spec, double scale = 1.0,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var work = source.Clone();
            var sc = Math.Max(1e-3, scale);
            if (Math.Abs(sc - 1.0) > 1e-9)
                work = work.Resize(Math.Max(1, (int)Math.Round(source.Width * sc)),
                    Math.Max(1, (int)Math.Round(source.Height * sc)));

            var pixels = (long)source.Width * source.Height;
            var factor = pixels <= ImageSsMaxPixels ? ImageRenderScale : 1.0;
            if (factor > 1.0)
            {
                var layer = RenderLayer(source.Width, source.Height, spec, factor * sc, ct);
                if (layer.Width != work.Width || layer.Height != work.Height)
                    layer = layer.Resize(work.Width, work.Height);
                work.Blit(layer, 0, 0);
                return work;
            }

            // 大图：直接按块贴到基底上，省掉一整个全页图层（与「整层 alpha_composite」逐像素等价）。
            var prepared = Prepare(source.Width, source.Height, spec, sc, ct);
            if (prepared == null) return work;
            var index = 0;
            foreach (var placement in prepared.Placements)
            {
                if ((index++ & 63) == 0) ct.ThrowIfCancellationRequested();
                var x = (int)Math.Round((placement.X + prepared.InkX) * sc);
                var y = (int)Math.Round((placement.Y + prepared.InkY) * sc);
                work.Blit(prepared.InkBlock, x, y);
            }
            return work;
        }

        /// <summary>按页面尺寸把 PDF 光栅倍率压到像素预算内（版式不变，只降光栅密度）。</summary>
        public static double PdfEffectiveScale(double pageW, double pageH, double scale = PdfRenderScale)
        {
            var baseScale = Math.Max(PdfMinRenderScale, scale);
            var area = pageW * pageH;
            if (double.IsNaN(area) || double.IsInfinity(area) || area <= 0) return baseScale;
            var affordable = Math.Sqrt(PdfSsMaxPixels / area);
            if (affordable >= baseScale) return baseScale;
            var steps = Math.Floor(affordable / PdfScaleQuantum);
            return Math.Max(PdfMinRenderScale, steps * PdfScaleQuantum);
        }
    }
}
