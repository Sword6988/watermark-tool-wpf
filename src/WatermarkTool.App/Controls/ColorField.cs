using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.App.Controls
{
    /// <summary>
    /// 预设色快捷键：颜色只能从预设里选（原版就没有自定义取色）。
    /// 对应原版 <c>wm/ui/theme.py::ColorField</c>。
    ///
    /// 预设色块自身即「当前色」反馈：选中的那一块描一圈 accent 边，未选中只有浅边 ——
    /// 不再额外显示单独的当前色块与十六进制值。
    /// </summary>
    public sealed class ColorField : FrameworkElement
    {
        private const double Chip = 22.0;
        private const double Gap = 4.0;
        private const double RingPad = 3.0;

        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(string), typeof(ColorField),
            new FrameworkPropertyMetadata(SpecDefaults.Color,
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnValueChanged));

        public static readonly DependencyProperty PresetsProperty = DependencyProperty.Register(
            nameof(Presets), typeof(IReadOnlyList<ColorPreset>), typeof(ColorField),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        private int _hoverIndex = -1;

        public ColorField()
        {
            Height = Chip + RingPad * 2.0;
            Focusable = false;
            Cursor = Cursors.Hand;
            if (Presets == null) Presets = BuiltInPresets;
        }

        public string Value
        {
            get => (string)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public IReadOnlyList<ColorPreset> Presets
        {
            get => (IReadOnlyList<ColorPreset>)GetValue(PresetsProperty);
            set => SetValue(PresetsProperty, value);
        }

        /// <summary>默认 6 个预设色，直接取自 <see cref="SpecDefaults.ColorPresets"/>（唯一真源）。</summary>
        public static IReadOnlyList<ColorPreset> BuiltInPresets { get; } = BuildPresets();

        private static IReadOnlyList<ColorPreset> BuildPresets()
        {
            var list = new List<ColorPreset>();
            foreach (var (name, hex) in SpecDefaults.ColorPresets)
                list.Add(new ColorPreset(name, SpecMath.NormalizeColor(hex)));
            return list;
        }

        private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((ColorField)d).InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var n = Presets?.Count ?? 0;
            var width = n * Chip + Math.Max(0, n - 1) * Gap + RingPad * 2.0;
            return new Size(width, Chip + RingPad * 2.0);
        }

        private Rect ChipRect(int index)
        {
            var x = RingPad + index * (Chip + Gap);
            return new Rect(x, RingPad, Chip, Chip);
        }

        private int HitIndex(Point p)
        {
            var presets = Presets;
            if (presets == null) return -1;
            for (var i = 0; i < presets.Count; i++)
            {
                var r = ChipRect(i);
                if (p.X >= r.X - Gap / 2 && p.X <= r.Right + Gap / 2 &&
                    p.Y >= 0 && p.Y <= ActualHeight) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var index = HitIndex(e.GetPosition(this));
            if (index == _hoverIndex) return;
            _hoverIndex = index;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex < 0) return;
            _hoverIndex = -1;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (!IsEnabled) return;
            var index = HitIndex(e.GetPosition(this));
            var presets = Presets;
            if (index < 0 || presets == null || index >= presets.Count) return;
            Value = presets[index].Hex;
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var presets = Presets;
            if (presets == null || presets.Count == 0) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));

            var selected = SpecMath.NormalizeColor(Value);
            var hairBrush = Resource("FieldLineBrush", "#d9d9de");
            var accentBrush = Resource("AccentBrush", "#0f6cbd");
            var panelBrush = Resource("PanelBrush", "#ffffff");

            for (var i = 0; i < presets.Count; i++)
            {
                var rect = ChipRect(i);
                System.Windows.Media.Color fill;
                try
                {
                    fill = (System.Windows.Media.Color)ColorConverter.ConvertFromString(presets[i].Hex);
                }
                catch
                {
                    fill = Colors.Gray;
                }

                var isSelected = string.Equals(selected, presets[i].Hex, StringComparison.OrdinalIgnoreCase);
                var brush = new SolidColorBrush(fill);
                if (!IsEnabled) brush.Opacity = 0.35;
                brush.Freeze();

                // 选中：外圈 accent 环（用底色撑开 2px 白缝，避免环与色块糊在一起）
                if (isSelected && IsEnabled)
                {
                    dc.DrawRoundedRectangle(accentBrush, null,
                        new Rect(rect.X - 3, rect.Y - 3, rect.Width + 6, rect.Height + 6), 8, 8);
                    dc.DrawRoundedRectangle(panelBrush, null,
                        new Rect(rect.X - 1, rect.Y - 1, rect.Width + 2, rect.Height + 2), 6, 6);
                }

                dc.DrawRoundedRectangle(brush,
                    new Pen(isSelected && IsEnabled ? accentBrush : hairBrush, 1.0),
                    rect, 5, 5);

                // 悬停：加一层极淡的外扩，提示可点（不改色块本身）
                if (IsEnabled && i == _hoverIndex && !isSelected)
                {
                    dc.DrawRoundedRectangle(null, new Pen(accentBrush, 1.0),
                        new Rect(rect.X - 2, rect.Y - 2, rect.Width + 4, rect.Height + 4), 7, 7);
                }
            }
        }

        private Brush Resource(string key, string fallback)
        {
            if (TryFindResource(key) is Brush brush) return brush;
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback));
        }
    }

    /// <summary>预设色：中文名 + 归一化色值。</summary>
    public sealed class ColorPreset
    {
        public ColorPreset(string name, string hex)
        {
            Name = name;
            Hex = hex;
        }

        public string Name { get; }
        public string Hex { get; }
    }
}
