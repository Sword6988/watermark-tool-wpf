# CHANGELOG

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
