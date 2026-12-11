using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using WatermarkTool.Core.Logging;

namespace WatermarkTool.App.Services
{
    /// <summary>
    /// 依赖释放目录（<c>%TEMP%\Costura\&lt;内容哈希&gt;\</c>）的可见性与权限收敛。
    ///
    /// Costura 把托管 dll 与 <c>pdfium.dll</c> 释放到那里并跨启动复用，目录 ACL 继承 <c>%TEMP%</c>。
    /// 默认 <c>%TEMP%</c> 是 <c>%LOCALAPPDATA%\Temp</c>，只有当前用户 / SYSTEM / Administrators
    /// 有写权限，本身没问题；但 **TEMP 被 GPO 改到共享可写目录** 时（部分企业的 <c>C:\Temp</c>、
    /// 终端服务器共用账号），别的账户就能替换下次要加载的 dll。
    ///
    /// 这里只做两件不阻塞启动的事：
    /// 1) 认出「TEMP 不在 %LOCALAPPDATA% 下」并写 WARN 日志 —— 配置问题要可见，不能静默；
    /// 2) 把 <c>%TEMP%\Costura</c> 及已存在的哈希子目录收紧为「当前用户 + SYSTEM +
    ///    Administrators」，并**断开继承**。父目录收紧后，Costura 以后新建的版本目录会继承这套
    ///    ACL，等于把后续版本的暴露面一起关掉（已存在的子目录单独再收紧一次）。
    ///
    /// 局限：同账号多人共用 / 管理员攻击者前提下，攻击者能改 exe 本身，这层防护无意义 ——
    /// 那种场景要靠 exe 的 Authenticode 签名 + WDAC / AppLocker 白名单。
    /// </summary>
    public static class TempDirGuard
    {
        public static void Run()
        {
            try
            {
                ReportIfTempShared();
                var root = Path.Combine(Path.GetTempPath(), "Costura");
                Harden(root, true);
                if (!Directory.Exists(root)) return;
                foreach (var dir in Directory.GetDirectories(root))
                {
                    // 只收紧 Costura 自己的哈希目录，别的什么都不碰。
                    // 逐个 try：某个目录被别的账户占用（拿不到 WRITE_DAC）不该阻断其余目录。
                    try { Harden(dir, false); }
                    catch (Exception ex) { Log.Warn("[temp] 跳过 " + Path.GetFileName(dir) + "：" + ex.Message); }
                }
            }
            catch (Exception ex)
            {
                // 收不紧只是回到原状态，绝不能因此启动失败
                Log.Warn("[temp] 收紧依赖目录权限失败（不影响运行）：" + ex.Message);
            }
        }

        private static void ReportIfTempShared()
        {
            var temp = Path.GetTempPath();
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(localAppData)) return;
            if (temp.TrimEnd('\\').StartsWith(localAppData.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;

            Log.Warn("[temp] TEMP 不在 %LOCALAPPDATA% 下（" + temp +
                     "）：若该目录对其他账户可写，释放的依赖存在被替换的风险；已尝试收紧 ACL，" +
                     "治理层面建议用签名 + WDAC/AppLocker 固定可执行文件");
        }

        private static void Harden(string dir, bool createIfMissing)
        {
            if (!Directory.Exists(dir))
            {
                if (!createIfMissing) return;
                Directory.CreateDirectory(dir);
            }

            var info = new DirectoryInfo(dir);
            var security = info.GetAccessControl();
            // 断开继承并丢掉继承来的规则：共享 TEMP 上「Everyone 可写」这类继承 ACE 就此失效。
            // 但显式 ACE 不会被这一步移除（别人预先建好目录并显式授权时仍会留下），
            // 所以把遗留的 Allow 规则也清干净再重建白名单。Deny 保留：显式 Deny 优先于
            // Allow，删掉它反而会放大权限。
            security.SetAccessRuleProtection(true, false);
            var allowRules = new List<FileSystemAccessRule>();
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, false, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Allow) allowRules.Add(rule);
            }
            foreach (var rule in allowRules) security.RemoveAccessRuleSpecific(rule);

            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            AddFullControl(security, WindowsIdentity.GetCurrent().User, inherit);
            AddFullControl(security, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), inherit);
            AddFullControl(security, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), inherit);

            info.SetAccessControl(security);
        }

        private static void AddFullControl(DirectorySecurity security, IdentityReference sid, InheritanceFlags inherit)
        {
            if (sid == null) return;
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                inherit, PropagationFlags.None, AccessControlType.Allow));
        }
    }
}
