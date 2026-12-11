# CHANGELOG

## v1.0.3 — 2026-12-11

**修掉 `/Rotate` 页预览内容侧躺（二次旋转）。** 只动预览栅格化入口，未改框架、渲染算法、
写出端与交互契约。

### 修复内容

- 用户用一份 `MediaBox 602×848` + `/Rotate 90` 的营业执照 PDF 反馈预览异常：整页内容侧躺、
  文字竖排，水印网格与内容对不上。
- 根因：`MediaDocument.PageImage` 认为「pdfium 的 `Render` **不会**自动应用 `/Rotate`，
  必须由调用方传 rotate」，于是按 `PageRotation()` 再传一次 `PdfRotation.Rotate90`。
  实测 pdfium 的 `PageSizes` 对该 PDF 已返回 **848×602**（视觉尺寸），
  `FPDF_RenderPageBitmap` 的 rotation 参数是**额外**旋转 —— 页面自带的 `/Rotate` 已经被应用，
  再传一次就是二次旋转。`/Rotate 270` 同理。
- 修法：`PageImage` 的 rotation 固定 `PdfRotation.Rotate0`，删掉不再使用的 `ToPdfRotation`；
  `ReadPageGeometry` / `PageImage` 的注释按实测订正。MediaBox 与 `/Rotate` 仍保留给
  `PdfWatermarkWriter` 做坐标 / 角度补偿，写出端本来就没走 `PageImage`，**最终产物未受影响**。
- 影响范围：`PreviewRenderer`（界面预览）与自检里用 `MediaDocument` 读回 PDF 的三项断言；
  `BatchRunner` 的 `PageImage` 只在非 PDF 分支调用。

### 自检补漏

- 原 `pdf-rotate90` / `pdf-rotate270` 只断言「加水印版四角都有墨迹」，水印平铺四角必然有墨迹，
  **测不出内容方向**，所以这个 bug 一直被 12/12 绿灯掩盖。
- 现在旋转页生成时在左上角画一个 60×60 实心标记（文字移到正中避免污染四角），并读
  **未加水印的原始页**断言标记落在唯一预期角：`/Rotate 90` → 右上、`/Rotate 270` → 左下，
  其余三角墨迹必须为 0。项数仍是 12，`VerifyOneFile` 无需改动。
- 角度方向由独立探针实测确认（`PageSizes=842×595`；`Rotate0` 时左上角标记落在右上/左下，
  `Rotate90` 会跑到右下）。

### 验证

- 修复后用同一份营业执照的解密明文跑 `PreviewRenderer`：内容正向横版、`营业执照`横排、
  红色印章居上、二维码右上，红色「机密文件」30° 平铺铺满整页且未溢出。
- 端到端再跑 `PdfWatermarkWriter.Write` 输出水印版并用 pdfium 渲染：视觉尺寸 848×602，
  内容方向与水印角度均与预览一致。
- Release 构建 0 error / 0 warning；`SmokeTest` / `--selftest` / `VerifyOneFile` 三处 12/12；
  其中 `pdf-rotate90` 标记角=1（0.1175）、`pdf-rotate270` 标记角=2（0.1199），其余三角均为 0。

### DLP 明文生命周期补全（同版本追加）

- `ReleaseAll()` 挂在 `AppDomain.ProcessExit` 上，被强杀 / 崩溃时不会执行 —— 实测加载加密
  PDF 后 `taskkill /F`，`%TEMP%\wm-dlp-*` 带着 8.76 MB 明文留在盘上。这是「明文只落受控目录、
  用完立即删除」铁律的缺口，原版 Python 同样存在。
- 修法：每个明文目录创建时放一个 `.owner.lock`，由创建进程以 `FileShare.None` 独占持有；
  进程一死内核自动放锁。应用启动时 `DlpLayer.CleanupOrphanPlaintexts()` 扫描 `wm-dlp-*`，
  严格匹配 `wm-dlp-[0-9a-f]{12}` 命名，能独占打开锁文件的即孤儿、直接删，打不开说明
  另一实例在用、跳过。没有锁文件的旧版残留按最后写入时间 > 30 分钟才清，避免误伤。
  `Release()` / `ReleaseAll()` 先放锁再删目录（Windows 上独占句柄未关会导致删除失败）。
