# v1.0.2 — BigTIFF 防护、依赖目录加固与无头 UI 自检

发布日期：2026-12-11 · 目标框架：.NET Framework 4.8 · 平台：Windows x64
仓库：https://github.com/Sword6988/watermark-tool-wpf · 许可：MIT

## 版本号

**v1.0.2**（程序集 1.0.2.0，唯一真源 `Directory.Build.props`）。
仍是 C# / WPF / .NET Framework 4.8，**没有升框架**；渲染、平铺、参数语义、PDF `/Rotate`
补偿、「绝不覆盖」与全部界面交互零改动。主交付物仍是**单个 exe**，零旁挂文件。

## 下载与运行

下载 `WatermarkTool-v1.0.2-win-x64.exe`（约 17.7 MB），拷到任意 Windows 电脑双击即可。

- **零旁挂文件**：不需要任何 dll、`.config`、`_internal` 目录
- **不需要安装运行时**：.NET Framework 4.8 是 Windows 10 1903+ / Windows 11 / Server 2022+ 的内置组件
- Win7 SP1 / 8.1 / 老 Server 自行装 4.8 后同样可跑
- 仅 **x64**（pdfium 原生库限制）

自检命令：`WatermarkTool.exe --selftest`（12 项）。从 v1.0.1 升级无需迁移任何数据，
直接替换 exe 即可；`%TEMP%\Costura\` 下旧版本的缓存目录可手动删除。

## 主要变更

### 1. 修掉一条真实的本地 DoS 通道（BigTIFF）

`ImageSharp 2.1.11` 的 BigTIFF 解码器按 64 位读取 IFD 条目数，条目数据被截断时
既不推进流也不退出循环（`GHSA-wmxv-xphr-5c9g` / `CVE-2026-106116`，中危）。
实测把 **24 字节**的畸形 BigTIFF 喂给 `Image.Load`，8 秒内不返回（`timeout` 杀掉，exit=124）。
本工具的 `ImageIO.Load` 直接走 `Image.Load<Rgba32>(path)`，打开这样的文件会让批处理线程空转；
解码发生在重试循环内部，**取消令牌插不进去**，界面表现为卡死。

修复：`ImageIO.IsBigTiff()` 读前 4 字节按魔数判断（`II+\0` / `MM\0+`），`ImageIO.Load` 在解码前
抛 `NotSupportedException` 并提示另存为普通 TIFF / PNG；`DlpLayer.ProbeReadable` 同步加挡，
避免 DLP 探测阶段把同一个文件喂进解码器。经典 TIFF（`II*\0` / `MM\0*`）不受影响。

代价：**不再支持 BigTIFF 输入**。扫描仪 / 相机 / 系统打印基本不产出该格式（单文件 < 4 GB 的
经典 TIFF 足够覆盖），已写入 README §八第 12 条。

net48 无法升级到修复版：公告的修复版 `3.2.0` / `4.1.2` 不提供 net48 可用的程序集
（已实测：引用 3.2.0 的 net48 项目编译期找不到 `SixLabors` 命名空间）。同批 2026 年公告的
其余三条逐条核对代码后确认**触发路径不可达**：`CVE-2026-106113`（直方图均衡越界写，
全仓无该 API 调用）、`CVE-2026-106110`（TIFF CCITT T4 编码越界，输出恒为新建 `Rgba32` 图 +
默认 `TiffEncoder`）、`CVE-2026-106114`（ICC CLUT 超大分配，需访问 `IccProfile.Entries`，
本项目只透传 profile 对象）。README §一 原文「这些公告的触发路径都不可达」已按实测订正。

### 2. 依赖释放目录权限收敛

Costura 把依赖释放到 `%TEMP%\Costura\<内容哈希>\` 并跨启动复用，目录 ACL 继承 `%TEMP%`。
默认 `%TEMP%` 在 `%LOCALAPPDATA%` 下、只有当前用户 / SYSTEM / Administrators 可写，
本身没问题；但 **TEMP 被 GPO 改到共享可写目录** 时（部分企业的 `C:\Temp`、终端服务器共用账号），
别的账户就能替换下次要加载的 dll。

新增 `Services/TempDirGuard.cs`，启动时：断开继承并清掉遗留的显式 Allow 规则（保留 Deny），
把 Costura 根目录及已存在的哈希子目录重建为「当前用户 + SYSTEM + Administrators」三条
FullControl；`TEMP` 不在 `%LOCALAPPDATA%` 下时写 WARN 日志（配置异常要可见）。
父目录收紧后，以后新建的版本目录自动继承这套 ACL。逐个目录 try，失败只 WARN，
**绝不阻塞启动**。

局限：同账号多人共用 / 管理员攻击者前提下，攻击者能改 exe 本身，这层防护无意义 ——
那种场景要靠 Authenticode 签名 + WDAC / AppLocker 白名单。原版 PyInstaller 也是解压到
`%TEMP%\_MEI*`，同一暴露面，不是 C# 版引入的回归。

### 3. 界面自检进 CI（`--headless`）

原 `--uitest` / `--uishot` 的断言全在 ViewModel 级（预览帧哈希、`IsLoading` / `IsReady`、
`PrimaryButtonText`），窗口只用于承载布局与快照，桌面依赖是附带的。新增 `--headless`：
不创建 HWND，按 1120×740 跑 `Measure` / `Arrange` / `UpdateLayout`，快照改渲染内容根
（直接渲染未 Show 的 Window 只会得到空图），`--uishot` 滚动后补一次 `UpdateLayout`。

CI 增加 `UI test (headless)` 步骤并上传 `ui-headless` artifact（报告 + 4 张快照）。
**第一次真实 runner 运行暴露了测试基础设施缺陷**：`pwsh` 的 `&` 不等待 WinExe 退出，
`$LASTEXITCODE` 为 `$null` 被误判成失败；已统一改用 `Start-Process -Wait -PassThru` 取真实
退出码。真窗口版仍保留为发版前的本地门禁，两者覆盖互补 —— 无头版覆盖不到窗口 chrome、
DPI 感知、合成器与真实命中测试。

### 4. 封版审计订正

推送前对 `v1.0.1..HEAD` 全部 19 个变更文件复核，结论无 P0 / P1；修复 3 项 P2 文档矛盾
（README §九 的旧「CI 不跑」表述、CI 流程链漏项、`RELEASE_NOTES.md` 未标历史存档）
与 1 项 P3（`TempDirGuard` 注释夸大断开继承的效果）。详见 `docs/AUDIT-2026-12-10.md` 补记三。

## 验证结果

| 项 | 结果 |
|---|---|
| `dotnet restore --locked-mode` | PASS |
| Release 构建 | **0 error / 0 warning** |
| XAML 资源键校验 | 67 引用 / 99 定义，0 缺失 |
| `SmokeTest.exe` / `--selftest` / `VerifyOneFile` | **12/12 PASS**，三处一致 |
| 单文件空目录验收 | 旁挂文件 0、发布目录 config 0、`[ONEFILE] PASS` |
| 单文件 `--uitest --headless` | PNG + 3 页 PDF 双 PASS |
| 单文件 `--uitest`（真窗口） | 3 页 PDF PASS |
| `--uishot --headless` | 3 张快照导出，与真窗口版一致 |
| ACL 实测 | `AreAccessRulesProtected=True`，ACE 恰为 3 条 |
| CI（`windows-latest` + .NET 10 SDK） | 全步骤 success |
| `error.log` | 无新增 |

第 12 项 `bigtiff-reject` 自检：造 24 字节畸形 BigTIFF，断言魔数识别、
`NotSupportedException`、拒绝耗时 < 3 s（实测 0 ms），**并反向断言普通 TIFF 仍可读** ——
防止魔数嗅探写宽了误杀正常文件。`VerifyOneFile.ps1` 的 `[OK]` 下限 11 → 12、必需键增加
`bigtiff-reject`，删减自检项无法再蒙混报 PASS。

## 已知限制与残留风险

- ImageSharp 2.1.11 的 `NU1902` / `NU1903` 在 net48 无修复版；四条公告的可达性已逐条核实，
  唯一可达的一条已按魔数拒绝。若安全基线要求连「库层漏洞代码存在」都不接受，
  唯一办法是迁到 .NET 6/8+ 并升级 ImageSharp —— 那就不再是 `.NET Framework 4.8` 重写了。
- **不支持 BigTIFF**（见上）。
- Costura 缓存每个 exe 版本约 19 MB，旧版本不自动清理，可在 `%TEMP%\Costura\` 手动删除。
- 真窗口版 `--uitest` / `--uishot` 仍只在发版前本地跑，CI 覆盖不到窗口 chrome / DPI / 命中测试。
- 同账号共用 / 管理员攻击者不在 `TempDirGuard` 防护范围。
- `PlatformTarget=x64`，ARM64 Windows 依赖 x64 模拟；Win7 / 8.1 需自装 4.8。

完整变更见 [CHANGELOG.md](https://github.com/Sword6988/watermark-tool-wpf/blob/main/CHANGELOG.md)，
审计结论见 [docs/AUDIT-2026-12-10.md](https://github.com/Sword6988/watermark-tool-wpf/blob/main/docs/AUDIT-2026-12-10.md)。
