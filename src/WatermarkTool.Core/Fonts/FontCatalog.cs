using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.Core.Fonts
{
    /// <summary>
    /// 系统字体发现与缓存。
    ///
    /// 策略：
    ///   * 枚举已安装字体家族（GDI+ 的 <see cref="FontFamily.Families"/>，与渲染共用同一来源，
    ///     避免「下拉框里有的字体渲染时找不到」）；
    ///   * **能排中文的家族排前面**，组内按优先次序 + 字母序；
    ///   * 下拉框显示中文名（<see cref="DisplayName"/>），渲染 / 序列化仍用英文原名。
    ///
    /// 与 Python 原实现的差异（已知且可接受）：原实现用「中 / U+FFFF」两次字形位图比较
    /// 来判定是否真有汉字字形；GDI+ 没有暴露字形覆盖查询，这里改用
    /// 「家族名 + 显示名 + 已知中日韩字体名单」的启发式判定。对常见装机环境等价。
    /// </summary>
    public static class FontCatalog
    {
        /// <summary>界面与渲染的字体优先列表（微软雅黑最前：Windows 自带、装机率最高）。</summary>
        public static readonly string[] PreferredFamilies =
        {
            "Microsoft YaHei",
            "Microsoft YaHei UI",
            "HarmonyOS Sans SC",
            "SimSun",
            "SimHei",
            "Noto Sans SC",
            "Source Han Sans CN",
            "Segoe UI",
        };

        /// <summary>英文家族名 → 界面中文显示名（只做展示层翻译）。</summary>
        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase)
        {
            // HarmonyOS
            { "HarmonyOS Sans SC", "鸿蒙黑体" },
            { "HarmonyOS Sans TC", "鸿蒙黑体（繁）" },
            { "HarmonyOS Serif SC", "鸿蒙宋体" },
            // 微软中文
            { "Microsoft YaHei", "微软雅黑" },
            { "Microsoft YaHei UI", "微软雅黑 UI" },
            { "Microsoft YaHei Light", "微软雅黑 Light" },
            { "Microsoft JhengHei", "微软正黑体" },
            { "Microsoft JhengHei UI", "微软正黑体 UI" },
            { "DengXian", "等线" },
            { "DengXian Light", "等线 Light" },
            { "SimSun", "宋体" },
            { "NSimSun", "新宋体" },
            { "SimHei", "黑体" },
            { "KaiTi", "楷体" },
            { "FangSong", "仿宋" },
            { "LiSu", "隶书" },
            { "YouYuan", "幼圆" },
            { "MingLiU", "细明体" },
            { "PMingLiU", "新细明体" },
            { "MingLiU_HKSCS", "细明体 HKSCS" },
            // 华文（ST）
            { "STSong", "华文宋体" },
            { "STZhongsong", "华文中宋" },
            { "STHeiti", "华文黑体" },
            { "STXihei", "华文细黑" },
            { "STKaiti", "华文楷体" },
            { "STXingkai", "华文行楷" },
            { "STFangsong", "华文仿宋" },
            { "STLiti", "华文隶书" },
            { "STHupo", "华文琥珀" },
            { "STCaiyun", "华文彩云" },
            { "STXinwei", "华文新魏" },
            // 思源 / Noto
            { "Noto Sans SC", "思源黑体" },
            { "Noto Serif SC", "思源宋体" },
            { "Noto Sans CJK SC", "思源黑体 CJK" },
            { "Noto Serif CJK SC", "思源宋体 CJK" },
            { "Noto Sans TC", "思源黑体（繁）" },
            { "Noto Serif TC", "思源宋体（繁）" },
            { "Source Han Sans CN", "思源黑体 CN" },
            { "Source Han Serif CN", "思源宋体 CN" },
            { "Source Han Sans SC", "思源黑体 SC" },
            { "Source Han Serif SC", "思源宋体 SC" },
            // 方正
            { "FZXiaoBiaoSong-B05S", "方正小标宋" },
            { "FZHei-B01S", "方正黑体" },
            { "FZKai-Z03S", "方正楷体" },
            { "FZSong-Z13S", "方正书宋" },
            { "FZFangSong-Z02S", "方正仿宋" },
            { "FZShuTi", "方正舒体" },
            { "FZYaoTi", "方正姚体" },
            // 日 / 韩（能排汉字，按中文组对待）
            { "MS Gothic", "MS 哥特体（日文）" },
            { "MS PGothic", "MS P哥特体（日文）" },
            { "MS Mincho", "MS 明朝（日文）" },
            { "MS PMincho", "MS P明朝（日文）" },
            { "Yu Gothic", "Yu 哥特体（日文）" },
            { "Yu Mincho", "Yu 明朝（日文）" },
            { "Meiryo", "Meiryo（日文）" },
            { "Malgun Gothic", "Malgun 哥特体（韩文）" },
            { "Batang", "Batang（韩文）" },
            { "Gulim", "Gulim（韩文）" },
            // 其它常见中文字体
            { "WenQuanYi Zen Hei", "文泉驿正黑" },
            { "WenQuanYi Micro Hei", "文泉驿微米黑" },
            { "PingFang SC", "苹方" },
            { "PingFang TC", "苹方（繁）" },
            { "Heiti SC", "黑体-简" },
            { "Songti SC", "宋体-简" },
            { "Hiragino Sans GB", "冬青黑体" },
            { "Alibaba PuHuiTi", "阿里巴巴普惠体" },
            { "Alibaba PuHuiTi 3.0", "阿里巴巴普惠体 3.0" },
        };

        /// <summary>不能排汉字、应排在列表后半段的西文家族（其余带标签的都算中日韩字体）。</summary>
        private static readonly HashSet<string> WesternOnly = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            "Segoe UI", "Segoe UI Semibold", "Segoe UI Light", "Arial", "Calibri", "Tahoma",
            "Verdana", "Times New Roman", "Georgia", "Consolas", "Courier New", "Trebuchet MS",
        };

        /// <summary>名字里带这些片段的家族，一般就是中日韩字体（未收录进标签表时的兜底）。</summary>
        private static readonly string[] CjkNameHints =
        {
            "hei", "song", "sun", "kai", "ming", "yahei", "jhenghei", "dengxian", "fangsong",
            "gothic", "mincho", "meiryo", "batang", "gulim", "nanum", "pingfang", "han ",
            "han-s", "source han", "wenquanyi", "noto sans cjk", "noto serif cjk", "youyuan",
            "lisu", "fz", "st", "cjk", "sc", "tc", "黑", "宋", "楷", "仿", "隶", "雅",
        };

        private static readonly object Gate = new object();
        private static List<string> _sortedFamilies;
        private static HashSet<string> _installed;
        private static string _defaultFamily;

        /// <summary>本机已安装的字体家族名（英文原名）。</summary>
        public static IReadOnlyList<string> Installed()
        {
            EnsureScanned();
            return _sortedFamilies;
        }

        /// <summary>可排中文的在前、西文在后；组内优先字体靠前，其余按字母序。</summary>
        public static IReadOnlyList<string> Families()
        {
            EnsureScanned();
            return _sortedFamilies;
        }

        public static bool HasFamily(string family)
        {
            EnsureScanned();
            return !string.IsNullOrWhiteSpace(family) && _installed.Contains(family);
        }

        /// <summary>本机可用的默认字体家族（微软雅黑优先）。</summary>
        public static string DefaultFamily()
        {
            EnsureScanned();
            return _defaultFamily;
        }

        /// <summary>家族名的界面显示名；没收录的家族原样返回英文原名。</summary>
        public static string DisplayName(string family)
        {
            if (string.IsNullOrWhiteSpace(family)) return string.Empty;
            return Labels.TryGetValue(family, out var label) ? label : family;
        }

        /// <summary>把家族名列表翻成显示名列表（逐项对齐、重名消歧）。</summary>
        public static List<string> DisplayNames(IEnumerable<string> families)
        {
            var list = families?.ToList() ?? new List<string>();
            var labels = list.Select(DisplayName).ToList();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var label in labels)
                counts[label] = counts.TryGetValue(label, out var c) ? c + 1 : 1;
            for (var i = 0; i < labels.Count; i++)
                if (counts[labels[i]] > 1)
                    labels[i] = labels[i] + "（" + list[i] + "）";
            return labels;
        }

        /// <summary>该字体是否真能排出汉字（启发式判定，见类注释）。</summary>
        public static bool CanRenderCjk(string family)
        {
            if (string.IsNullOrWhiteSpace(family)) return false;
            if (WesternOnly.Contains(family)) return false;
            if (Labels.ContainsKey(family)) return true;
            if (ContainsCjk(DisplayName(family))) return true;
            var lower = family.ToLowerInvariant();
            // 只看「词」级片段，避免 "Arial Unicode MS" 之类被误判为西文（其实能排中文）
            if (lower.Contains("unicode")) return true;
            return CjkNameHints.Any(h => lower.Contains(h));
        }

        /// <summary>把家族名解析成本机可用的字体（找不到时沿优先列表回退）。</summary>
        public static string Resolve(string family)
        {
            EnsureScanned();
            if (!string.IsNullOrWhiteSpace(family) && _installed.Contains(family)) return family;
            foreach (var preferred in PreferredFamilies)
                if (_installed.Contains(preferred)) return preferred;
            foreach (var candidate in _sortedFamilies)
                if (CanRenderCjk(candidate)) return candidate;
            return _sortedFamilies.Count > 0 ? _sortedFamilies[0] : SpecDefaults.FontFamily;
        }

        /// <summary>按家族名 + 像素字号创建 GDI+ 字体（失败则回退默认字体）。</summary>
        public static Font CreateFont(string family, float sizePx)
        {
            var resolved = Resolve(family);
            var px = Math.Max(1f, sizePx);
            try
            {
                return new Font(resolved, px, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            catch
            {
                try
                {
                    return new Font(DefaultFamily(), px, FontStyle.Regular, GraphicsUnit.Pixel);
                }
                catch
                {
                    return new Font(FontFamily.GenericSansSerif, px, FontStyle.Regular, GraphicsUnit.Pixel);
                }
            }
        }

        private static bool ContainsCjk(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (var ch in text)
            {
                var code = (int)ch;
                if ((code >= 0x2E80 && code <= 0x9FFF) ||
                    (code >= 0xF900 && code <= 0xFAFF) ||
                    (code >= 0xFF00 && code <= 0xFFEF))
                    return true;
            }
            return false;
        }

        private static void EnsureScanned()
        {
            if (_sortedFamilies != null) return;
            lock (Gate)
            {
                if (_sortedFamilies != null) return;
                var names = new List<string>();
                try
                {
                    foreach (var family in FontFamily.Families)
                    {
                        var name = family?.Name;
                        if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name))
                            names.Add(name);
                    }
                }
                catch
                {
                    // 枚举失败：保持空表，Resolve 会回退到 GDI+ 通用字体
                }

                var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < PreferredFamilies.Length; i++) rank[PreferredFamilies[i]] = i;

                names.Sort((a, b) =>
                {
                    var cjkA = CanRenderCjk(a) ? 0 : 1;
                    var cjkB = CanRenderCjk(b) ? 0 : 1;
                    if (cjkA != cjkB) return cjkA.CompareTo(cjkB);
                    var hasA = rank.TryGetValue(a, out var ra);
                    var hasB = rank.TryGetValue(b, out var rb);
                    if (hasA || hasB)
                    {
                        if (!hasA) return 1;
                        if (!hasB) return -1;
                        if (ra != rb) return ra.CompareTo(rb);
                    }
                    return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
                });

                _sortedFamilies = names;
                _installed = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);

                _defaultFamily = PreferredFamilies[0];
                foreach (var preferred in PreferredFamilies)
                {
                    if (!_installed.Contains(preferred)) continue;
                    _defaultFamily = preferred;
                    break;
                }
            }
        }
    }
}