- 自检新增第 13 项 `dlp-orphan`：造孤儿 / 独占锁活跃目录 / 新旧两种无锁目录，断言只删
  孤儿与过期旧目录。`VerifyOneFile` 下限 12 → 13、必需键加 `dlp-orphan`。
- 真实强杀回归：`taskkill /F` 后残留目录与锁释放状态可复现；重启程序日志出现
  `清理遗留明文目录：wm-dlp-3d41a51ab806` 与 `已清理 1 个遗留明文目录`，目录随即消失。

## v1.0.2 — 2026-12-10

**修掉一条真实的本地 DoS 通道：BigTIFF 输入会让解码线程永不返回。** 未改框架、未改渲染与交互。

### 修复内容

- `CVE-2026-106116`（`GHSA-wmxv-xphr-5c9g`，中危）：ImageSharp 2.1.11 的 BigTIFF 解码器
  按 64 位读取 IFD 条目数，条目数据被截断时既不推进流也不退出循环。实测把 **24 字节**的
  畸形 BigTIFF 喂给 `Image.Load`，8 秒内不返回（进程被 `timeout` 杀掉，exit=124）。
  本项目 `ImageIO.Load` 直接走 `Image.Load<Rgba32>(path)`，用户打开这样的文件就会让批处理线程
  空转；解码在重试循环内部，**取消令牌插不进去**，界面表现为卡死。
  同一批 2026 年公告的其余三条（`CVE-2026-106113` 直方图均衡越界写、`CVE-2026-106110`
  TIFF CCITT T4 编码越界、`CVE-2026-106114` ICC CLUT 超大分配）逐条核对代码后确认不可达，
  依据见 README §一。
- 修法：`ImageIO.IsBigTiff()` 读前 4 字节按魔数判断（`II+\0` / `MM\0+`），`ImageIO.Load` 在
  解码前直接抛 `NotSupportedException` 并提示另存为普通 TIFF / PNG；`DlpLayer.ProbeReadable`
  同步加挡，避免 DLP 探测阶段把同一个文件喂进解码器。经典 TIFF（`II*\0` / `MM\0*`）不受影响。
  代价是**不再支持 BigTIFF 输入**，已写入 README §八第 12 条。

### 加固与可测性

- **依赖释放目录权限收敛**：`TempDirGuard` 在启动时把 `%TEMP%\Costura` 及已存在的哈希子目录
  ACL 收紧为「当前用户 + SYSTEM + Administrators」并断开继承，之后新建的版本目录自动继承；
  `TEMP` 不在 `%LOCALAPPDATA%` 下时记 WARN（配置异常要可见）。失败只 WARN，不阻塞启动。
  默认 `%TEMP%` 本就只有当前用户可写，这层补的是「TEMP 被 GPO 改到共享目录」的漏；
  同账号共用 / 管理员攻击者不在此范围，那要靠签名 + WDAC/AppLocker。
- **界面自检支持无头模式**：`--uitest --headless` / `--uishot --headless` 不创建 HWND，
  按 1120×740 跑 Measure / Arrange / UpdateLayout，快照改渲染内容根（`RenderTargetBitmap`
  渲染未 Show 的 Window 只会得到空图）。原实现里所有断言都是 VM 级的（预览帧哈希、
  `IsLoading` / `IsReady`、`PrimaryButtonText`），桌面依赖是附带而非必需。
  CI 增加 `UI test (headless)` 步骤并上传 `ui-headless` artifact；真窗口版本仍是发版前的本地门禁。
  CI 首次运行暴露一个 CI 侧问题：`pwsh` 的 `&` 不等待 WinExe 退出，`$LASTEXITCODE` 为 `$null`
  被误判成失败（exe 其实在后台跑完全绿）；已统一改用 `Start-Process -Wait -PassThru` 取真实退出码。

### 自检与验收

- 新增第 12 项 `bigtiff-reject`：写一个 24 字节 BigTIFF，断言魔数识别、`NotSupportedException`、
  拒绝耗时 < 3 s（实测 0 ms），并反向断言普通 TIFF 仍可读 —— 防止魔数嗅探写宽了误杀正常文件。
