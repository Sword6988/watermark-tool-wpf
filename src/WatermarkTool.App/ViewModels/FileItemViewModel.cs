using System;
using System.IO;
using WatermarkTool.App.Infrastructure;
using WatermarkTool.Core.Media;

namespace WatermarkTool.App.ViewModels
{
    /// <summary>
    /// 文件列表一行。对应原版 <c>wm/ui/app.py</c> 的文件卡片条目：
    /// 文件名 + 类型标 + 所在目录 + 解密状态。
    /// </summary>
    public sealed class FileItemViewModel : ObservableObject
    {
        private string _dlpText = string.Empty;
        private int _pageCount = 1;

        public FileItemViewModel(string path)
        {
            Path = path;
            Name = System.IO.Path.GetFileName(path);
            Directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) ?? string.Empty;
            Kind = MediaCatalog.KindOf(path);
            KindText = Kind == MediaKind.Pdf ? "PDF" : "图片";
        }

        public string Path { get; }
        public string Name { get; }
        public string Directory { get; }
        public MediaKind? Kind { get; }
        public string KindText { get; }

        /// <summary>
        /// 实际读取路径：普通文件就是自己；DLP 加密文件指向受控临时目录里的明文副本。
        /// 由 <see cref="MainViewModel"/> 在加文件时写入。
        /// </summary>
        public string ReadPath { get; set; }

        /// <summary>总页数（图片恒为 1）；加文件时探测一次，供页码导航立即响应。</summary>
        public int PageCount
        {
            get => _pageCount;
            set => Set(ref _pageCount, Math.Max(1, value));
        }

        /// <summary>解密状态提示，普通文件为空（不占位）。</summary>
        public string DlpText
        {
            get => _dlpText;
            set => Set(ref _dlpText, value);
        }

        public string ToolTip => Path;
    }
}
