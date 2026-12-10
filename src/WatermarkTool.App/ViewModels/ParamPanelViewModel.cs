using System;
using System.Collections.Generic;
using System.Linq;
using WatermarkTool.App.Infrastructure;
using WatermarkTool.Core.Fonts;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.App.ViewModels
{
    /// <summary>字体下拉项：显示中文名，真值仍是英文原名（渲染按真值走）。</summary>
    public sealed class FontChoice
    {
        public FontChoice(string family, string display)
        {
            Family = family;
            Display = display;
        }

        public string Family { get; }
        public string Display { get; }
        public override string ToString() => Display;
    }

    /// <summary>
    /// 左栏「水印参数」视图模型。对应原版 <c>wm/ui/panel.py::ParamPanel</c>。
    ///
    /// 内部只维护**一份** <see cref="WatermarkSpec"/>（唯一真源）；界面上的
    /// 不透明度用 5–100 的百分比，写回 spec 时经 <see cref="SpecMath.OpacityFromPct"/>
    /// 转成 0.05–1.0 的 alpha，两个方向都走换算函数。
    ///
    /// 冻结期（批处理进行中）**任何**变更都被吞掉 —— 原版刻意不做灰掉以外的
    /// 隐式行为，避免预览线程与批处理争抢同一份内存。
    /// </summary>
    public sealed class ParamPanelViewModel : ObservableObject
    {
        private readonly WatermarkSpec _spec = WatermarkSpec.CreateDefault();

        private string _text = SpecDefaults.Text;
        private FontChoice _font;
        private double _fontPct = SpecDefaults.FontPct;
        private double _marginPct = SpecDefaults.MarginPct;
        private double _angle = SpecDefaults.Angle;
        private double _opacityPct = SpecDefaults.OpacityPct;
        private string _color = SpecDefaults.Color;
        private bool _frozen;

        public ParamPanelViewModel()
        {
            var families = FontCatalog.Families();
            var labels = FontCatalog.DisplayNames(families);
            Fonts = families.Select((family, i) => new FontChoice(family, labels[i])).ToList();
            _font = Fonts.FirstOrDefault(f => string.Equals(f.Family, _spec.FontFamily, StringComparison.OrdinalIgnoreCase))
                    ?? Fonts.FirstOrDefault();
        }

        public event EventHandler SpecChanged;

        public IReadOnlyList<FontChoice> Fonts { get; }

        /// <summary>当前参数的快照。渲染 / 批处理都应拿快照，避免后台线程读正在变化的对象。</summary>
        public WatermarkSpec Spec => _spec.Clone().Normalized();

        public bool IsFrozen
        {
            get => _frozen;
            set => Set(ref _frozen, value);
        }

        public string Text
        {
            get => _text;
            set => Mutate(() => _text = value, s => s.Text = value, nameof(Text));
        }

        public FontChoice Font
        {
            get => _font;
            set => Mutate(() => _font = value, s => s.FontFamily = value?.Family ?? _spec.FontFamily, nameof(Font));
        }

        public double FontPct
        {
            get => _fontPct;
            set => Mutate(() => _fontPct = value, s => s.FontPct = value, nameof(FontPct));
        }

        public double MarginPct
        {
            get => _marginPct;
            set => Mutate(() => _marginPct = value, s => s.MarginPct = value, nameof(MarginPct));
        }

        public double Angle
        {
            get => _angle;
            set => Mutate(() => _angle = value, s => s.Angle = value, nameof(Angle));
        }

        public double OpacityPct
        {
            get => _opacityPct;
            set => Mutate(() => _opacityPct = value, s => s.Opacity = SpecMath.OpacityFromPct(value), nameof(OpacityPct));
        }

        public string Color
        {
            get => _color;
            set => Mutate(() => _color = value, s => s.Color = value, nameof(Color));
        }

        /// <summary>一键恢复默认：全部拽回出厂值，不带任何自定义纪录。</summary>
        public void RestoreDefaults()
        {
            if (_frozen) return;
            var fresh = WatermarkSpec.CreateDefault();
            _spec.Text = fresh.Text;
            _spec.FontFamily = fresh.FontFamily;
            _spec.FontPct = fresh.FontPct;
            _spec.MarginPct = fresh.MarginPct;
            _spec.Angle = fresh.Angle;
            _spec.Opacity = fresh.Opacity;
            _spec.Color = fresh.Color;

            _text = _spec.Text;
            _font = Fonts.FirstOrDefault(f => string.Equals(f.Family, _spec.FontFamily, StringComparison.OrdinalIgnoreCase))
                    ?? Fonts.FirstOrDefault();
            _fontPct = _spec.FontPct;
            _marginPct = _spec.MarginPct;
            _angle = _spec.Angle;
            _opacityPct = SpecMath.OpacityToPct(_spec.Opacity);
            _color = _spec.Color;

            Raise(nameof(Text), nameof(Font), nameof(FontPct), nameof(MarginPct),
                nameof(Angle), nameof(OpacityPct), nameof(Color));
            SpecChanged?.Invoke(this, EventArgs.Empty);
        }

        private void Mutate(Action assign, Action<WatermarkSpec> apply, string property)
        {
            if (_frozen) return;
            apply(_spec);
            var normalized = _spec.Normalized();
            CopyFrom(normalized);
            assign();
            // 把归一化后的真值回填到界面字段（越界输入会被钳到最近边界）
            SyncFromSpec(property);
            SpecChanged?.Invoke(this, EventArgs.Empty);
        }

        private void SyncFromSpec(string changed)
        {
            var text = _spec.Text;
            var font = Fonts.FirstOrDefault(f => string.Equals(f.Family, _spec.FontFamily, StringComparison.OrdinalIgnoreCase)) ?? _font;
            var fontPct = _spec.FontPct;
            var marginPct = _spec.MarginPct;
            var angle = _spec.Angle;
            var opacityPct = SpecMath.OpacityToPct(_spec.Opacity);
            var color = _spec.Color;

            if (!Equals(_text, text)) { _text = text; Raise(nameof(Text)); }
            if (!ReferenceEquals(_font, font)) { _font = font; Raise(nameof(Font)); }
            if (Math.Abs(_fontPct - fontPct) > 1e-9) { _fontPct = fontPct; Raise(nameof(FontPct)); }
            if (Math.Abs(_marginPct - marginPct) > 1e-9) { _marginPct = marginPct; Raise(nameof(MarginPct)); }
            if (Math.Abs(_angle - angle) > 1e-9) { _angle = angle; Raise(nameof(Angle)); }
            if (Math.Abs(_opacityPct - opacityPct) > 1e-9) { _opacityPct = opacityPct; Raise(nameof(OpacityPct)); }
            if (!string.Equals(_color, color, StringComparison.OrdinalIgnoreCase)) { _color = color; Raise(nameof(Color)); }
            Raise(changed);
        }

        private void CopyFrom(WatermarkSpec other)
        {
            _spec.Text = other.Text;
            _spec.FontFamily = other.FontFamily;
            _spec.FontPct = other.FontPct;
            _spec.MarginPct = other.MarginPct;
            _spec.Angle = other.Angle;
            _spec.Opacity = other.Opacity;
            _spec.Color = other.Color;
        }
    }
}
