using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace WatermarkTool.App.Controls
{
    /// <summary>
    /// 自绘横向滑块：轨道分「已填充 / 未填充」两段 + 带描边与投影的圆形滑块。
    /// 对应原版 <c>wm/ui/theme.py::FlatScale</c>，尺寸常量逐项照抄。
    ///
    /// 为什么不用 <c>Slider</c>：默认样式的轨道是**单一元素**，没有「已填充段」这个
    /// 样式位；滑块的直径 / 描边 / 投影也改不动。自绘才能同时满足「对比更强」与
    /// 「已填充 / 未填充可辨」。
    ///
    /// 交互：轨道任意处点击即跳位，按住可拖动。这里**不做量化** —— 取整交给
    /// <see cref="Views.SliderField"/>，与 Python 侧分工一致。
    /// </summary>
    public sealed class FlatSlider : FrameworkElement
    {
        public const double ControlHeight = 20.0;
        private const double TrackThickness = 6.0;
        private const double KnobDiameter = 16.0;
        private const double RingWidth = 2.0;

        public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
            nameof(Minimum), typeof(double), typeof(FlatSlider),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
            nameof(Maximum), typeof(double), typeof(FlatSlider),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(double), typeof(FlatSlider),
            new FrameworkPropertyMetadata(0.0,
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        private bool _dragging;

        public FlatSlider()
        {
            Height = ControlHeight;
            Focusable = false;
            Cursor = Cursors.Hand;
            SnapsToDevicePixels = true;
        }

        public double Minimum
        {
            get => (double)GetValue(MinimumProperty);
            set => SetValue(MinimumProperty, value);
        }

        public double Maximum
        {
            get => (double)GetValue(MaximumProperty);
            set => SetValue(MaximumProperty, value);
        }

        public double Value
        {
            get => (double)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        // -- 几何 -------------------------------------------------------------

        /// <summary>两端留半个滑块的余量，保证滑块在最值处也完整可见。</summary>
        private static double Pad => KnobDiameter / 2.0;

        private double Span => Math.Max(1.0, ActualWidth - 2.0 * Pad);

        private double XOf(double value)
        {
            var lo = Minimum;
            var hi = Maximum;
            var ratio = hi <= lo ? 0.0 : (value - lo) / (hi - lo);
            ratio = Math.Min(1.0, Math.Max(0.0, ratio));
            return Pad + ratio * Span;
        }

        private double ValueOf(double x)
        {
            var ratio = Math.Min(1.0, Math.Max(0.0, (x - Pad) / Span));
            return Minimum + ratio * (Maximum - Minimum);
        }

        // -- 交互 -------------------------------------------------------------

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (!IsEnabled) return;
            _dragging = true;
            CaptureMouse();
            Value = ValueOf(e.GetPosition(this).X);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging) return;
            Value = ValueOf(e.GetPosition(this).X);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnIsMouseDirectlyOverChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnIsMouseDirectlyOverChanged(e);
            InvalidateVisual();
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            InvalidateVisual();
        }

        // -- 绘制 -------------------------------------------------------------

        protected override void OnRender(DrawingContext dc)
        {
            var w = ActualWidth;
            var h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            // 透明底：让整个矩形都可点（否则只有轨道那 6px 响应鼠标）
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

            var enabled = IsEnabled;
            var hover = IsMouseOver && enabled;
            var press = _dragging && enabled;

            Brush trackBrush, edgeBrush, fillBrush, knobFill, knobEdge, shadowBrush;
            if (!enabled)
            {
                trackBrush = Resource("SliderTrackOffBrush", "#e8eaef");
                edgeBrush = trackBrush;
                fillBrush = Resource("SliderFillOffBrush", "#c9ccd4");
                knobFill = shadowBrush = Resource("KnobOffBrush", "#c6c6cf");
                knobEdge = knobFill;
            }
            else
            {
                trackBrush = Resource("SliderTrackBrush", "#dcdfe6");
                edgeBrush = Resource("SliderTrackEdgeBrush", "#c2c6d0");
                fillBrush = Resource("SliderFillBrush", "#0f6cbd");
                knobFill = press ? Resource("AccentSoftBrush", "#e7f1fb") : Resource("KnobFillBrush", "#ffffff");
                knobEdge = press
                    ? Resource("AccentDownBrush", "#0b5394")
                    : hover
                        ? Resource("AccentHoverBrush", "#1a7fd4")
                        : Resource("AccentBrush", "#0f6cbd");
                shadowBrush = Resource("KnobShadowBrush", "#c8ccd6");
            }

            var cy = h / 2.0;
            var pad = Pad;
            var right = Math.Max(pad, w - pad);
            var kx = XOf(Value);
            var r = KnobDiameter / 2.0;
            var th = TrackThickness;

            // 未填充轨道（整条，带描边以便在白底上可辨）
            dc.DrawRoundedRectangle(trackBrush, new Pen(edgeBrush, 1.0),
                new Rect(pad, cy - th / 2.0, Math.Max(1.0, right - pad), th), th / 2.0, th / 2.0);

            // 已填充轨道：从起点到滑块中心，与未填充段形成明确区分
            if (kx > pad + 0.5)
            {
                var segW = kx - pad;
                var radius = Math.Min(th / 2.0, segW / 2.0);
                dc.DrawRoundedRectangle(fillBrush, null,
                    new Rect(pad, cy - th / 2.0, segW, th), radius, radius);
            }

            // 悬停 / 按下时加一圈柔光，强化「可拖动」的供给感
            if (hover || press)
            {
                dc.DrawEllipse(null, new Pen(Resource("AccentDimBrush", "#cfe4f7"), 2.0),
                    new Point(kx, cy), r + 3.0, r + 3.0);
            }

            // 投影：先画下移 1px 的暗色圆，本体覆盖后底部留一道月牙 —— 浮起感
            dc.DrawEllipse(shadowBrush, null, new Point(kx, cy + 1.0), r, r);
            dc.DrawEllipse(knobFill, new Pen(knobEdge, RingWidth), new Point(kx, cy), r, r);
        }

        private Brush Resource(string key, string fallback)
        {
            if (TryFindResource(key) is Brush brush) return brush;
            var color = (Color)ColorConverter.ConvertFromString(fallback);
            return new SolidColorBrush(color);
        }
    }
}
