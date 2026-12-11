using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using WatermarkTool.Core.Logging;

namespace WatermarkTool.Core.Dlp
{
    public enum DlpState
    {
        /// <summary>文件本来就没加密（未命中魔数）—— 零额外开销。</summary>
        Plain,
        /// <summary>命中魔数，但按原路径就能读出明文（白名单生效 / 魔数误判）。</summary>
        Direct,
        /// <summary>命中魔数且原路径读不开，已解密到受控临时目录。</summary>
        Decrypted,
        /// <summary>命中魔数且所有通道都解不了。</summary>
        Failed,
    }

    public sealed class DlpResolution
    {
        public string Path { get; set; }
        public string ReadPath { get; set; }
        public DlpState State { get; set; }
        public string Message { get; set; }
        public bool Ok => State != DlpState.Failed && !string.IsNullOrEmpty(Path);
    }

    /// <summary>
    /// 加密文件（DLP / 透明加密）探测与解密适配层。
    ///
    /// 背景：内网加密软件把手件以密文写在磁盘上，直接解码必然失败。本层负责在文件
    /// **被打开之前**把「密文路径」换成「可读的明文路径」，让渲染与批处理完全不感知加密。
    ///
    /// 四条铁律：
    ///   1. **先探测再解密** —— 只读文件头几个字节做魔数比对，非加密文件零额外开销；
    ///   2. **不做进程伪装** —— 只是让系统自带的 cmd.exe / powershell.exe 去读文件，
    ///      驱动按进程决定是否返回明文，能否解密完全由管理员策略决定；
    ///   3. **绝不覆盖原文件** —— 交给解密器的是临时目录里的密文副本；
    ///   4. **明文只落受控临时目录**，用完立即删除。
    /// </summary>
    public static class DlpLayer
    {
        private static readonly byte[] DefaultMagic = { 0x88, 0x7d, 0x1c };
        private const double DefaultTimeout = 30.0;
        private const double LddecTimeout = 60.0;
        private const double AdhocBudget = 120.0;
        private static readonly long DefaultMaxPlainBytes = 4L * 1024 * 1024 * 1024;

        /// <summary>
        /// 明文目录里的归属标记。进程用 <c>FileShare.None</c> 独占持有这个文件；
        /// 进程一死（正常退出 / 崩溃 / 强杀）内核立刻放锁，下一次启动据此判断孤儿。
        /// </summary>
        public const string OwnerLockName = ".owner.lock";