- `VerifyOneFile.ps1` 的 `[OK]` 项数下限 11 → 12，必需键增加 `[OK] bigtiff-reject`。
- `SmokeTest.exe` / `--selftest` 12/12 PASS，Release 构建 0 warning / 0 error。
- 无头 UI 自检：`--uitest --headless`（PNG + 3 页 PDF）与 `--uishot --headless` 均 PASS，
  快照人工核对与真窗口版一致（红底「取消处理」、单按钮、参数冻结、水印预览正常）。

### 文档订正

- README §一 原文写「这些公告的触发路径都不可达」，对 `CVE-2026-106116` 是错的：该条可通过
  普通 `Image.Load` 触发。已按实测结果改写为「三条不可达 + 一条可达但已按魔数拒绝」，并补上
  触发条件、实测数据与代价说明。
- 封版审计订正 README §九：删掉「`--uitest` / `--uishot` 需要桌面会话，CI 不跑」的旧表述，
  CI 流程链补上 `UI test (headless)`；`artifacts/RELEASE_NOTES.md` 顶部标注为 v1.0.1 历史存档。
- `TempDirGuard` 收紧 ACL 时额外清掉遗留的显式 Allow 规则并订正注释（断开继承只丢继承 ACE）。

## v1.0.1 — 2026-12-10

**主交付物改为单文件 exe**，对齐原 Python 版「对外只发单文件」的契约。仍是
C# / WPF / .NET Framework 4.8，未升框架、未改渲染与交互。

### 主要变更

- `Costura.Fody 6.0.0` + `Fody 6.8.2`（`PrivateAssets=all`）把 11 个托管程序集嵌进
  `WatermarkTool.exe`；`pdfium.dll` 以 `costura_win_x64.` 逻辑名嵌入并在启动时 preload。
- 关闭 `AutoGenerateBindingRedirects` / `GenerateBindingRedirectsOutputType`：**发布包不含
  任何 `.config`**；4.8 是 CLR v4 就地更新，无 config 正常运行，且避免 bindingRedirect 与资源解析冲突。
  注意 MSBuild 仍会在 `bin` 输出目录生成最小的 `exe.config`，不参与分发，由 `Package.ps1` 打包前清理。
- `FodyWeavers.xml` 开 `CreateTemporaryAssemblies="true"`：PdfiumViewer 依赖
  `Assembly.Location` 定位原生库，纯内存加载时 `Location` 为空会抛
  `TypeInitializationException`，PDF 链路直接失败。
- `tools/Package.ps1` 改为产出 `WatermarkTool-v1.0.1-win-x64.exe`（17.7 MB），不再产出目录版 zip；
  新增 `tools/VerifyOneFile.ps1`（把 exe 单独拷进空目录跑全链路自检）并接入 CI。
- 程序集版本统一到 1.0.1 / 1.0.1.0；`packages.lock.json` 锁定新增的 Fody 依赖。

