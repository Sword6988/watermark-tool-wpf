using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Drawing;

namespace WatermarkTool.Core.Spec
{
    /// <summary>
    /// 水印参数常量（唯一真源）。界面、引擎、测试全部引用本类，不得各自写字面量。
    /// </summary>
    public static class SpecDefaults
    {
        /// <summary>默认水印文字。</summary>
        public const string Text = "机密文件";

        /// <summary>默认字体：微软雅黑（Windows 自带，装机量最高）。</summary>
        public const string FontFamily = "Microsoft YaHei";

        /// <summary>输出文件名中缀。</summary>
        public const string Suffix = "_水印版";

        /// <summary>多行文本的行距倍数（内部常量，不对外暴露为参数）。</summary>
        public const double LineSpacing = 1.15;

        public const double FontPctMin = 0.5;
        public const double FontPctMax = 30.0;
        public const double MarginPctMin = 0.0;
        public const double MarginPctMax = 20.0;
        public const double AngleMin = -180.0;
        public const double AngleMax = 180.0;
        public const double OpacityMin = 0.05;
        public const double OpacityMax = 1.0;
        public const double OpacityPctMin = 5.0;
        public const double OpacityPctMax = 100.0;

        public const double FontPct = 4.0;
        public const double MarginPct = 3.0;
        public const double Angle = 30.0;
        public const double Opacity = 0.30;
        public const double OpacityPct = 30.0;
        public const string Color = "#d32f2f";

        public const double FontPctStep = 1.0;
        public const double MarginPctStep = 1.0;
        public const double AngleStep = 1.0;
        public const double OpacityPctStep = 1.0;

        /// <summary>预设色（名称, #rrggbb）。界面只提供预设色，不做自定义取色。</summary>
        public static readonly (string Name, string Hex)[] ColorPresets =
        {
            ("红", "#d32f2f"),
            ("黑", "#1a1a1f"),
            ("蓝", "#1565c0"),
            ("绿", "#2e7d32"),
            ("橙", "#e65100"),
            ("灰", "#616161"),
        };

        /// <summary>参数序列化格式版本号（字段语义变化时才递增）。</summary>
        public const int SchemaVersion = 1;
    }

    /// <summary>
    /// 一份完整的水印参数快照。所有字段都有安全默认值。
    ///
    /// 水印恒以平铺方式铺满整页：没有「平铺」开关，也没有位置偏移字段，
    /// 位置与排布完全由 <see cref="Layout.LayoutEngine"/> 决定，用户不可调节。
    /// </summary>
    public sealed class WatermarkSpec
    {
        public string Text { get; set; } = SpecDefaults.Text;
        public string FontFamily { get; set; } = SpecDefaults.FontFamily;

        /// <summary>字号，单位 = 页面短边的百分比。</summary>
        public double FontPct { get; set; } = SpecDefaults.FontPct;

        /// <summary>四周边距，单位 = 页面短边的百分比。</summary>
        public double MarginPct { get; set; } = SpecDefaults.MarginPct;

        /// <summary>旋转角度（循环量，顺时针为正）。</summary>
        public double Angle { get; set; } = SpecDefaults.Angle;

        /// <summary>不透明度（内部 alpha 0.05–1.0）。</summary>
        public double Opacity { get; set; } = SpecDefaults.Opacity;

        /// <summary>颜色（归一化为 #rrggbb）。</summary>
        public string Color { get; set; } = SpecDefaults.Color;

        public static WatermarkSpec CreateDefault() => new WatermarkSpec().Normalized();

        public WatermarkSpec Clone()
        {
            return new WatermarkSpec
            {
                Text = Text,
                FontFamily = FontFamily,
                FontPct = FontPct,
                MarginPct = MarginPct,
                Angle = Angle,
                Opacity = Opacity,
                Color = Color,
            };
        }

        /// <summary>返回合法化后的副本：类型安全 + 区间夹紧，任何非法值都不抛异常。</summary>
        public WatermarkSpec Normalized()
        {
            var copy = Clone();
            var text = copy.Text ?? string.Empty;
            if (text.Trim().Length == 0) text = SpecDefaults.Text;
            var family = (copy.FontFamily ?? string.Empty).Trim();
            if (family.Length == 0) family = SpecDefaults.FontFamily;

            copy.Text = text;
            copy.FontFamily = family;
            copy.FontPct = SpecMath.Clamp(SpecMath.ToDouble(copy.FontPct, SpecDefaults.FontPct),
                SpecDefaults.FontPctMin, SpecDefaults.FontPctMax);
            copy.MarginPct = SpecMath.Clamp(SpecMath.ToDouble(copy.MarginPct, SpecDefaults.MarginPct),
                SpecDefaults.MarginPctMin, SpecDefaults.MarginPctMax);
            copy.Angle = SpecMath.WrapDeg(copy.Angle);
            copy.Opacity = SpecMath.Clamp(SpecMath.ToDouble(copy.Opacity, SpecDefaults.Opacity),
                SpecDefaults.OpacityMin, SpecDefaults.OpacityMax);
            copy.Color = SpecMath.NormalizeColor(copy.Color);
            return copy;
        }

        /// <summary>按换行拆成多行文本；空文本回退为默认文本。</summary>
        public string[] Lines()
        {
            var txt = Text ?? string.Empty;
            if (txt.Trim().Length == 0) txt = SpecDefaults.Text;
            var parts = txt.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            return parts.Length == 0 ? new[] { txt } : parts;
        }

