using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using WatermarkTool.Core.Caching;
using WatermarkTool.Core.Fonts;
using WatermarkTool.Core.Imaging;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.Core.Layout
{
    /// <summary>块几何：块位图尺寸 + 墨迹包围盒（图片与 PDF 两条渲染路径共用）。</summary>
    public readonly struct BlockGeometry
    {
        public BlockGeometry(int blockWidth, int blockHeight, Rectangle ink)
        {
            BlockWidth = blockWidth;
            BlockHeight = blockHeight;
            Ink = ink;
        }

        public int BlockWidth { get; }
        public int BlockHeight { get; }
        /// <summary>墨迹（可见像素）在块内的包围盒。</summary>
        public Rectangle Ink { get; }
    }

    /// <summary>
    /// 版式权威：块几何 + 平铺起止序列。
    ///
    /// **水印恒为平铺铺满整页**：本类没有「单块定位」分支，也不消费任何位置偏移参数 ——
    /// 排布完全由页面尺寸 + 字号 + 边距 + 旋转角决定，用户不可调节。
    ///
    /// 图片路径与 PDF 路径必须消费**同一份**布局结果，任一边单独重算都会产生像素偏差。
    ///
    /// 坐标系：本类所有量都在「页面坐标系」下（图片 = 像素，PDF = 点）。
    /// 字号由 <c>FontPct / 100 * min(页面宽, 页面高)</c> 换算得到；因为所有尺度参数都是
    /// 短边百分比，预览把页面等比缩小后参数自动等比，不需要任何额外的预览补偿。
    /// </summary>
    public static class LayoutEngine
    {
        /// <summary>平铺块数硬上限，防极端参数下块数爆炸卡死。</summary>
        public const int MaxTiles = 4000;

        private const long RenderCacheBytes = 256L * 1024 * 1024;
        private const int BlockCacheCap = 512;

        private static readonly SizedLru<string, RgbaImage> RenderCache =
            new SizedLru<string, RgbaImage>(img => (long)img.Width * img.Height * 4,
                () => RenderCacheBytes, 0);

        private static readonly SizedLru<string, BlockGeometry> BlockCache =
            new SizedLru<string, BlockGeometry>(_ => 1L, () => BlockCacheCap, 0);

        /// <summary>参考尺度：页面短边。所有百分比参数都以它为基准。</summary>
        public static double RefSize(double pageW, double pageH)
        {
            return Math.Max(1.0, Math.Min(pageW, pageH));
        }

        /// <summary>字号 → 页面单位。</summary>
        public static double FontPx(WatermarkSpec spec, double pageW, double pageH)
        {
            return Math.Max(1.0, spec.FontPct / 100.0 * RefSize(pageW, pageH));
        }

        /// <summary>四周边距 → 页面单位。</summary>
        public static double MarginPx(WatermarkSpec spec, double pageW, double pageH)
        {
            return Math.Max(0.0, spec.MarginPct / 100.0 * RefSize(pageW, pageH));
        }

        /// <summary>
        /// 取得指定字号下的旋转后透明水印块（带字节预算缓存）。
        /// <paramref name="useCache"/>=false 用于「探针渲染」（测墨迹 bbox 时用不透明度 1.0 的副本）。
        /// </summary>
        public static RgbaImage RenderBlock(WatermarkSpec spec, double sizePx, bool useCache = true)
        {
            var fs = Math.Max(1.0, sizePx);
            var key = spec.BlockKey() + "\u0003" + Math.Round(fs, 3).ToString("F3", CultureInfo.InvariantCulture);
            if (useCache && RenderCache.TryGet(key, out var cached)) return cached;

            var resolvedFamily = FontCatalog.Resolve(spec.FontFamily);
            var color = SpecMath.ToDrawingColor(spec.Color);
            var bitmap = TextBlockRenderer.Render(spec.Lines(), resolvedFamily, fs, spec.Angle, color, spec.Opacity);

            if (useCache) RenderCache.Set(key, bitmap);
            return bitmap;
        }

        /// <summary>
        /// 返回块尺寸与墨迹包围盒。
        ///
        /// 测墨迹 bbox 必须用 <c>opacity = 1.0</c> 的**探针**：低不透明度会抹掉边缘抗锯齿像素，
        /// 测出的墨迹比实际小，进而让间距偏大。
        /// </summary>
        public static BlockGeometry Geometry(WatermarkSpec spec, double sizePx)
        {
            var fs = Math.Max(1.0, sizePx);
            var probe = spec.Clone();
            probe.Opacity = 1.0;
            var key = "geom\u0003" + probe.BlockKey() + "\u0003" +
                      Math.Round(fs, 3).ToString("F3", CultureInfo.InvariantCulture);
            if (BlockCache.TryGet(key, out var cached)) return cached;

            var bitmap = RenderBlock(probe, fs, false);
            var bounds = bitmap.InkBounds();
            if (bounds.IsEmpty) bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var geometry = new BlockGeometry(bitmap.Width, bitmap.Height, bounds);
            BlockCache.Set(key, geometry);
            return geometry;
        }

        /// <summary>
        /// 某一轴上各块「墨迹起点」的坐标：**首尾贴齐边距线 + 整轴均分**。
        ///
        /// 设计：
        ///   * 首块墨迹起点 = margin、末块墨迹终点 = page - margin（两端贴齐）；
        ///   * 相邻间距 g = span / k，其中 span = page - 2*margin - ink、
        ///     k = floor(span / step) —— 取「满足最小间距前提下的最大块数」，
        ///     于是 g ≥ step = ink + 2*margin，可见空隙 g - ink ≥ 2*margin，
        ///     既不粘连更不重叠，且整轴完全等距；
        ///   * 放不下两块（k == 0）或步长退化 → 只放一块并居中，不抛异常。
        ///
        /// 为什么不用「等距排满 + 末列补齐」：那条路 floor 后的余量恒小于 step，补出来的
        /// 末块起点差必然小于 step，末行可见空隙会小于设定值、极端参数下甚至为负数（墨迹重叠）。
        /// 均分法把余量摊到每一段，代价是实际间距略大于设定值（最多 (k+1)/k 倍），
        /// 换取零重叠 + 零裁切 + 间距完全均匀。
        /// </summary>
        public static List<double> AxisStarts(double page, double ink, double margin, double extraGap = 0.0)
        {
            var result = new List<double>();
            var step = ink + 2.0 * margin + extraGap;
            var span = page - 2.0 * margin - ink;
            if (span <= 0 || step <= 1.0)
            {
                result.Add((page - ink) / 2.0);
                return result;
            }

            var count = (int)Math.Floor(span / step);
            if (count < 1)
            {
                result.Add((page - ink) / 2.0);
                return result;
            }

            var gap = span / count;
            for (var i = 0; i <= count; i++) result.Add(margin + i * gap);
            return result;
        }

        /// <summary>
        /// 返回所有块左上角坐标（页面坐标系）。
        /// 恒为平铺：两轴各自走 <see cref="AxisStarts"/>（首尾贴齐 + 均分），再做笛卡尔积。
        /// </summary>
        public static List<PointF> ComputePlacements(double pageW, double pageH, int blockW, int blockH,
            WatermarkSpec spec, Rectangle ink)
        {
            var placements = new List<PointF>();
            if (pageW <= 0 || pageH <= 0)
            {
                placements.Add(new PointF(0f, 0f));
                return placements;
            }

            var ix0 = (double)ink.X;
            var iy0 = (double)ink.Y;
            var iw = Math.Max(1.0, ink.Width);
            var ih = Math.Max(1.0, ink.Height);

            var margin = MarginPx(spec, pageW, pageH);
            var extra = 0.0;
            var xs = new List<double> { 0.0 };
            var ys = new List<double> { 0.0 };
            for (var guard = 0; guard < 16; guard++)
            {
                xs = AxisStarts(pageW, iw, margin, extra);
                ys = AxisStarts(pageH, ih, margin, extra);
                if ((long)xs.Count * ys.Count <= MaxTiles) break;
                extra = (extra > 0 ? extra : iw + 2.0 * margin) * 1.35;
            }

            xs = Decimate(xs, ys.Count, MaxTiles);
            ys = Decimate(ys, xs.Count, MaxTiles);

            foreach (var y in ys)
            {
                foreach (var x in xs)
                    placements.Add(new PointF((float)(x - ix0), (float)(y - iy0)));
            }
            return placements;
        }

        /// <summary>均匀抽稀，使 len * otherCount ≤ limit（仍是等距网格，只是更稀）。</summary>
        private static List<double> Decimate(List<double> values, int otherCount, int limit)
        {
            if (otherCount <= 0 || limit <= 0) return values;
            var allowed = Math.Max(1, limit / otherCount);
            if (values.Count <= allowed) return values;
            var step = values.Count / (double)allowed;
            var result = new List<double>(allowed);
            for (var i = 0; i < allowed; i++) result.Add(values[(int)(i * step)]);
            return result;
        }

        public static void ClearCaches()
        {
            RenderCache.Clear();
            BlockCache.Clear();
        }
    }
}
