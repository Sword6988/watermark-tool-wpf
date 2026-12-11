# v1.0.3 — `/Rotate` 预览修复与 DLP 明文残留防护

发布日期：2026-12-11 · 目标框架：.NET Framework 4.8 · 平台：Windows x64
仓库：https://github.com/Sword6988/watermark-tool-wpf · 许可：MIT

## 版本号

**v1.0.3**（程序集 1.0.3.0，唯一真源 `Directory.Build.props`）。
仍是 C# / WPF / .NET Framework 4.8，**没有升框架**；平铺版式、参数语义、「绝不覆盖」
契约、交互与交付形态零改动。主交付物仍是**单个 exe**，零旁挂文件。

## 下载与运行

下载 `WatermarkTool-v1.0.3-win-x64.exe`（约 17.7 MB），拷到任意 Windows 电脑双击即可。

- **零旁挂文件**：不需要 dll / `.config` / `_internal` 目录
- **不需要安装运行时**：.NET Framework 4.8 是 Windows 10 1903+ / Windows 11 / Server 2022+ 的内置组件
- Win7 SP1 / 8.1 / 老 Server 自行装 4.8 后同样可跑
- 仅 **x64**（pdfium 原生库限制）

自检命令：`WatermarkTool.exe --selftest`（**13 项**）。从 v1.0.2 升级直接替换 exe，
无需迁移数据；`%TEMP%\Costura\` 下旧版本缓存目录可手动删除。

## 主要变更

### 1. 修掉 `/Rotate` 页预览内容侧躺（P1）

用户用一份 `MediaBox 602×848` + `/Rotate 90` 的营业执照 PDF 反馈预览异常：整页内容侧躺、
文字竖排，水印网格与内容对不上。

根因：`MediaDocument.PageImage` 误以为「pdfium 的 `Render` 不会自动应用 `/Rotate`，
必须由调用方传 rotate」，于是按 `PageRotation()` 再传一次 `Rotate90`。
实际 pdfium 已自动应用页面 `/Rotate`，`FPDF_RenderPageBitmap` 的 rotation 参数是**额外**旋转 ——
再传一次就是二次旋转。`/Rotate 270` 同理。

修法：`PageImage` 固定传 `Rotate0`，删掉 `ToPdfRotation`，相关注释按实测订正。
**写出端未受影响**（`PdfWatermarkWriter` 不经过 `PageImage`），最终产物一直正常。
自检补方向护栏：旋转页画左上角实心标记，断言只落在唯一预期角（90° → 右上、270° → 左下），
堵住「只查四角墨迹、测不出内容方向」的漏检。

### 2. 堵掉进程被强杀后的 DLP 明文残留（P1）

`ReleaseAll()` 挂在 `AppDomain.ProcessExit`，进程被 `taskkill /F` 或崩溃时不会执行。
真实复现：加载加密 PDF 后强杀，`%TEMP%\wm-dlp-*` 带着 8.76 MB 明文留在盘上。

修法不靠 PID（有复用问题），靠**内核文件锁**：

- 明文目录创建时放 `.owner.lock`，创建进程以 `FileShare.None` 独占持有；
  进程一死（正常 / 崩溃 / 强杀）内核立刻放锁。
- `Release()` / `ReleaseAll()` 先放锁再删目录 —— Windows 上独占句柄未关会导致删除失败。
- 启动时 `CleanupOrphanPlaintexts()` 扫描 `wm-dlp-*`，严格匹配 `wm-dlp-[0-9a-f]{12}`：
  能拿到锁的即孤儿、直接删；拿不到（另一实例在用 / 权限不足）一律跳过。
  无锁文件的旧版残留按最后写入 > 30 分钟才清，避免误伤刚创建尚未上锁的目录。

自检第 13 项 `dlp-orphan` 覆盖孤儿 / 活跃 / 旧格式过期 / 旧格式新鲜四种目录。
真实 `taskkill /F` 复现：目录版与单文件版均残留 → 重启后日志出现
`清理遗留明文目录：wm-dlp-...`、`已清理 1 个遗留明文目录`，目录随即消失。

## 验证结果

| 项 | 结果 |
|---|---|
| `dotnet restore --locked-mode` | PASS |
| Release 构建 | 0 error / 0 warning |
| XAML 资源键校验 | 67 引用 / 99 定义 / 0 缺失 |
| `SmokeTest` / `--selftest` / `VerifyOneFile` | 三处 **13/13** |
| 单文件 exe | 17,697,792 字节，空目录旁挂 0、发布目录 config 0 |
| `--uitest --headless` PNG / 3 页 PDF | 双 PASS |
| `--uitest`（真窗口）3 页 PDF | PASS |
| `--uishot --headless` | PASS（三张快照） |
| 真实营业执照明文预览 | 正向横版 + 30° 红色水印铺满整页，与输出 PDF 一致 |
| 真实强杀 + 重启清理 | 目录版 / 单文件版均 PASS |
| GitHub Actions | run `48688904758` 全步骤 success |
| `error.log` | 无新增 |

## 已知限制（沿用 v1.0.2）

ImageSharp 2.1.11 的 NU1902 / NU1903 在 net48 无修复版：四条公告逐条核过可达性，
唯一可达的 `CVE-2026-106116`（BigTIFF 解码死循环）已按魔数在入口拒绝；
Costura 缓存按版本累积不自动清理；`PlatformTarget=x64`，ARM64 依赖模拟；
Win7 / 8.1 需自装 .NET 4.8；共享 TEMP 上别的账号目录若 ACL 不允许打开会被跳过，不会误删；
同账号共用 / 管理员攻击者不在 `TempDirGuard` 防护范围，需 Authenticode 签名 + WDAC/AppLocker。
