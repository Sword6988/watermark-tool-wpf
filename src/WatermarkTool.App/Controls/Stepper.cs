using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace WatermarkTool.App.Controls
{
    /// <summary>
    /// 数字框右缘的步进三角（上下两个），**常驻显示**。
    /// 对应原版 <c>wm/ui/theme.py::_Stepper</c>。
    ///
    /// 为什么不是「悬停才显示」：那样不悬停时数字框右缘会显得空落落，用户也看不出
    /// 这个数字可以点着改。改成常驻后用**三级状态**代替显隐开关 —— 一直在，但不抢戏：
    /// 常态中灰 / 悬停加深 / 命中上或下半区转主题色 + 浅底。
    ///
    /// 版式：左侧一条竖分隔线把数值区与步进区切开；上下两个三角**紧凑居中**堆叠
    /// （间隙 3px），而不是像初版那样一个贴顶、一个贴底、中间空 20 多像素。
    ///
    /// 命中区比图形略大，便于点中；<see cref="FrameworkElement.Focusable"/> 为 false，
    /// 点击不夺走输入框焦点，用户可继续手动输入。
    /// </summary>
    public sealed class Stepper : FrameworkElement
    {
        public const double ControlWidth = 22.0;
        private const double ArrowHalfWidth = 4.0;
        private const double ArrowHeight = 4.6;
        private const double ArrowGap = 3.0;

        /// <summary>+1 = 上三角，-1 = 下三角。</summary>
        public event EventHandler<int> Step;

        private int _hot;          // 0 无、1 上半、-1 下半
        private bool _hover;

        public Stepper()
        {
            Width = ControlWidth;
            Focusable = false;
            Cursor = Cursors.Hand;
            SnapsToDevicePixels = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var hot = e.GetPosition(this).Y < ActualHeight / 2.0 ? 1 : -1;
            if (hot != _hot)
            {
                _hot = hot;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hot != 0)
            {
                _hot = 0;
                InvalidateVisual();
            }
        }

        protected override void OnIsMouseDirectlyOverChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnIsMouseDirectlyOverChanged(e);
            var hover = IsMouseOver;
            if (hover == _hover) return;
            _hover = hover;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (!IsEnabled) return;
            var up = e.GetPosition(this).Y < ActualHeight / 2.0;
            Step?.Invoke(this, up ? 1 : -1);
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var w = ActualWidth;
            var h = ActualHeight;
            if (w <= 2 || h <= 4) return;

            // 透明命中底：整块区域都能收到鼠标事件
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

            var idle = Resource("StepIdleBrush", "#6f7482");
            var hoverBrush = Resource("StepHoverBrush", "#545663");
            var active = Resource("StepActiveBrush", "#0f6cbd");
            var off = Resource("StepOffBrush", "#c2c5cf");
            var separator = Resource("BorderHairBrush", "#eceef3");
            var soft = Resource("AccentSoftBrush", "#e9f3fc");

            var enabled = IsEnabled;
            var baseBrush = !enabled ? off : _hover ? hoverBrush : idle;
            var cx = w / 2.0 + 0.5;
            var cy = h / 2.0;

            // 左分隔线：数值区 | 步进区，箭头不再像浮在输入框上的散点
            dc.DrawLine(new Pen(separator, 1.0), new Point(0.5, 4), new Point(0.5, h - 4));

            // 命中半区浅底：点哪儿亮哪儿
            if (enabled && _hot != 0)
            {
                var rect = _hot == 1
                    ? new Rect(3, 4, w - 5, cy - 5)
                    : new Rect(3, cy + 1, w - 5, h - cy - 5);
                dc.DrawRoundedRectangle(soft, null, rect, 3, 3);
            }

            var half = (h - 8) / 2.0;
            var ah = Math.Min(ArrowHeight, Math.Max(3.0, half - ArrowGap - 2.0));

            // 两个三角紧凑居中堆叠，间隙固定 ArrowGap
            DrawTriangle(dc, cx, cy - ArrowGap / 2.0,
                Pick(baseBrush, active, off, _hot == 1, enabled), true, ah);
            DrawTriangle(dc, cx, cy + ArrowGap / 2.0,
                Pick(baseBrush, active, off, _hot == -1, enabled), false, ah);
        }

        private static Brush Pick(Brush normal, Brush hot, Brush off, bool isHot, bool enabled) =>
            !enabled ? off : isHot ? hot : normal;

        private static void DrawTriangle(DrawingContext ctx, double x, double baseY,
                                         Brush brush, bool pointingUp, double ah)
        {
            var dir = pointingUp ? -1 : 1;
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                // baseY 是三角底边；尖朝上 / 朝下由 dir 决定
                g.BeginFigure(new Point(x - ArrowHalfWidth, baseY), true, true);
                g.LineTo(new Point(x + ArrowHalfWidth, baseY), true, false);
                g.LineTo(new Point(x, baseY + dir * ah), true, false);
            }
            geo.Freeze();
            ctx.DrawGeometry(brush, null, geo);
        }

        private Brush Resource(string key, string fallback)
        {
            if (TryFindResource(key) is Brush brush) return brush;
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback));
        }
    }
}
