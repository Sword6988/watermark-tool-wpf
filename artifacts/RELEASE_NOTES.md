# v1.0.1 — 单文件 exe 版

> **历史存档**：这是 v1.0.1 Release 当时的发布说明，正文按当时事实保留，不随后续版本更新。
> 当前版本、完整变更与验证结果见 `CHANGELOG.md`；v1.0.2 的发布说明随该版本 Release 单独发布。

发布日期：2026-12-10 · 目标框架：.NET Framework 4.8 · 平台：Windows x64
仓库：https://github.com/Sword6988/watermark-tool-wpf · 许可：MIT

## 版本号

**v1.0.1**（程序集 1.0.1.0，唯一真源 `Directory.Build.props`）。
主交付物从目录版 zip 改为**单个 exe**，对齐原 Python 版「对外只发单文件」的契约。
仍是 C# / WPF / .NET Framework 4.8，没有升框架；渲染、平铺、参数语义、
PDF `/Rotate` 补偿、「绝不覆盖」与全部界面交互零改动。

## 下载与运行

下载 `WatermarkTool-v1.0.1-win-x64.exe`（约 17.7 MB），拷到任意 Windows 电脑双击即可。

- **零旁挂文件**：不需要任何 dll、`.config`、`_internal` 目录
- **不需要安装运行时**：.NET Framework 4.8 是 Windows 10 1903+ / Windows 11 / Server 2022+ 的内置组件
- Win7 SP1 / 8.1 / 老 Server 自行装 4.8 后同样可跑
- 仅 **x64**（pdfium 原生库限制）

自检命令：`WatermarkTool.exe --selftest`（11 项）。

## 主要变更

- `Costura.Fody 6.0.0` + `Fody 6.8.2` 把 11 个托管程序集织进 exe；`pdfium.dll` 以
  `costura_win_x64.` 逻辑名嵌入并在启动时 preload。
- **发布包不含任何 `.config`**：4.8 是 CLR v4 就地更新，无 config 正常运行，且
  bindingRedirect 会与织入后的资源解析冲突。MSBuild 仍可能在 `bin` 输出目录生成最小
  `exe.config`，它不参与分发，`tools/Package.ps1` 打包前清理。
- `FodyWeavers.xml` 开 `CreateTemporaryAssemblies="true"`：PdfiumViewer 靠
  `Assembly.Location` 定位原生库，纯内存加载时该值为空会导致 PDF 链路抛
  `TypeInitializationException`。配置内已写明 Why，防止被误改。
- `tools/Package.ps1` 改出单文件 exe，版本号直接读 `Directory.Build.props`；
  新增 `tools/VerifyOneFile.ps1`（空目录自检 + 旁挂文件 / config / 自检项数断言）并接入 CI。
- 程序集版本统一到 1.0.1 / 1.0.1.0。

依赖按内容哈希释放到 `%TEMP%\Costura\<hash>\` 并**跨启动复用**，不每次解压
（跑一次自检后程序集时间戳不变，已实测）。**未做纯启动专项测量**：现有数据是
`--selftest` 端到端耗时（单文件 2.12 / 2.13 / 2.16 秒，目录版 2.17 / 2.16 / 2.06 秒），
其中含渲染，只能说**未观察到可感知差异**。

## 修复内容

- **PDF 打开失败误报**：`MediaDocument` 原来把任何 `PdfDocument.Load` 异常都映射成「该 PDF
  设有打开口令」。单文件 spike 中 pdfium 初始化失败被误报成密码问题。现按异常类型与消息
  关键词区分，环境 / 文件层失败原样上抛真实原因；新增第 10 项 `pdf-open-error` 护栏。
- **口令正向护栏**：新增第 11 项 `pdf-password`，生成真打开口令 / 仅所有者口令两个加密 PDF，
  断言前者友好拒绝、后者可正常打开，且产物确实带 `/Encrypt`，防止判定分支静默退化。
- **审计漏项补记**：v1.0.0 的「构建与发布流程」审计未把「交付形态与原版不对等」列为发现项，
  已在 `docs/AUDIT-2026-12-10.md` 文末补记并定级 P2。
- 目录版 zip 里路径用反斜杠（`x64\pdfium.dll`）在 Linux 解压会生成带反斜杠的文件名；
  该 zip 自本版起退出主交付流程。

## 封版前审计修复（同日补记，交付物已同步重建）

最终交付前的独立审计发现 4 项 P2 / 9 项 P3，全部修复，渲染与交互零改动：
口令正向护栏（P2-1）、config 产物卫生与文档措辞（P2-2）、`Package.ps1` 版本号单一真源
（P2-3）、启动开销措辞降级（P2-4）；P3 含 `FodyWeavers.xml` Why 注释、自检注释编号对齐、
Costura 缓存体积修正（每版本约 19 MB、旧版本不自动清理、实测累计 38 MB）、
`VerifyOneFile.ps1` 自检项数下限与 `[FAIL]` 计数断言、`git fetch --tags`、
`RELEASE_NOTES.md` 纳入版本控制、`IsPasswordRelated` 增加 `InnerException` 递归检查、
commit 后重建使 `InformationalVersion` 带正确 hash。

## 验证结果（最终发布物）

| 项 | 结果 |
|---|---|
| `dotnet restore --locked-mode` | PASS |
| `dotnet build WatermarkTool.sln -c Release` | 0 error / 0 warning |
| XAML 资源键校验 | 67 引用 / 99 定义，0 缺失 |
| `SmokeTest.exe` / `--selftest` | **11/11 PASS**（含 `pdf-password`） |
| `tools/VerifyOneFile.ps1` | PASS：空目录旁挂文件 0、发布目录 config 0、`[OK]` 项数 ≥11 |
| `--uitest` | 目录版与**单文件版**各跑 PNG + 3 页 PDF，四轮 PASS |
| `--uishot` | 4 张快照核对正常 |
| 全新 TEMP 冷启动（无缓存、无 config） | 11/11 全绿，首次释放 19.4 MB |
| 加密 PDF 三场景独立探针 | 真口令友好拒绝 / 仅所有者口令正常打开 / 损坏文件原样上抛 |
| GitHub Actions | success |
| 暂存残留 / 异常日志 | staging 0 条；修复后无新增异常日志 |

## 已知残留风险（如实列出）

- `%TEMP%\Costura\<hash>\` 每个 exe 版本常驻约 19 MB 依赖缓存，**旧版本目录不会自动清理**
  （本机两个版本累计实测 38 MB），可手动删除，下次启动自动重建；企业 DLP / 杀软可能扫描
  该目录，冷启动偶尔会多花一点时间。启动开销尚无纯启动专项测量。
- `SixLabors.ImageSharp 2.1.11` 的 NU1902 / NU1903 在 net48 上无可用修复版
  （3.2.0 / 4.1.2 不提供 net48 程序集），本工具不调用相关触发路径；
  残留风险限于处理特制 TIFF 输入时的理论拒绝服务。详见 README 第一节。

完整对照见 [docs/功能对应关系.md](https://github.com/Sword6988/watermark-tool-wpf/blob/main/docs/功能对应关系.md)，
变更记录见 [CHANGELOG.md](https://github.com/Sword6988/watermark-tool-wpf/blob/main/CHANGELOG.md)。
