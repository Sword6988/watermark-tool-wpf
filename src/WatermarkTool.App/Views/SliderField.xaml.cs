using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WatermarkTool.App.Controls;

namespace WatermarkTool.App.Views
{
    /// <summary>
    /// 「标签 + 数字框 + 滑块（+ 提示）」的组合字段，对应原版
    /// <c>wm/ui/theme.py::SliderField</c>。
    ///
    /// 三条容易踩坑的语义，这里全部照搬：
    ///  1. **循环量**（角度）合法化是取模而不是钳制 —— 否则步进器走到上界会被卡死
    ///     （0° 永远回不到 −1°），手输 350° 还会被夹成 180°，方向直接变了；
    ///  2. **圆盘只用于循环量**，<see cref="IsDial"/> 隐含 cyclic；圆盘不做吸附，
    ///     量化统一在这里做，否则「数字框显示取整、圆盘留着小数」会不一致；
    ///  3. **非法输入**红框 + 红字 1200ms 自动复原，越界输入则静默钳到最近边界。
    /// </summary>
    public partial class SliderField : UserControl
    {
        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
            nameof(Label), typeof(string), typeof(SliderField),
            new FrameworkPropertyMetadata(string.Empty, OnShapeChanged));

        public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
            nameof(Unit), typeof(string), typeof(SliderField),
            new FrameworkPropertyMetadata(string.Empty, OnShapeChanged));

        public static readonly DependencyProperty HintTextProperty = DependencyProperty.Register(
            nameof(HintText), typeof(string), typeof(SliderField),
            new FrameworkPropertyMetadata(string.Empty, OnShapeChanged));

        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(double), typeof(SliderField),
            new FrameworkPropertyMetadata(0.0,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnValueChanged, CoerceValue));

        public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
            nameof(Minimum), typeof(double), typeof(SliderField),
            new FrameworkPropertyMetadata(0.0, OnShapeChanged));

        public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
            nameof(Maximum), typeof(double), typeof(SliderField),
            new FrameworkPropertyMetadata(100.0, OnShapeChanged));

        public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
            nameof(Step), typeof(double), typeof(SliderField),
            new FrameworkPropertyMetadata(1.0));

        public static readonly DependencyProperty DecimalsProperty = DependencyProperty.Register(
            nameof(Decimals), typeof(int), typeof(SliderField),
            new FrameworkPropertyMetadata(0, OnShapeChanged));

        public static readonly DependencyProperty IsDialProperty = DependencyProperty.Register(
            nameof(IsDial), typeof(bool), typeof(SliderField),
            new FrameworkPropertyMetadata(false, OnShapeChanged));

        public static readonly DependencyProperty IsCyclicProperty = DependencyProperty.Register(
            nameof(IsCyclic), typeof(bool), typeof(SliderField),
            new FrameworkPropertyMetadata(false));

        private readonly DispatcherTimer _invalidTimer;
        private bool _invalid;
        private bool _syncing;

        public SliderField()
        {
            InitializeComponent();

            _invalidTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            _invalidTimer.Tick += (_, __) => ClearInvalid();

            // 滑块 / 圆盘与自身 Value 双向绑定；量化由 CoerceValue 统一兜住
            Bind(Slider, FlatSlider.MinimumProperty, nameof(Minimum));
            Bind(Slider, FlatSlider.MaximumProperty, nameof(Maximum));
            BindTwoWay(Slider, FlatSlider.ValueProperty, nameof(Value));
            Bind(Dial, AngleDial.MinimumProperty, nameof(Minimum));
            Bind(Dial, AngleDial.MaximumProperty, nameof(Maximum));
            BindTwoWay(Dial, AngleDial.ValueProperty, nameof(Value));
            Dial.Quantize = Snap;

            Spin.Step += (_, dir) => Nudge(dir);
            Entry.KeyDown += OnEntryKeyDown;
            Entry.LostFocus += (_, __) => CommitEntry();
            Entry.PreviewMouseWheel += OnEntryWheel;
            Entry.GotKeyboardFocus += (_, __) => SyncBorder();
            Entry.LostKeyboardFocus += (_, __) => SyncBorder();

            IsEnabledChanged += (_, __) => SyncEnabled();
            // 构造时尚未挂进可视树，TryFindResource 可能拿不到 App 级令牌；Loaded 后重刷一次
            Loaded += (_, __) => { SyncEnabled(); SyncShape(); SyncBorder(); };
            SyncEnabled();
            SyncShape();
            SyncValue();
            SyncBorder();
        }

        public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
        public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
        public string HintText { get => (string)GetValue(HintTextProperty); set => SetValue(HintTextProperty, value); }
        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
        public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
        public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }
        public int Decimals { get => (int)GetValue(DecimalsProperty); set => SetValue(DecimalsProperty, value); }
        public bool IsDial { get => (bool)GetValue(IsDialProperty); set => SetValue(IsDialProperty, value); }
        public bool IsCyclic { get => (bool)GetValue(IsCyclicProperty); set => SetValue(IsCyclicProperty, value); }

        private bool Cyclic => IsCyclic || IsDial;

        private void Bind(FrameworkElement target, DependencyProperty dp, string path)
        {
            target.SetBinding(dp, new Binding(path) { Source = this, Mode = BindingMode.OneWay });
        }

        private void BindTwoWay(FrameworkElement target, DependencyProperty dp, string path)
        {
            target.SetBinding(dp, new Binding(path) { Source = this, Mode = BindingMode.TwoWay });
        }

        // -- 外观同步 ---------------------------------------------------------

        private static void OnShapeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((SliderField)d).SyncShape();
        }

        private void SyncShape()
        {
            if (LabelText == null) return;
            LabelText.Text = string.IsNullOrEmpty(Unit) ? Label : Label + " (" + Unit + ")";
            Slider.Visibility = IsDial ? Visibility.Collapsed : Visibility.Visible;
            Dial.Visibility = IsDial ? Visibility.Visible : Visibility.Collapsed;
            SyncHint();
            SyncValue();
        }

        private void SyncEnabled()
        {
            if (Slider == null) return;
            Slider.IsEnabled = IsEnabled;
            Dial.IsEnabled = IsEnabled;
            Spin.IsEnabled = IsEnabled;
            Entry.IsEnabled = IsEnabled;
            LabelText.Foreground = (Brush)TryFindResource(IsEnabled ? "TextDimBrush" : "TextMuteBrush")
                                   ?? Brushes.Gray;
        }

        /// <summary>
        /// 数字框边框统一在这里给：非法输入 &gt; 键盘聚焦 &gt; 常态。
        /// 初版只在 <see cref="ClearInvalid"/> 里顺手设一次，正常聚焦时不会变，等于没有聚焦反馈。
        /// </summary>
        private void SyncBorder()
        {
            if (EntryBox == null) return;
            var key = _invalid ? "DangerBrush"
                : Entry.IsKeyboardFocused ? "AccentBrush" : "FieldLineBrush";
            EntryBox.BorderBrush = (Brush)TryFindResource(key) ?? Brushes.Gray;
        }

        private void SyncHint()
        {
            if (Hint == null) return;
            Hint.Visibility = _invalid || !string.IsNullOrEmpty(HintText)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        // -- 数值同步 ---------------------------------------------------------

        private static object CoerceValue(DependencyObject d, object baseValue)
        {
            var self = (SliderField)d;
            return self.Snap(System.Convert.ToDouble(baseValue));
        }

        private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((SliderField)d).SyncValue();
        }

        private void SyncValue()
        {
            if (Entry == null || _syncing) return;
            _syncing = true;
            try
            {
                Entry.Text = Format(Value);
                // 绑定的 Slider/Dial 会由绑定引擎取值；这里显式设一次，避免首帧未连上时空白
                Slider.Value = Value;
                Dial.Value = Value;
            }
            finally
            {
                _syncing = false;
            }
        }

        /// <summary>
        /// 按 decimals 格式化；decimals 为 0 而值非整数时自动多留 1 位 ——
        /// 字号下界 0.5、步长却是 1，硬按 0 位小数会显示成「0」，与真值不符。
        /// </summary>
        private string Format(double value)
        {
            if (Decimals <= 0 && Math.Abs(value - Math.Round(value)) > 1e-9)
                return value.ToString("F1", CultureInfo.InvariantCulture);
            return value.ToString("F" + Decimals, CultureInfo.InvariantCulture);
        }

        /// <summary>按步长取整；循环量走取模（半开半闭 (lo, hi]，与 WrapDeg 一致）。</summary>
        private double Snap(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return Minimum;
            var step = Step > 0 ? Step : 1.0;
            var v = Math.Round(value / step, MidpointRounding.AwayFromZero) * step;
            var lo = Minimum;
            var hi = Maximum;
            if (Cyclic)
            {
                var span = hi - lo;
                if (span > 0)
                {
                    v = lo + ((v - lo) % span + span) % span;
                    // 绕回下界时取上界：−180 与 180 是同一方向，统一显示 180
                    if (Math.Abs(v - lo) < 1e-9) v = hi;
                }
            }
            return Math.Min(Math.Max(v, lo), hi);
        }

        // -- 输入 -------------------------------------------------------------

        /// <summary>解析输入框当前文本为合法值；失败回退上次有效值并给校验提示。</summary>
        private double EntryValue()
        {
            if (double.TryParse(Entry.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed))
                return Snap(parsed);
            FlagInvalid();
            return Value;
        }

        private void CommitEntry()
        {
            var value = EntryValue();
            Value = value;
            Entry.Text = Format(value);
        }

        private void Nudge(int direction)
        {
            Value = Snap(EntryValue() + direction * Step);
        }

        private void OnEntryKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                CommitEntry();
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                Nudge(1);
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                Nudge(-1);
                e.Handled = true;
            }
        }

        private void OnEntryWheel(object sender, MouseWheelEventArgs e)
        {
            // 仅当输入框持有焦点时才接管滚轮；否则放行让外层滚动容器正常滚动
            if (!Entry.IsFocused) return;
            Value = Snap(Value + (e.Delta > 0 ? 1 : -1) * Step);
            e.Handled = true;
        }

        // -- 校验提示 ---------------------------------------------------------

        private void FlagInvalid()
        {
            _invalidTimer.Stop();
            _invalid = true;
            SyncBorder();
            Hint.Text = "请输入 " + Format(Minimum) + " – " + Format(Maximum) + " 之间的数值";
            Hint.Foreground = (Brush)TryFindResource("DangerBrush") ?? Brushes.Red;
            SyncHint();
            _invalidTimer.Start();
        }

        private void ClearInvalid()
        {
            _invalidTimer.Stop();
            _invalid = false;
            SyncBorder();
            Hint.Text = HintText;
            Hint.Foreground = (Brush)TryFindResource("TextMuteBrush") ?? Brushes.Gray;
            SyncHint();
        }
    }
}
