using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using WatermarkTool.Core.Dlp;
using WatermarkTool.Core.Imaging;
using WatermarkTool.Core.Media;
using WatermarkTool.Core.Spec;

namespace WatermarkTool.Core.Rendering
{
    public sealed class BatchProgress
    {
        public int FileIndex { get; set; }
        public int FileCount { get; set; }
        public int PageDone { get; set; }
        public int PageCount { get; set; } = 1;
        public string Label { get; set; } = string.Empty;

        /// <summary>整体完成度 0–100。</summary>
        public double Percent
        {
            get
            {
                if (FileCount <= 0) return 0;
                var within = PageCount <= 0 ? 0.0 : Math.Min(1.0, PageDone / (double)PageCount);
                return (FileIndex + within) / FileCount * 100.0;
            }
        }
    }

    public sealed class BatchResult
    {
        public int Succeeded { get; set; }
        public List<(string Path, string Error)> Failed { get; } = new List<(string, string)>();

        /// <summary>
        /// 本次成功产出的文件路径。调用方据此决定最终落盘位置（例如处理完成后
        /// 弹「选择保存位置」再搬运），路径本身不含任何 UI 语义。
        /// </summary>
        public List<string> Outputs { get; } = new List<string>();

        public bool Cancelled { get; set; }
    }

    /// <summary>
    /// 批处理编排（纯逻辑，无 UI 依赖）。逐文件打开 → 规划输出 → PDF 走
    /// <see cref="PdfWatermarkWriter"/>、图片走 <see cref="WatermarkRenderer.RenderImage"/> +
    /// <see cref="ImageIO.Save"/>，并在每步通过回调上报进度 / 日志。
    /// </summary>
    public static class BatchRunner
    {
        public static BatchResult Run(
            IList<string> files,
            WatermarkSpec spec,
            string outDir,
            Func<string, string> readPath,
            Action<BatchProgress> onProgress,
            Action<string> onLog,
            CancellationToken ct,
            string suffix = SpecDefaults.Suffix)
        {
            var result = new BatchResult();
            if (files == null || files.Count == 0) return result;

            var total = files.Count;
            for (var index = 0; index < total; index++)
            {
                if (ct.IsCancellationRequested)
                {
                    result.Cancelled = true;
                    break;
                }

                var path = files[index];
                var src = readPath != null ? readPath(path) : path;
                try
                {
                    // 读之前先确认临时明文还在：明文被杀软 / 清理工具删掉时，报「无法打开」
                    // 与「文件本身损坏」在用户看来完全是两件事。
                    var problem = DlpLayer.PlaintextProblem(src);
                    if (problem != null) throw new IOException(problem);

                    using (var doc = new MediaDocument(path, src))
                    {
                        var dst = MediaCatalog.PlanOutput(path, outDir, suffix);
                        string note;
                        if (doc.IsPdf)
                        {
                            var pages = PdfWatermarkWriter.Write(src, dst, spec,
                                (done, count, label) => onProgress?.Invoke(new BatchProgress
                                {
                                    FileIndex = index,
                                    FileCount = total,
                                    PageDone = done,
                                    PageCount = count,
                                    Label = label,
                                }), ct);
                            note = pages + " 页";
                        }
                        else
                        {
                            var source = doc.PageImage(0);
                            var output = WatermarkRenderer.RenderImage(source, spec, 1.0, ct);
                            ImageIO.Save(output, dst, doc.Meta);
                            note = doc.FrameCount > 1 ? "仅首帧（共 " + doc.FrameCount + " 帧）" : "图片";
                        }

                        result.Succeeded++;
                        result.Outputs.Add(dst);
                        onLog?.Invoke("[OK] " + Path.GetFileName(path) + " -> " + Path.GetFileName(dst) + "（" + note + "）");
                    }
                }
                catch (OperationCanceledException)
                {
                    result.Cancelled = true;
                    onLog?.Invoke("[FAIL] 已取消");
                    break;
                }
                catch (Exception ex)
                {
                    result.Failed.Add((path, ex.Message));
                    onLog?.Invoke("[FAIL] " + Path.GetFileName(path) + "：" + ex.Message);
                }

                onProgress?.Invoke(new BatchProgress
                {
                    FileIndex = index,
                    FileCount = total,
                    PageDone = 1,
                    PageCount = 1,
                    Label = string.Empty,
                });
            }

            if (ct.IsCancellationRequested) result.Cancelled = true;
            return result;
        }
    }
}
