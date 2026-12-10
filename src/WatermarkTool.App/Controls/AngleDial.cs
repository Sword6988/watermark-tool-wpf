using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.App.Controls
{
    /// <summary>
    /// 「旋转角度」专用圆盘：圆环轨道 + 贯穿圆心的方向线 + 手柄 + 箭头。
    /// 对应原版 <c>wm/ui/theme.py::_AngleDial</c>，尺寸常量照抄。
    ///
    /// 为什么角度不用线性滑块：角度是**循环量**，没有端点。线性轨道上 0° 与 360°
    /// 分居两端、视觉上离得最远，实际却是同一个方向；圆盘天然首尾相接，形状本身
    /// 就在表达「这是循环量」。
    ///
    /// 方向线不是装饰：它贯穿圆心、两端各探出圈外一小段，方向就是水印文字的**真实
    /// 走向**（0° 水平向右，顺时针为正）。箭头画在手柄**外侧**，用来打破直径对称的
    /// 歧义 —— θ 与 θ+180° 画出来是同一条线，靠箭头区分。
    ///
    /// 交互：拖动手柄转角度。圆盘**自身不吸附**，只把原始值交给 <see cref="Quantize"/>；
    /// 靠近圆心（<see cref="DeadRatio"/>）按下与拖动**全程**都不取值，那里方向对位移
    /// 的敏感度趋于无穷（0.2 半径处 1px ≈ 7.2°），强行取值就是数字疯跳。
    /// </summary>
    public sealed class AngleDial : FrameworkElement
    {
        private const double Diameter = 64.0;
        private const double KnobRadius = 8.0;
        private const double ArrowLength = 8.0;
        private const double ArrowHalf = 3.5;
        private const double ArrowGap = 2.0;
        private const double LineOver = 6.0;
        private const double RingWidth = 3.0;
        private const double DeadRatio = 0.45;

        /// <summary>圈外余量：必须容得下「手柄半径 + 间隙 + 箭头长」，否则箭头会被手柄盖住。</summary>
        private const double Room = KnobRadius + ArrowGap + ArrowLength + 2.0;

        public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
            nameof(Minimum), typeof(double), typeof(AngleDial),
            new FrameworkPropertyMetadata(-180.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
            nameof(Maximum), typeof(double), typeof(AngleDial),
            new FrameworkPropertyMetadata(180.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(double), typeof(AngleDial),
            new FrameworkPropertyMetadata(0.0,
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        private bool _dragging;

        public AngleDial()
        {
            var side = Diameter + Room * 2.0;
            Width = side;
            Height = side;
            Focusable = false;
            Cursor = Cursors.Hand;
            HorizontalAlignment = HorizontalAlignment.Center;
        }

        /// <summary>量化器（由 SliderField 注入：按步长取整 + 循环归一）。为 null 则用原始值。</summary>
        public Func<double, double> Quantize { get; set; }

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

        private static double Side => Diameter + Room * 2.0;

        private static double Center => Side / 2.0;

        private static double Radius => Math.Max(6.0, Center - Room);

        /// <summary>
        /// 当前角度对应的单位方向向量。屏幕 y 轴向下，<c>dy</c> 取**正** —— 于是角度
        /// 增大表现为**顺时针**（3 点钟 0° → 6 点钟 90°），符合读时钟的直觉。
        ///
        /// ⚠️ 这与 <c>PIL.Image.rotate</c> 的正方向（逆时针）**相反**，所以渲染侧
        /// <c>TextBlockRenderer</c> 必须取负补偿；否则盘上的方向线会与文字走向镜像。
        /// </summary>
        private (double X, double Y) Unit()
        {
            var rad = Value * Math.PI / 180.0;
            return (Math.Cos(rad), Math.Sin(rad));
        }

        private static double Distance(Point p) => Math.Sqrt(
            (p.X - Center) * (p.X - Center) + (p.Y - Center) * (p.Y - Center));

        private bool InDeadZone(Point p) => Distance(p) < Radius * DeadRatio;

        /// <summary>
        /// 屏幕点 → 角度值。**不能**把屏幕角线性映射到 [lo, hi]（那只在 lo == 0 时成立）：
        /// 圆盘的语义是「值 v 显示在角度 v 的位置上」，值域为 -180..180 时线性映射会把
        /// 0° 画到 9 点方向去。正确做法是以 lo 为原点取模，把屏幕角搬进值域，再夹到上界。
        /// </summary>
        private double ValueOf(Point p)
        {
            var ang = Math.Atan2(p.Y - Center, p.X - Center) * 180.0 / Math.PI;
            ang = (ang % 360.0 + 360.0) % 360.0;
            var lo = Minimum;
            var hi = Maximum;
            var value = lo + ((ang - lo) % 360.0 + 360.0) % 360.0;
            // ±180 是同一条直径：统一取 +180（与 SpecMath.WrapDeg 的半开半闭约定一致）
            if (Math.Abs(value - lo) < 1e-9 && lo < 0.0) value = hi;
            return Math.Min(Math.Max(value, lo), hi);
        }

        // -- 交互 -------------------------------------------------------------

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (!IsEnabled) return;
            var p = e.GetPosition(this);
            if (InDeadZone(p)) return;    // 圆心附近不起拖，取值不稳定
            _dragging = true;
            CaptureMouse();
            Apply(p);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging) return;
            Apply(e.GetPosition(this));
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

        private void Apply(Point p)
        {
            // 死区对**拖动**同样生效：只挡「按下」的话，起拖后滑过圆心值就会疯跳
            if (InDeadZone(p)) return;
            var value = ValueOf(p);
            if (Quantize != null) value = Quantize(value);
            value = Math.Min(Math.Max(value, Minimum), Maximum);
            Value = value;
        }

        // -- 绘制 -------------------------------------------------------------

        protected override void OnRender(DrawingContext dc)
        {
            var side = Math.Min(ActualWidth, ActualHeight);   // 取短边：被横向拉伸也保持正圆
            if (side <= 0) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));

            var c = side / 2.0;
            var r = Math.Max(6.0, c - Room);
            var (ux, uy) = Unit();

            Brush ringBrush, lineBrush, arrowBrush, knobEdge, knobFill, shadowBrush;
            if (!IsEnabled)
            {
                ringBrush = Resource("DialRingOffBrush", "#c9ccd4");
                lineBrush = Resource("DialLineOffBrush", "#b8bcc6");
                arrowBrush = Resource("DialArrowOffBrush", "#c2c5cf");
                knobEdge = Resource("DialKnobEdgeOffBrush", "#c2c5cf");
                knobFill = shadowBrush = Resource("KnobOffBrush", "#c6c6cf");
            }
            else
            {
                ringBrush = Resource("DialRingBrush", "#0f6cbd");
                lineBrush = Resource("DialLineBrush", "#545663");
                arrowBrush = Resource("DialArrowBrush", "#0f6cbd");
                knobEdge = Resource("DialKnobEdgeBrush", "#0f6cbd");
                knobFill = Resource("KnobFillBrush", "#ffffff");
                shadowBrush = Resource("KnobShadowBrush", "#c8ccd6");
            }

            var baseLen = r + KnobRadius + ArrowGap;
            var tip = baseLen + ArrowLength;
            var kr = KnobRadius;
            var kx = c + ux * r;
            var ky = c + uy * r;
            var glow = IsEnabled && (IsMouseOver || _dragging);

            // 轨道圆环（循环量：一整圈，无端点）
            dc.DrawEllipse(null, new Pen(ringBrush, RingWidth), new Point(c, c), r, r);

            // 方向线：贯穿圆心。正方向画到**箭头尖端**（中间被手柄盖住），负方向只探出
            // 圈外一小段 —— 线「穿过」手柄，端头才是箭头。
            var p1 = new Point(c - ux * (r + LineOver), c - uy * (r + LineOver));
            var p2 = new Point(c + ux * tip, c + uy * tip);
            dc.DrawLine(new Pen(lineBrush, 2.0), p1, p2);

            // 箭头：整个落在手柄**外侧**
            var bx = c + ux * baseLen;
            var by = c + uy * baseLen;
            var nx = -uy;
            var ny = ux;
            var arrow = new StreamGeometry();
            using (var g = arrow.Open())
            {
                g.BeginFigure(new Point(c + ux * tip, c + uy * tip), true, true);
                g.LineTo(new Point(bx + nx * ArrowHalf, by + ny * ArrowHalf), true, false);
                g.LineTo(new Point(bx - nx * ArrowHalf, by - ny * ArrowHalf), true, false);
            }
            arrow.Freeze();
            dc.DrawGeometry(arrowBrush, null, arrow);

            // 手柄：白底 + 彩描边，压在圆环与方向线的交点上
            if (glow)
            {
                dc.DrawEllipse(null, new Pen(Resource("AccentDimBrush", "#cfe4f7"), 2.0),
                    new Point(kx, ky), kr + 3.0, kr + 3.0);
            }
            dc.DrawEllipse(shadowBrush, null, new Point(kx, ky + 1.0), kr, kr);
            dc.DrawEllipse(knobFill, new Pen(knobEdge, 2.0), new Point(kx, ky), kr, kr);
        }

        private Brush Resource(string key, string fallback)
        {
            if (TryFindResource(key) is Brush brush) return brush;
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback));
        }
    }
}