        private static readonly Regex OwnedDirPattern = new Regex(
            "^wm-dlp-[0-9a-f]{12}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly object Gate = new object();
        private static readonly List<string> PlainDirs = new List<string>();
        /// <summary>本进程持有的归属锁，键为目录；与 PlainDirs 同步增删。</summary>
        private static readonly Dictionary<string, FileStream> OwnerLocks =
            new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
        private static long _plainBytes;
        private static bool _exitHooked;

        /// <summary>当前已登记在册的临时明文字节数（自检 / 诊断用，只读）。</summary>
        public static long CurrentPlainBytes { get { lock (Gate) return _plainBytes; } }

        public sealed class DecryptChannel
        {
            public string Name;
            public Func<string, string, double, (bool ok, string error)> Decrypt;
        }

        // ------------------------------------------------------------------
        // 探测
        // ------------------------------------------------------------------

        /// <summary>加密魔数（可用环境变量 WM_DLP_MAGIC，十六进制串如 "88 7d 1c" 覆盖）。</summary>
        public static byte[] Magic()
        {
            var raw = Environment.GetEnvironmentVariable("WM_DLP_MAGIC");
            if (string.IsNullOrWhiteSpace(raw)) return DefaultMagic;
            try
            {
                var parts = raw.Split(new[] { ' ', ',', '-' }, StringSplitOptions.RemoveEmptyEntries);
                var bytes = parts.Select(p => Convert.ToByte(p, 16)).ToArray();
                return bytes.Length > 0 ? bytes : DefaultMagic;
            }
            catch
            {
                Log.Warn("WM_DLP_MAGIC 格式无法解析，已按默认魔数处理：" + raw);
                return DefaultMagic;
            }
        }

        /// <summary>文件头是否命中加密魔数（只读文件头几个字节）。</summary>
        public static bool IsEncrypted(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length < 3) return false;
                var magic = Magic();
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    var head = new byte[magic.Length];
                    var read = stream.Read(head, 0, head.Length);
                    if (read < magic.Length) return false;
                    for (var i = 0; i < magic.Length; i++)
                        if (head[i] != magic[i]) return false;
                    return true;
                }
            }
            catch
            {
                // 读不了就不能断定是加密：交给下游按原样尝试
                return false;
            }
        }

        /// <summary>按原路径能否真正打开（命中魔数但驱动已返回明文时，应原样继续）。</summary>
        private static bool ProbeReadable(string path)
        {
            try
            {
                var kind = Media.MediaCatalog.KindOf(path);
                if (kind == Media.MediaKind.Pdf)
                {
                    using (var doc = PdfiumViewer.PdfDocument.Load(path))
                        return doc.PageCount > 0;
                }
                // BigTIFF 在 ImageSharp 2.1.11 上会死循环（见 ImageIO.IsBigTiff）：
                // 探测阶段同样不能把它喂给解码器，直接判为「打不开」。
                if (Media.ImageIO.IsBigTiff(path)) return false;

                using (var image = SixLabors.ImageSharp.Image.Load(path))
                    return image.Width > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>校验解密产物：非空且文件头不再是密文。</summary>
        public static string VerifyPlaintext(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return "解密产物不存在";
                if (info.Length <= 0) return "解密产物为空文件";
                var magic = Magic();
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    var head = new byte[magic.Length];
                    var read = stream.Read(head, 0, head.Length);
                    if (read == magic.Length)
                    {
                        var same = true;
                        for (var i = 0; i < magic.Length; i++)
                            if (head[i] != magic[i]) { same = false; break; }
                        if (same) return "解密产物仍是密文（当前环境未获授权解密该文件）";
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                return "解密产物无法读取：" + ex.Message;
            }
        }

        // ------------------------------------------------------------------
        // 临时明文目录
        // ------------------------------------------------------------------

        private static void EnsureExitHook()
        {
            if (_exitHooked) return;
            _exitHooked = true;
            try { AppDomain.CurrentDomain.ProcessExit += (s, e) => ReleaseAll(); }
            catch { /* 注册不上就只能依赖显式释放 */ }
        }

        /// <summary>
        /// 启动时清理上一次进程被强杀 / 崩溃遗留的明文目录，返回清理个数。
        ///
        /// 归属判定不靠 PID（会复用、跨会话难比对），靠**内核文件锁**：
        /// 每个明文目录创建时放一个 <see cref="OwnerLockName"/>，持有进程以
        /// <c>FileShare.None</c> 独占打开；进程被杀时内核立刻放锁。扫描时若能以
        /// <c>FileShare.None</c> 打开，说明没有活进程持有 → 孤儿，直接删；打不开就跳过，
        /// 绝不碰另一个实例正在用的明文。旧版（无锁文件）的残留按 30 分钟年龄兜底清理。
        /// </summary>
        public static int CleanupOrphanPlaintexts()
        {
            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(Path.GetTempPath(), "wm-dlp-*");
            }
            catch (Exception ex)
            {
                Log.Warn("扫描遗留明文目录失败：" + ex.Message);
                return 0;
            }

            var removed = 0;
            foreach (var dir in dirs)
            {
                // 严格匹配本工具生成的名字：wm-dlp- + 12 位 hex，避免误删同前缀的无关目录
                if (!OwnedDirPattern.IsMatch(Path.GetFileName(dir) ?? string.Empty)) continue;

                lock (Gate)
                {
                    if (PlainDirs.Contains(dir)) continue; // 本进程正在持有
                }

                var lockPath = Path.Combine(dir, OwnerLockName);
                bool orphan;
                if (File.Exists(lockPath))
                {
                    FileStream probe = null;
                    try
                    {
                        // 打不开（共享冲突 / 权限不足）一律视为「别人在用」，跳过
                        probe = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                        orphan = true;
                    }
                    catch (IOException) { continue; }
                    catch (UnauthorizedAccessException) { continue; }
                    catch (Exception ex)
                    {
                        Log.Warn("检查明文目录归属失败（" + Path.GetFileName(dir) + "）：" + ex.Message);
                        continue;
                    }
                    finally { probe?.Dispose(); }
                }
                else
                {
                    // 旧版本遗留：没有归属锁可判，按最后写入时间兜底，避免切掉仍在使用的明文
                    try
                    {
                        orphan = DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > TimeSpan.FromMinutes(30);
                    }
                    catch { continue; }
                }

                if (!orphan) continue;
                try
                {
                    Directory.Delete(dir, true);
                    removed++;
                    Log.Info("[dlp] 清理遗留明文目录：" + Path.GetFileName(dir));
                }
                catch (Exception ex)
                {
                    Log.Warn("清理遗留明文目录失败（" + Path.GetFileName(dir) + "）：" + ex.Message);
                }
            }
            return removed;
        }

        /// <summary>为某个源文件分配一份受控的临时明文路径。</summary>
        public static string NewPlaintextPath(string src)
        {
            EnsureExitHook();
            string dir;
            lock (Gate)
            {
                dir = Path.Combine(Path.GetTempPath(), "wm-dlp-" + Guid.NewGuid().ToString("N").Substring(0, 12));
                Directory.CreateDirectory(dir);
                PlainDirs.Add(dir);
                try
                {
                    // 独占持有；进程被 OS 回收时自动放锁。锁建不起来只记 WARN，
                    // 不阻断解密 —— 退回到「正常退出靠 ReleaseAll」的旧行为。
                    OwnerLocks[dir] = new FileStream(Path.Combine(dir, OwnerLockName),
                        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                }
                catch (Exception ex)
                {
                    Log.Warn("明文目录归属锁建立失败：" + ex.Message);
                }
            }
            return Path.Combine(dir, Path.GetFileName(src));
        }

        /// <summary>
        /// 删除某个临时明文（连同它所在的临时目录），并把它的字节数从总量里扣回去。
        /// 不扣回去的话，反复「添加加密文件 → 从列表移除」会让 _plainBytes 只增不减，
        /// 最终把完全合法的文件误拒成「明文量已超上限」；明文文件本身也会一直留在盘上。
        /// </summary>
        public static void Release(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            // 只认受控临时目录里的明文。原实现无条件 File.Delete(path)，一旦调用方把
            // 普通源文件（ReadPath == 原路径）传进来就会删掉用户原件 —— 必须先挡住。
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir) ||
                !Path.GetFileName(dir).StartsWith("wm-dlp-", StringComparison.Ordinal)) return;
            try
            {
                long released = 0;
                if (File.Exists(path))
                {
                    try { released = new FileInfo(path).Length; } catch { /* 拿不到大小就按 0 扣 */ }
                    File.Delete(path);
                }
                // 先放归属锁再删目录：Windows 上 FileShare.None 的句柄没关，
                // Directory.Delete 会失败 —— 恰恰是「正常退出也留残留」的坑。
                lock (Gate)
                {
                    if (OwnerLocks.TryGetValue(dir, out var handle))
                    {
                        try { handle.Dispose(); } catch { /* 已经关了 */ }
                        OwnerLocks.Remove(dir);
                    }
                }
                try { Directory.Delete(dir, true); } catch { /* 目录里可能还有别的文件 */ }
                lock (Gate)
                {
                    PlainDirs.Remove(dir);
                    _plainBytes -= released;
                    if (_plainBytes < 0) _plainBytes = 0;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("清理临时明文失败（" + Path.GetFileName(path) + "）：" + ex.Message);
            }
        }

        public static void ReleaseAll()
        {
            List<string> dirs;
            lock (Gate)
            {
                dirs = new List<string>(PlainDirs);
                PlainDirs.Clear();
                foreach (var pair in OwnerLocks)
                {
                    try { pair.Value.Dispose(); } catch { /* 已经关了 */ }
                }
                OwnerLocks.Clear();
                _plainBytes = 0;
            }
            foreach (var dir in dirs)
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
                catch (Exception ex) { Log.Warn("清理临时明文目录失败：" + ex.Message); }
            }
        }

        /// <summary>明文失效检测：批处理 / 预览读之前确认临时明文还在且非空。</summary>
        public static string PlaintextProblem(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir) ||
                !Path.GetFileName(dir).StartsWith("wm-dlp-", StringComparison.Ordinal)) return null;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return "解密出的临时明文已不存在（可能被杀毒或清理工具删除），请移除后重新添加该文件";
                if (info.Length <= 0) return "解密出的临时明文为空，请移除后重新添加该文件";
                return null;
            }
            catch (Exception ex)
            {
                return "解密出的临时明文无法访问：" + ex.Message;
            }
        }

        // ------------------------------------------------------------------
        // 解密通道
        // ------------------------------------------------------------------

        private static double Timeout()
        {
            var raw = Environment.GetEnvironmentVariable("WM_DLP_TIMEOUT");
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0
                ? v
                : DefaultTimeout;
        }

        private static double Budget()
        {
            var raw = Environment.GetEnvironmentVariable("WM_DLP_BUDGET");
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) &&
                !double.IsNaN(v) && !double.IsInfinity(v)) return v;
            return AdhocBudget;
        }

        private static double MaxPlainBytes()
        {
            var raw = Environment.GetEnvironmentVariable("WM_DLP_MAX_BYTES");
            if (long.TryParse(raw, out var v) && v >= 0) return v;
            return DefaultMaxPlainBytes;
        }

        private static bool Enabled()
        {
            var raw = Environment.GetEnvironmentVariable("WM_DLP_ENABLE");
            if (string.IsNullOrWhiteSpace(raw)) return true;
            var value = raw.Trim().ToLowerInvariant();
            return !(value == "0" || value == "off" || value == "false" || value == "no");
        }

        /// <summary>把家族名解析为可执行文件路径（找不到返回 null）。</summary>
        private static string FindLddec()
        {
            var explicitPath = Environment.GetEnvironmentVariable("WM_LDDEC_EXE");
            var appDir = AppDomain.CurrentDomain.BaseDirectory;
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(explicitPath))
            {
                candidates.Add(explicitPath);
                candidates.Add(Path.Combine(explicitPath, "dec.exe"));
            }
            foreach (var sub in new[] { "LDDec", Path.Combine("tools", "LDDec"), string.Empty, Path.Combine("tools", "lddec") })
                candidates.Add(Path.Combine(appDir, sub, "dec.exe"));

            foreach (var candidate in candidates)
            {
                try
                {
                    if (File.Exists(candidate) && Path.GetExtension(candidate).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                        return candidate;
                }
                catch
                {
                    // 路径非法就跳过
                }
            }
            return null;
        }

        private static string Quote(string value) => "\"" + value + "\"";

        private static (bool ok, string error) RunProcess(string fileName, string arguments, double timeoutSec)
        {
            try
            {
                var psi = new ProcessStartInfo(fileName, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                using (var process = Process.Start(psi))
                {
                    if (process == null) return (false, "无法启动 " + Path.GetFileName(fileName));
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    var ms = (int)Math.Max(1000, timeoutSec * 1000);
                    if (!process.WaitForExit(ms))
                    {
                        // Kill 之后要等进程真正退出，否则 using 只是放开了句柄，子进程可能还活着
                        try { process.Kill(); process.WaitForExit(2000); } catch { /* 已经自己退了 */ }
                        return (false, "超时（超过 " + timeoutSec.ToString("F0") + " 秒）");
                    }
                    var err = (stderr.Result ?? string.Empty).Trim();
                    var output = (stdout.Result ?? string.Empty).Trim();
                    if (process.ExitCode != 0)
                        return (false, "退出码 " + process.ExitCode +
                                       (err.Length > 0 ? "：" + Tail(err) : string.Empty));
                    return (true, null);
                }
            }
            catch (Exception ex)
            {
                return (false, ex.GetType().Name + "：" + ex.Message);
            }
        }

        private static string Tail(string text, int limit = 200)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= limit) return text;
            return "…" + text.Substring(text.Length - limit);
        }

        /// <summary>LDDec（dec.exe）：专用于天锐绿盾；只把**副本**交给它，产物是就地覆盖。</summary>
        private static (bool ok, string error) DecryptWithLddec(string src, string dst, double timeoutSec)
        {
            var exe = FindLddec();
            if (exe == null) return (false, "未找到 dec.exe");
            var workDir = Path.Combine(Path.GetTempPath(), "wm-lddec-" + Guid.NewGuid().ToString("N").Substring(0, 12));
            Directory.CreateDirectory(workDir);
            try
            {
                var copy = Path.Combine(workDir, Path.GetFileName(src));
                File.Copy(src, copy, true);
                var result = RunProcess(exe, Quote(copy), timeoutSec);
                if (!result.ok) return result;

                // 两种版本产出的名字不一样：cmd 版是 <file>_dec，TCP 版是 <file>.dec_
                var candidates = new[]
                {
                    copy + "_dec", copy + ".dec_", Path.Combine(workDir, Path.GetFileName(src) + "_dec"),
                };
                var produced = candidates.FirstOrDefault(File.Exists);
                if (produced == null) return (false, "解密器未产出文件");
                File.Copy(produced, dst, true);
                return (true, null);
            }
            catch (Exception ex)
            {
                return (false, ex.GetType().Name + "：" + ex.Message);
            }
            finally
            {
                try { Directory.Delete(workDir, true); } catch { /* 清理失败不影响结果 */ }
            }
        }

        /// <summary>cmd 读取：与 LDDec 的 WinDec 版同一机制（cmd /c type）。</summary>
        private static (bool ok, string error) DecryptWithCmd(string src, string dst, double timeoutSec)
        {
            var cmd = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
            return RunProcess(cmd, "/c type " + Quote(src) + " > " + Quote(dst), timeoutSec);
        }

        /// <summary>PowerShell 读取：不受中文路径影响。</summary>
        private static (bool ok, string error) DecryptWithPowershell(string src, string dst, double timeoutSec)
        {
            var script = "[IO.File]::WriteAllBytes(" + PsString(dst) + ", [IO.File]::ReadAllBytes(" +
                         PsString(src) + "))";
            return RunProcess("powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command " + Quote(script), timeoutSec);
        }

        private static string PsString(string value) => "'" + (value ?? string.Empty).Replace("'", "''") + "'";

        private static List<DecryptChannel> BuildChain()
        {
            var channels = new List<DecryptChannel>();
            var template = Environment.GetEnvironmentVariable("WM_DLP_DECRYPT_CMD");
            if (!string.IsNullOrWhiteSpace(template))
            {
                // 填了自定义命令模板就**只**用这一条（{src} / {dst} 由调用方替换）
                channels.Add(new DecryptChannel
                {
                    Name = "自定义命令",
                    Decrypt = (src, dst, timeout) =>
                    {
                        var command = template.Replace("{src}", Quote(src)).Replace("{dst}", Quote(dst));
                        var space = command.IndexOf(' ');
                        if (space <= 0) return (false, "命令模板缺少可执行文件");
                        var exe = command.Substring(0, space).Trim();
                        var args = command.Substring(space + 1).Trim();
                        return RunProcess(exe, args, timeout);
                    },
                });
                return channels;
            }

            channels.Add(new DecryptChannel { Name = "LDDec", Decrypt = DecryptWithLddec });
            channels.Add(new DecryptChannel { Name = "cmd 读取", Decrypt = DecryptWithCmd });
            channels.Add(new DecryptChannel { Name = "PowerShell 读取", Decrypt = DecryptWithPowershell });
            return channels;
        }

        /// <summary>当前可用的解密通道清单（状态栏 / 日志用）。</summary>
        public static string DescribeChannels()
        {
            if (!Enabled()) return "已停用";
            var names = BuildChain().Select(c => c.Name).ToList();
            if (names.Count > 0 && names[0] == "LDDec" && FindLddec() == null) names[0] = "LDDec（未找到 dec.exe）";
            return string.Join("、", names);
        }

        public static bool AnyChannelAvailable()
        {
            if (!Enabled()) return false;
            var chain = BuildChain();
            if (chain.Count == 0) return false;
            if (chain[0].Name == "LDDec") return FindLddec() != null || chain.Count > 1;
            return true;
        }

        // ------------------------------------------------------------------
        // 对外入口
        // ------------------------------------------------------------------

        /// <summary>
        /// 探测并（必要时）解密一个文件。**绝不抛异常**：所有失败都通过返回值表达。
        /// </summary>
        public static DlpResolution Resolve(string path)
        {
            var resolution = new DlpResolution { Path = path, ReadPath = path, State = DlpState.Plain };
            try
            {
                if (!Enabled() || !IsEncrypted(path))
                    return resolution;

                // 命中魔数但原路径读得开：按原样继续（白名单已生效 / 魔数误判）
                if (ProbeReadable(path))
                {
                    resolution.State = DlpState.Direct;
                    return resolution;
                }

                var chain = BuildChain();
                if (chain.Count == 0)
                {
                    resolution.State = DlpState.Failed;
                    resolution.Path = null;
                    resolution.Message = "受加密保护，当前环境无法解密（本机没有可用的解密组件）";
                    return resolution;
                }

                var size = new FileInfo(path).Length;
                lock (Gate)
                {
                    var limit = MaxPlainBytes();
                    if (limit > 0 && _plainBytes + size > limit)
                    {
                        resolution.State = DlpState.Failed;
                        resolution.Path = null;
                        resolution.Message = "本次解密的总明文量已超上限，请分批添加文件";
                        return resolution;
                    }
                }

                // 用 Stopwatch 而不是 Environment.TickCount：后者是 int，约 24.9 天回绕，
                // 回绕点附近算出来的 deadline 会把「总预算」判成已超时或永不到期。
                var watch = Stopwatch.StartNew();
                var budget = Budget();
                var plainPath = NewPlaintextPath(path);
                var errors = new List<string>();

                foreach (var channel in chain)
                {
                    if (budget > 0 && watch.Elapsed.TotalSeconds >= budget)
                    {
                        errors.Add("总预算超时");
                        break;
                    }
                    var remaining = budget > 0
                        ? Math.Max(1.0, budget - watch.Elapsed.TotalSeconds)
                        : double.MaxValue;
                    var channelTimeout = Math.Min(Timeout(), remaining);
                    if (channel.Name == "LDDec") channelTimeout = Math.Min(LddecTimeout, remaining);

                    string error;
                    if (channel.Decrypt != null)
                    {
                        var result = channel.Decrypt(path, plainPath, channelTimeout);
                        error = result.ok ? null : result.error;
                    }
                    else
                    {
                        error = "通道未实现";
                    }

                    if (error == null)
                    {
                        error = VerifyPlaintext(plainPath);
                        if (error == null)
                        {
                            resolution.State = DlpState.Decrypted;
                            resolution.ReadPath = plainPath;
                            lock (Gate) _plainBytes += new FileInfo(plainPath).Length;
                            Log.Info("[dlp] 解密成功（" + channel.Name + "）：" + Path.GetFileName(path));
                            return resolution;
                        }
                    }

                    errors.Add(channel.Name + "：" + error);
                    try { if (File.Exists(plainPath)) File.Delete(plainPath); } catch { /* 下一通道会覆盖 */ }
                }

                Release(plainPath);
                resolution.State = DlpState.Failed;
                resolution.Path = null;
                resolution.Message = "受加密保护，当前环境无法解密（" +
                                     string.Join("；", errors.Take(3)) + "）";
                Log.Warn("[dlp] 解密失败：" + Path.GetFileName(path) + " -> " + resolution.Message);
                return resolution;
            }
            catch (Exception ex)
            {
                resolution.State = DlpState.Failed;
                resolution.Path = null;
                resolution.Message = "检查失败：" + ex.GetType().Name + "：" + ex.Message;
                return resolution;
            }
        }
    }
}