单文件 exe 拷贝到新 Windows 电脑双击即用：零旁挂文件、无需安装运行时（4.8 系统内置）。
依赖按内容哈希释放到 `%TEMP%\Costura\<hash>\` 并跨启动复用，不每次解压。

### 修复内容

- **PDF 失败误报**：`MediaDocument` 过去把任何 `PdfDocument.Load` 异常都映射成「该 PDF 设有
  打开口令」。单文件 spike 中 pdfium 初始化失败被误报成密码问题，用户完全被误导。现按异常类型
  与消息关键词区分，环境 / 文件层失败原样上抛；新增第 10 项 `pdf-open-error` 自检护栏。
- **审计漏项补记**：v1.0.0 的「构建与发布流程」审计未把「交付形态与原版不对等」列为发现项，
  见 `docs/AUDIT-2026-12-10.md` 的补记段。
- 目录版 zip 里路径用反斜杠（`x64\pdfium.dll`）在 Linux 解压会生成带反斜杠的文件名；
  该 zip 自本版起退出主交付流程，瑕疵随之下线。

### 封版前修复（同日补记，交付物已同步重建）

最终交付前又做了一轮独立审计，发现 4 项 P2 / 9 项 P3，全部在本版内修复，渲染与交互零改动：

- **P2-1 口令正向护栏缺失**：改了 `MediaDocument.IsPasswordRelated` 这条判定分支，却只有
  负向用例 `pdf-open-error`。新增第 11 项 `pdf-password`：用 PDFsharp 生成「真打开口令」
  与「仅所有者口令」两个加密 PDF，断言前者抛 `PasswordRequiredException` 且提示「打开口令」、
  后者 `PageCount=1`，并硬断言产物带 `/Encrypt`，防止用例悄悄退化。
- **P2-2 config 措辞与产物卫生**：文档写的「不再生成两个 .config」与事实不符，MSBuild 仍会在
  `bin` 生成最小 config。`Package.ps1` 打包前清理 `*.config`，`VerifyOneFile.ps1` 增加
  「发布目录无 config」断言，文档统一改为「发布包不含 config」。
- **P2-3 版本号双真源**：`Package.ps1` 硬编码 `1.0.1`，与 README 宣称的唯一真源矛盾。
  改为直接解析 `Directory.Build.props` 的 `<Version>`。
- **P2-4 启动开销措辞**：2.1 秒是 `--selftest` 端到端耗时（含渲染），支撑不了「无统计差异」
  的断言。降级为「未观察到可感知差异；未做纯启动专项测量」，保留跨启动复用的时间戳证据。
- **P3**：`FodyWeavers.xml` 补 Why 注释（防后人关掉关键织入项）；自检注释编号与项号对齐；
  Costura 缓存体积改为「每版本约 19 MB、多版本不自动清理、实测 38 MB」；
  `VerifyOneFile.ps1` 增加自检项数下限（≥11）与 `[FAIL]` 计数断言；`git fetch --tags`；
  `artifacts/RELEASE_NOTES.md` 纳入版本控制；`MediaDocument.IsPasswordRelated` 增加
  `InnerException` 递归检查（环境 / 文件类异常排除规则不变）；commit 后重建使
  `InformationalVersion` 带正确 commit hash；清理 artifacts 下 v1.0.0 解压残留目录。

### 验证结果（最终发布物）

| 项 | 结果 |
|---|---|
| `dotnet restore --locked-mode` | PASS |
| `dotnet build WatermarkTool.sln -c Release` | 0 error / 0 warning |
| XAML 资源键校验 | 67 引用 / 99 定义，0 缺失 |
| `SmokeTest.exe` / `--selftest` | **11/11 PASS**（新增 `pdf-password`） |
| `tools/VerifyOneFile.ps1` | PASS：空目录旁挂文件 0、发布目录 config 0、`[OK]` 项数 ≥11、PDF 四项与口令双向护栏全绿 |
| `--uitest` | 目录版与**单文件版**各跑 PNG + 3 页 PDF，四轮 PASS |
| `--uishot` | 4 张快照核对正常 |
| 全新 TEMP 冷启动（无 Costura 缓存、无 config） | 11/11 全绿，首次释放 19.4 MB |
| 加密 PDF 三场景独立探针 | 真口令友好拒绝 / 仅所有者口令正常打开 / 损坏文件原样上抛 |
| 启动开销 | 未做纯启动专项测量；端到端自检 单文件 2.12 / 2.13 / 2.16 s，目录版 2.17 / 2.16 / 2.06 s，未观察到可感知差异；跨启动复用由时间戳实验独立证实 |
| GitHub Actions | success |
| 暂存残留 / 异常日志 | staging 0 条；修复后无新增异常日志（`error.log` 停在 13:55 的 spike 诊断记录，已定位并修复） |

### 已知残留

`%TEMP%\Costura\<hash>\` 每个 exe 版本常驻约 19 MB 依赖缓存，**旧版本目录不会自动清理**
（本机两个版本累计实测 38 MB，可手动删，下次自动重建）；启动开销尚无纯启动专项测量。
ImageSharp 2.1.11 的 NU1902 / NU1903 沿用 v1.0.0 结论，见 README 第一节。

---

## v1.0.0 — 2026-12-10

C# / WPF / .NET Framework 4.8 重写版的**首个正式 Release**。仓库：
`https://github.com/Sword6988/watermark-tool-wpf`

### 主要变更

