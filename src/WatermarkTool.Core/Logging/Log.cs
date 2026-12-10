using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace WatermarkTool.Core.Logging
{
    /// <summary>
    /// 运行日志与错误日志。
    ///
    /// 日志目录：<c>%LOCALAPPDATA%\WatermarkTool\logs</c>（绝不写程序目录）。
    /// 建目录失败必须吞掉并降级到系统临时目录 —— 这个函数同时被「崩溃兜底」调用，
    /// 它一抛异常，兜底就跟着崩，表现为双击 exe 完全没有反应。
    /// </summary>
    public static class Log
    {
        public const string AppName = "WatermarkTool";
        private const long ErrorLogMaxBytes = 512 * 1024;
        private const int ErrorLogBackups = 3;
        private const int RuntimeKeep = 5;

        private static readonly object Gate = new object();
        private static string _logDir;
        private static string _runtimePath;

        public static string LogDirectory
        {
            get
            {
                if (_logDir != null) return _logDir;
                lock (Gate)
                {
                    if (_logDir != null) return _logDir;
                    var baseDir = Environment.GetEnvironmentVariable("LOCALAPPDATA")
                                  ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    var candidate = Path.Combine(baseDir ?? ".", AppName, "logs");
                    try
                    {
                        Directory.CreateDirectory(candidate);
                        _logDir = candidate;
                    }
                    catch
                    {
                        var fallback = Path.Combine(Path.GetTempPath(), AppName, "logs");
                        try { Directory.CreateDirectory(fallback); } catch { /* 连临时目录都建不了就用路径即可 */ }
                        _logDir = fallback;
                    }
                    return _logDir;
                }
            }
        }

        /// <summary>本次运行的日志文件（按 pid 分文件：多实例并行时不会互相截断）。</summary>
        public static string RuntimeLogPath
        {
            get
            {
                if (_runtimePath != null) return _runtimePath;
                lock (Gate)
                {
                    if (_runtimePath != null) return _runtimePath;
                    var dir = LogDirectory;
                    PruneRuntimeLogs(dir);
                    _runtimePath = Path.Combine(dir, "runtime-" + Process.GetCurrentProcess().Id + ".log");
                    try { File.WriteAllText(_runtimePath, string.Empty, Encoding.UTF8); }
                    catch { /* 写不了日志不阻断运行 */ }
                    return _runtimePath;
                }
            }
        }

        public static void Info(string message)
        {
            Write(RuntimeLogPath, message);
        }

        public static void Warn(string message)
        {
            Write(RuntimeLogPath, "[WARN] " + message);
        }

        public static void Error(string message, Exception error = null)
        {
            var text = "[ERROR] " + message + (error == null ? string.Empty : Environment.NewLine + error);
            Write(RuntimeLogPath, text);
            try
            {
                var path = Path.Combine(LogDirectory, "error.log");
                Rotate(path);
                File.AppendAllText(path, "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====" +
                                          Environment.NewLine + text + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // 日志不是主流程，失败一律吞掉
            }
        }

        private static void Write(string path, string message)
        {
            if (string.IsNullOrEmpty(path)) return;
            lock (Gate)
            {
                try
                {
                    File.AppendAllText(path, "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " +
                                             message + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // 同上
                }
            }
        }

        /// <summary>错误日志超限即轮转：error.log → .1 → .2 …，最多留 3 份。</summary>
        private static void Rotate(string path)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length <= ErrorLogMaxBytes) return;
                var oldest = path + "." + ErrorLogBackups;
                if (File.Exists(oldest)) File.Delete(oldest);
                for (var i = ErrorLogBackups - 1; i >= 1; i--)
                {
                    var source = path + "." + i;
                    if (File.Exists(source)) File.Move(source, path + "." + (i + 1));
                }
                File.Move(path, path + ".1");
            }
            catch
            {
                // 轮转失败不影响写入
            }
        }

        private static void PruneRuntimeLogs(string dir)
        {
            try
            {
                var files = new DirectoryInfo(dir).GetFiles("runtime-*.log");
                Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                for (var i = RuntimeKeep; i < files.Length; i++)
                {
                    try { files[i].Delete(); } catch { /* 被占用就下次再删 */ }
                }
            }
            catch
            {
                // 目录不可读就跳过
            }
        }
    }
}