        /// <summary>块位图缓存的参数指纹（不含字号：字号由调用方拼进 key）。</summary>
        public string BlockKey()
        {
            return string.Join("\u0001", new[]
            {
                string.Join("\u0002", Lines()),
                FontFamily,
                SpecMath.Round(Angle, 4).ToString("F4", CultureInfo.InvariantCulture),
                SpecMath.Round(Opacity, 6).ToString("F6", CultureInfo.InvariantCulture),
                SpecMath.NormalizeColor(Color),
            });
        }

        /// <summary>整页渲染缓存（PDF 图层）的参数指纹。</summary>
        public string RenderKey()
        {
            return string.Join("\u0001", new[]
            {
                (Text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n'),
                FontFamily,
                SpecMath.Round(FontPct, 4).ToString("F4", CultureInfo.InvariantCulture),
                SpecMath.Round(MarginPct, 4).ToString("F4", CultureInfo.InvariantCulture),
                SpecMath.Round(Angle, 4).ToString("F4", CultureInfo.InvariantCulture),
                SpecMath.Round(Opacity, 6).ToString("F6", CultureInfo.InvariantCulture),
                SpecMath.NormalizeColor(Color),
            });
        }

        public bool ValueEquals(WatermarkSpec other)
        {
            if (other == null) return false;
            var a = Normalized();
            var b = other.Normalized();
            return a.Text == b.Text
                   && a.FontFamily == b.FontFamily
                   && Math.Abs(a.FontPct - b.FontPct) < 1e-9
                   && Math.Abs(a.MarginPct - b.MarginPct) < 1e-9
                   && Math.Abs(a.Angle - b.Angle) < 1e-9
                   && Math.Abs(a.Opacity - b.Opacity) < 1e-9
                   && a.Color == b.Color;
        }
    }

    /// <summary>参数合法化的小工具（夹紧 / 取模 / 颜色归一化）。</summary>
    public static class SpecMath
    {
        private static readonly Regex HexRe = new Regex("^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6})$",
            RegexOptions.CultureInvariant);

        private const string UnsafeSuffixChars = "\\/:*?\"<>|\r\n\t";

        public static double Clamp(double value, double lo, double hi)
        {
            return value < lo ? lo : (value > hi ? hi : value);
        }

        public static double Round(double value, int digits)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? 0.0 : Math.Round(value, digits);
        }

        /// <summary>
        /// 把任意角度归一到 (-180, 180]。角度是循环量，不能用 clamp：
        /// 350° 被夹成 180° 是把方向改掉了，必须取模。
        /// </summary>
        public static double WrapDeg(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) value = SpecDefaults.Angle;
            var ang = value % 360.0;
            if (ang > 180.0) ang -= 360.0;
            else if (ang <= -180.0) ang += 360.0;
            return Math.Abs(ang) < 1e-12 ? 0.0 : ang;
        }

        public static double ToDouble(object value, double fallback)
        {
            if (value == null) return fallback;
            try
            {
                var d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) return fallback;
                return d;
            }
            catch
            {
                return fallback;
            }
        }

        public static double OpacityToPct(double alpha)
        {
            return Clamp(ToDouble(alpha, SpecDefaults.Opacity) * 100.0,
                SpecDefaults.OpacityPctMin, SpecDefaults.OpacityPctMax);
        }

        public static double OpacityFromPct(double pct)
        {
            return Clamp(ToDouble(pct, SpecDefaults.OpacityPct) / 100.0,
                SpecDefaults.OpacityMin, SpecDefaults.OpacityMax);
        }

        /// <summary>把任意颜色写法归一化成 #rrggbb；认不出则回退默认色。</summary>
        public static string NormalizeColor(string value)
        {
            var raw = (value ?? string.Empty).Trim();
            if (raw.Length == 0) return SpecDefaults.Color;
            try
            {
                var color = ColorTranslator.FromHtml(raw);
                return "#" + color.R.ToString("x2") + color.G.ToString("x2") + color.B.ToString("x2");
            }
            catch
            {
                // 交给下面的十六进制兜底
            }
            if (HexRe.IsMatch(raw))
            {
                if (raw.Length == 4)
                    return "#" + string.Concat(raw[1].ToString(), raw[1].ToString(),
                                   raw[2].ToString(), raw[2].ToString(),
                                   raw[3].ToString(), raw[3].ToString());
                return raw.ToLowerInvariant();
            }
            return SpecDefaults.Color;
        }

        /// <summary>
        /// 把用户填的「输出后缀」净化成可直接拼进文件名的中缀：
        /// 去掉路径分隔符与 Windows 非法字符，避免写出输出目录（路径穿越）。
        /// </summary>
        public static string SafeSuffix(string value, string fallback = SpecDefaults.Suffix)
        {
            var raw = value ?? string.Empty;
            var cleaned = raw.Trim();
            foreach (var ch in UnsafeSuffixChars)
                cleaned = cleaned.Replace(ch.ToString(), string.Empty);
            cleaned = cleaned.Trim();
            return cleaned.Length == 0 ? fallback : cleaned;
        }

        /// <summary>#rrggbb -> Color（非法则返回默认色）。</summary>
        public static Color ToDrawingColor(string hex)
        {
            var normalized = NormalizeColor(hex);
            return ColorTranslator.FromHtml(normalized);
        }
    }
}