- **完整重写**：把 [Sword6988/watermark-tool](https://github.com/Sword6988/watermark-tool)
  （Python + Tkinter + Pillow + PyMuPDF）按原有用途与交互重写为 4 项目解决方案
  （Core 类库 / App WPF / SmokeTest / Spike）。平铺算法、`ref = min(W,H)` 度量、
  角度循环量、不透明度换算、PDF `/Rotate` 补偿、元数据写回、「绝不覆盖」等契约逐项对齐。
- **界面与交互**：移除底部进度条与输出目录预设；水印处理完成后弹「选择保存位置」，
  确认才落盘；空态贴边撑满的投放区、紧凑步进器、角度圆盘、6 色预设、按钮四态。
- **单按钮状态机**：删除常年灰着的独立「取消」按钮；主按钮空闲「开始添加水印」、
  处理中变红「取消处理」、结束自动恢复。
- **预览不闪**：对齐原版 `_need_loading`，调参保留上一帧、原地复用 `WriteableBitmap`，
  新参数取消在跑的旧帧，中间无空白帧。
- **发布基础设施**：`Directory.Build.props` 统一版本 1.0.0 / 程序集元数据 /
  `packages.lock.json` 锁定还原；MIT `LICENSE`；GitHub Actions（锁定还原 + Release 构建 +
  SmokeTest）；`tools/Package.ps1` 一键打包 win-x64 zip。

### 修复内容（本轮全面审计）

- **P1** `DlpLayer.Release()` 原实现对任意传入路径执行 `File.Delete`，存在误删用户原件风险；
  现在只认 `wm-dlp-` 受控临时目录，普通路径是空操作。
- **P1** 移除 / 清空文件列表不再释放 DLP 临时明文：敏感明文滞留磁盘至进程退出，且
  `_plainBytes` 只增不减，反复添加移除后误报「明文量已超上限」。现已即刻释放并回退计数。
- **P1** `.gitignore` 排除 `.workbuddy/`，避免本机工作日志与绝对路径进入公开仓库。
- **P1** 公开仓库补 MIT 许可证。
- **P2** 统一版本与依赖锁定；NoWarn 从 4 个 csproj 收敛到一处；补 CI 与打包脚本。
- **P2** `SelfTest` 清理上轮产物不再因文件占用直接崩，输出路径统一走 `UniquePath`。
- **P2** 后台 DLP 探测改用 `BeginInvoke` + 窗口关闭检查，不再产生未观察任务异常。
- **P2** 自检从 5 项扩到 9 项：新增 spec 边界、输出不覆盖 / 后缀净化、
  DLP 明文生命周期、预取消不落盘。
- **P3** DLP 总预算时钟改 `Stopwatch`（避免 `Environment.TickCount` 回绕）；
  超时 Kill 后等待进程退出；环境变量 NaN / 负值钳制；`SelfTest` 误导性变量改名。

完整发现清单、定级依据与未修项说明见 [docs/AUDIT-2026-12-10.md](docs/AUDIT-2026-12-10.md)。

### 验证结果

| 项 | 结果 |
|---|---|
| `dotnet build WatermarkTool.sln -c Release` | 0 error / 0 warning |
| `dotnet restore --locked-mode` | PASS |
| XAML 资源键校验（`tools/CheckXamlResources.ps1`） | PASS：67 个引用 / 99 个定义，0 缺失 |
| `SmokeTest.exe` / `--selftest` | 9/9 PASS（libs / image / pdf / rotate90 / rotate270 / spec / output-path / dlp-release / batch-cancel） |
| `--uitest`（PNG + 3 页 PDF） | 双 PASS：预览、调参无空白帧、单按钮状态切换、批处理、产物落盘 |
| `--uishot` + `tools/Package.ps1` | 4 张快照核对正常；产出 `WatermarkTool-v1.0.0-win-x64.zip` |
| 暂存残留 / 异常日志 | staging 0 条，`error.log` 无新增记录 |

### 已知残留风险（不隐瞒）

`SixLabors.ImageSharp 2.1.11` 的 NU1902 / NU1903 公告在 .NET Framework 4.8 上无可用修复版
（3.2.0 / 4.1.2 不提供 net48 程序集），触发路径在本工具中不可达。详见 README 第一节。
