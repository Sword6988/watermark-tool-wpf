# 图片 / PDF 文字水印工具（C# + WPF / .NET Framework 4.8 重写版）

> **版本 v1.0.3**（2026-12-11） · 仓库
> [Sword6988/watermark-tool-wpf](https://github.com/Sword6988/watermark-tool-wpf) ·
> 许可 [MIT](LICENSE) · 变更记录 [CHANGELOG.md](CHANGELOG.md) ·
> 全面审计 [docs/AUDIT-2026-12-10.md](docs/AUDIT-2026-12-10.md)

本项目是 [Sword6988/watermark-tool](https://github.com/Sword6988/watermark-tool)（Python + Tkinter）的
**C# / WPF / .NET Framework 4.8 重写版**。主要用途、交互体验、参数语义、输出契约与原版保持一致：
导入图片或 PDF → 调参 → 实时预览 → 批量加「平铺铺满整页」的文字水印 → 导出到 `_水印版` 文件。

> **本次界面调整**：移除底部进度条与「输出目录」预设行；水印处理完成后自动弹出「选择保存位置」
> 对话框，确认后才写入文件；界面按统一的字号层级、间距刻度、圆角、配色和按钮四态重新美化。
> 核心渲染、参数语义、平铺算法、PDF `/Rotate` 补偿与「绝不覆盖」契约均未改动。
>
> **v1.0.1 起主交付物是单个 `WatermarkTool.exe`**：所有托管 dll 与 `pdfium.dll` 由
> `Costura.Fody` 织入 exe，不需要 `.config`、不需要 `_internal` 目录、不需要安装运行时
> （.NET Framework 4.8 是 Windows 内置组件）。拷到新 Windows 电脑双击即用。

原版模块与重写后类/文件的逐项对照见 **[docs/功能对应关系.md](docs/功能对应关系.md)**。

---

## 一、环境要求

| 项 | 要求 |
|---|---|
| 目标框架 | .NET Framework 4.8（需装 Developer Pack） |
| 平台 | **x64**（PdfiumViewer 原生库只有 x86_64，两个 exe 项目都锁了 `PlatformTarget=x64`） |
| 构建 | .NET SDK 10（本次验证用 10.0.404）或 Visual Studio 2019 / 2022（MSBuild） |
| 运行 | Windows 10 1903+ / Windows 11 / Server 2022+ **无需安装任何运行时**（4.8 系统内置）；Win7 SP1 / 8.1 / 老 Server 自行装 4.8 后同样可跑。单文件 exe 旁挂文件数为 0 |

NuGet 依赖（由 `WatermarkTool.Core.csproj` 统一管理，还原时自动下载）：

| 包 | 版本 | 用途 |
|---|---|---|
| `SixLabors.ImageSharp` | 2.1.11 | 图片编解码（WebP / TIFF / GIF / PNG / JPEG / BMP）、Lanczos 缩放、EXIF / ICC / DPI |
| `PDFsharp` | 1.50.5147 | PDF 读写；透明 PNG 图层 → `/SMask` |
| `PdfiumViewer` | 2.13.0 | PDF 栅格化（预览与 DLP 探测） |
| `PdfiumViewer.Native.x86_64.v8-xfa` | 2018.4.8.256 | pdfium 原生 DLL |
| `Fody` / `Costura.Fody` | 6.8.2 / 6.0.0 | 仅 App 项目，`PrivateAssets=all`；把依赖织入单文件 exe |

系统程序集：`System.Drawing`（GDI+，文字栅格化与旋转）、`System.Windows.Forms`（FolderBrowserDialog / PdfiumViewer 依赖）。

### 依赖安全告警（必须知道）

`SixLabors.ImageSharp 2.1.11` 会被 NuGet 报 `NU1902 / NU1903`（2026 年披露的
`GHSA-j3p4-wp97-rph4`、`GHSA-j9gm-c75j-xc9q`、`GHSA-jjfr-hcj7-qf5w`、`GHSA-wmxv-xphr-5c9g` 等）。
这里**不隐瞒、也不假装已修复**，事实是：

- 2.1.11 本身是 `CVE-2025-54575`（恶意 GIF 注释块导致解码死循环）的**修复版**；
- 上述 2026 年公告的修复版是 `3.2.0` / `4.1.2`，但这两个版本**不提供 net48 可用的程序集**
  （已实测：引用 3.2.0 的 net48 项目编译期找不到 `SixLabors` 命名空间），
  所以 **.NET Framework 4.8 无法升级到修复版**；
- 本项目**从不调用** `HistogramEqualization()` / `AdaptiveHistogramEqualization()`（对应
  `CVE-2026-106113`，越界写），也**不做 1-bit 窄 TIFF 的 CCITT T4 编码**（对应 `CVE-2026-106110`：
  输出恒为新建的 `Rgba32` 图 + 默认 `TiffEncoder`，不继承源图的 `BitsPerPixel` / `Compression`），
  这两条**触发路径不可达**；ICC 那条（`CVE-2026-106114`）需要访问 `IccProfile.Entries`，
  本项目只透传 profile 对象、不枚举条目，影响也仅一次约 115 MB 的瞬时分配。
- **唯一可达的是 `CVE-2026-106116`**：BigTIFF 的 64 位 IFD 条目数在截断后既不推进流也不退出
  循环，实测一个 **24 字节**的畸形 BigTIFF 就能让 `Image.Load` 无限期不返回（解码在重试循环
  内部，取消令牌插不进去，界面表现为卡死）。net48 升不了级，只能按魔数在入口挡掉：
  `ImageIO.IsBigTiff()` 只放行经典 TIFF 的 `II*\0` / `MM\0*`，`0x2B` 的 BigTIFF 直接
  `NotSupportedException` 并提示另存为普通 TIFF / PNG（自检第 12 项 `bigtiff-reject` 守着）。
  代价是**不支持 BigTIFF 输入**（扫描仪 / 相机 / 系统打印基本不产出该格式，见 §八第 12 条）。
- 结论：在本工具的使用方式下（本地扫描件 / 照片 / PDF 批处理，不接受网络上传、不加载不可信
  TIFF），上述公告均已无可用触发路径。若你的安全基线要求连「库层漏洞代码存在」都不接受，
  唯一办法是把整个项目迁到 .NET 6/8+ 并升级 ImageSharp —— 那就不再是 `.NET Framework 4.8` 重写了。

四个项目由 `Directory.Build.props` 统一只屏蔽 `NU1902;NU1903` 两条已知告警
（其余 NuGet 告警照常暴露），风险说明以本节为准。依赖图已用各项目的
`packages.lock.json` 锁定，CI 以 `dotnet restore --locked-mode` 还原，杜绝依赖漂移。

---

## 二、构建与运行

```bat
:: 锁定还原（CI 用；本地首次克隆建议先跑一次）
dotnet restore WatermarkTool.sln --locked-mode

:: 还原并构建整个解决方案
dotnet build WatermarkTool.sln -c Release

:: 只构建 WPF 应用
dotnet build src\WatermarkTool.App\WatermarkTool.App.csproj -c Release

:: 一键构建 + 产出单文件 exe + 空目录验收（供发版用）
powershell -ExecutionPolicy Bypass -File tools\Package.ps1

:: 只跑单文件验收（把 exe 单独拷进空目录跑全链路自检）
powershell -ExecutionPolicy Bypass -File tools\VerifyOneFile.ps1
```

构建产物：`src\WatermarkTool.App\bin\Release\net48\WatermarkTool.exe`（已是织入后的单文件）。
发布产物：`artifacts\WatermarkTool-v1.0.3-win-x64.exe`（约 17.7 MB），**发这一个文件即可**。
v1.0.0 的目录版 zip 保留在旧 Release 作对照，v1.0.1 起不再产出 zip。
版本号唯一真源是 `Directory.Build.props`：`tools\Package.ps1` 直接读取其中的
`<Version>` 拼出产物名，不需要另行同步；升版时只需同步 `CHANGELOG.md` 与 Release 标签。

**单文件怎么来的**：`Costura.Fody` 把 11 个托管程序集嵌成 exe 资源，运行时经
`AssemblyResolve` 从资源加载；`pdfium.dll` 以 `costura_win_x64.` 为逻辑名嵌入，
启动时释放到 `%TEMP%\Costura\<内容哈希>\win-x64\`。因为 PdfiumViewer 要读
`Assembly.Location` 定位原生库，配置里必须开 `CreateTemporaryAssemblies="true"`
（程序集落盘，`Location` 才有值），否则 PDF 链路会炸。**发布包不含任何 `.config`**：
4.8 是 CLR v4 就地更新，缺 config 不影响运行，而 bindingRedirect 反而会与织入解析冲突。
注意 MSBuild 仍可能在 `bin\Release\net48\` 生成最小的 `exe.config`，它不参与分发，
`tools\Package.ps1` 会在打包前清理，`VerifyOneFile.ps1` 也会断言发布目录无 config。

该临时目录按 exe 内容哈希命名并**跨启动复用**，不每次解压（跑一次自检后
`watermarktool.core.dll` 时间戳不变，已实测）。**未做纯启动专项测量**：手上只有
`--selftest` 的端到端耗时（单文件 2.12 / 2.13 / 2.16 秒，目录版 2.17 / 2.16 / 2.06 秒），
其中含图片渲染、3 页 PDF 与两次 `/Rotate` 栅格化，2 秒总量会淹没零点几秒的启动差异，
因此只能说**未观察到可感知差异**，不能据此断言启动开销严格无差异。
代价是 `%TEMP%\Costura\<hash>\` 每个 exe 版本常驻约 19 MB；**不同版本各占一个目录、
旧版本不会自动清理**（本机两个版本累计实测 38 MB）。可手动删除，下次启动自动重建。

```bat
:: 直接启动
WatermarkTool.exe

:: 命令行 / 「打开方式」传入文件或文件夹，启动即进列表
WatermarkTool.exe D:\扫描件\a.pdf D:\照片
```

用 Visual Studio 打开 `WatermarkTool.sln`，把 `WatermarkTool.App` 设为启动项目即可 F5。

---

## 三、自检（五条通道，全部可无人值守）

```bat
:: 1) 核心链路（不开窗口）：13 项，见下方验证结果
tools\SmokeTest\bin\Release\net48\SmokeTest.exe <输出目录>

:: 2) 应用自检（走 App.xaml 资源字典 + SelfTest）
WatermarkTool.exe --selftest
:: 报告：%TEMP%\WatermarkTool\selftest\selftest_report.txt

:: 3) 端到端界面自检：真窗口 → 加文件 → 首帧 → 改参数验证「调参无空白帧」→ 批处理 → 检查产物
WatermarkTool.exe --uitest <一个图片或 PDF 的绝对路径>
:: 报告：%TEMP%\WatermarkTool\uitest\uitest_report.txt，退出码 0 = PASS
:: 加 --headless 则不建 HWND（只跑布局 + RenderTargetBitmap），无桌面会话的 CI 也能跑：
WatermarkTool.exe --uitest --headless <同上>

:: 4) 单文件交付验收：exe 单独拷进空目录跑自检，断言 13 项全绿、发布目录无 config、旁挂文件数为 0
powershell -ExecutionPolicy Bypass -File tools\VerifyOneFile.ps1
```

还有一条开发期诊断命令，导出三张整窗快照（参数面板顶部 / 滚到底 / 数字框 4 倍放大），核对自绘控件：

```bat
WatermarkTool.exe --uishot <输出目录>
WatermarkTool.exe --uishot --headless <输出目录>   :: 无头版，CI 用
```

`--headless` 覆盖布局、数据绑定、预览与批处理状态流转，**覆盖不到**窗口 chrome、DPI 感知、
合成器与真实命中测试 —— 发版前仍要在真实桌面上跑一次不带 `--headless` 的版本，两者互补。
CI（`.github/workflows/build.yml`）跑的是无头版，产物 `ui_busy.png` / `ui_top.png` /
`ui_bottom.png` 随 `ui-headless` artifact 上传。

`--uishot` 导出的三张真实窗口快照放在 [docs/preview/](docs/preview/)：
`ui_top.png`（参数面板顶部）、`ui_bottom.png`（滚到底，可看角度圆盘与 6 色块）、
`ui_field.png`（数字框 4 倍放大）。另有 `ui_busy.png`：`--uitest` 在批处理进行中顺手导出的
整窗快照，用于核对红底「取消处理」单按钮、蓝色状态点与冻结态参数面板。

本次交付的验证结果（Release 全量构建 0 error / 0 warning；锁定还原 PASS）：

```
[OK] libs ImageSharp=2.0.0.0 PDFsharp=1.50.5147.0
[OK] image 尺寸=600x400 改动像素占比=12.34%
[OK] pdf 页数=3 有墨迹页数=3
[OK] pdf-rotate90  视觉尺寸=702x496 四角墨迹覆盖率=7.96%,9.82%,8.85%,9.18%
[OK] pdf-rotate270 视觉尺寸=702x496 四角墨迹覆盖率=8.04%,8.97%,9.71%,9.12%
[OK] spec 循环量 / 钳位 / 颜色与后缀净化 / 非法值回退
[OK] output-path 不覆盖原件 / 同名加序号 / 后缀净化
[OK] dlp-release 明文即刻清除 / 计数回退 / 普通路径是空操作
[OK] dlp-orphan 孤儿已删 / 独占锁目录保留 / 旧格式按时效
[OK] batch-cancel 预取消 → Cancelled / 无成功 / 无产物
[OK] pdf-open-error PdfException（非口令失败不再误报「该 PDF 设有打开口令」）
[OK] pdf-password 真口令=友好拒绝 仅所有者口令页数=1 该 PDF 已加密=True
[OK] bigtiff-reject 魔数识别=True 拒绝=NotSupportedException 耗时=0ms 普通TIFF可读=True
总计 13 项 | 失败 0 项
[SELFTEST] PASS

[UITEST] PASS  预览 + 调参无空白帧 + 批处理 + 单按钮状态切换链路通过（图片与 3 页 PDF 各跑一次）
           调参阶段：首帧哈希 B613FAAF → 改角度后 4C7B275D（像素确实刷新），期间载入态=False / 空白帧=False
           处理中主按钮=取消处理 命令=CancelCommand；结束后按钮恢复=True
[UISHOT] ui_top.png / ui_bottom.png / ui_field.png：进度条与输出目录行已消失；底部只剩一个主按钮（无文件时为灰底禁用态「开始添加水印」，与 BtnSecondary 禁用态同色），独立取消按钮已移除；右侧空态改为贴边撑满的虚线放置区（不再是居中白卡片），底色与画布一致，内含放大的「文档＋加号」图标、7 个支持格式徽章与「选择文件」CTA；文件列表空态提示正常；ui_field.png 为数字框 4 倍放大图，可见紧凑堆叠的步进三角与竖分隔线；圆盘 / 色板 / 滑块 / 主按钮四态正常
[UIBUSY] ui_busy.png：处理中主按钮变红底白字「取消处理」且可点，无第二个取消按钮；状态点为蓝、状态文字「正在处理…」，参数面板灰化冻结
[ONEFILE] PASS  单文件 exe，空目录旁挂文件=0、发布目录 config=0；13/13 自检含 pdf / rotate90 / rotate270 / pdf-open-error / pdf-password / bigtiff-reject / dlp-orphan 全绿
           单文件 exe 亦通过 PNG + 3 页 PDF 双 --uitest（预览、调参无空白帧、单按钮状态机、产物落盘）
           启动开销：未做纯启动专项测量；端到端自检 单文件 2.12 / 2.13 / 2.16 s，目录版 2.17 / 2.16 / 2.06 s，未观察到可感知差异
           机制证据：跨启动复用实测（临时目录内程序集时间戳不变），不每次解压
```

---

## 四、目录结构

```
WatermarkTool.sln
Directory.Build.props                   版本 / 程序集元数据 / 告警收敛 / 依赖锁定
LICENSE / CHANGELOG.md / .gitignore
.github/workflows/build.yml              CI：锁定还原 + Release 构建 + XAML 键校验 + SmokeTest + 单文件验收（含自检项数下限 / 发布目录无 config 断言）
（src 与 tools 下每个项目各有一份 packages.lock.json）
├─ src/
│  ├─ WatermarkTool.Core/                 业务逻辑，纯类库，不引用 WPF
│  │  ├─ Spec/WatermarkSpec.cs            参数真源 + 区间/循环量/颜色规范化
│  │  ├─ Imaging/RgbaImage.cs            直通 alpha 的 RGBA 容器、Blit / 缩放 / 旋转
│  │  │  └─ TextBlockRenderer.cs         GDI+ 多行文字栅格化
│  │  ├─ Fonts/FontCatalog.cs            字体发现 / 中文显示名 / CJK 优先
│  │  ├─ Layout/LayoutEngine.cs          平铺网格、块几何、缓存
│  │  ├─ Rendering/
│  │  │  ├─ WatermarkRenderer.cs        输出层 / 预览层 / 图片合成
│  │  │  ├─ PreviewRenderer.cs          单页预览
│  │  │  └─ BatchRunner.cs              批处理编排（无 UI 依赖）
│  │  ├─ Media/                          图片 IO / 文档抽象 / PDF 写出
│  │  ├─ Dlp/DlpLayer.cs                加密文件探测与解密适配
│  │  ├─ Caching/SizedLru.cs            带字节预算的 LRU
│  │  ├─ Logging/Log.cs                 分进程日志 + 轮转
│  │  └─ Diagnostics/SelfTest.cs        无界面自检
│  └─ WatermarkTool.App/                WPF 界面（构建时被 Costura 织成单文件 exe）
│     ├─ FodyWeavers.xml(.xsd)           IL 织入配置：嵌入托管 dll + costura_win_x64 原生库
│     ├─ App.xaml(.cs)                  入口、DPI、异常兜底、自检分支
│     ├─ Theme/Tokens.xaml              设计令牌（色值/字号/圆角/间距）
│     │  └─ Controls.xaml               按钮四态/滚动条/输入框/下拉/列表样式
│     ├─ Controls/                      自绘控件：滑块、步进三角、角度圆盘、色板
│     ├─ Views/SliderField.xaml(.cs)    「标签 + 数字框 + 滑块/圆盘 + 提示」组合字段
│     │  └─ MainWindow.xaml(.cs)        三段式骨架、拖拽、对话框、画布尺寸上报
│     ├─ ViewModels/                     主 VM / 参数面板 VM / 文件条目 VM
│     ├─ Services/PreviewService.cs     单工作线程 + 单槽待办 + generation 丢弃过期帧
│     ├─ Infrastructure/                ObservableObject / RelayCommand / BitmapBridge
│     └─ Assets/                         app.ico、app_256.png（沿用原项目资源）
├─ tools/
│  ├─ SmokeTest/                        控制台冒烟入口（跑 13 项核心自检）
│  ├─ Spike/                            技术验证（ImageSharp / GDI+ / PDFsharp / pdfium）
│  ├─ CheckXamlResources.ps1            校验所有 StaticResource 键都有定义（CI 调用）
│  ├─ VerifyOneFile.ps1                 单文件空目录验收（自检全绿 + 无旁挂文件，CI 调用）
│  └─ Package.ps1                       一键构建 + 产出单文件 exe + 调起验收
└─ docs/
   ├─ 功能对应关系.md                    与原项目的逐项对照
   ├─ AUDIT-2026-12-10.md               全面审计报告（按严重程度）
   └─ preview/                          ui_top / ui_bottom / ui_field / ui_busy 快照
```

---

## 五、交互与参数语义（与原版一致）

**统一度量**：所有尺度参数都是「页面短边百分比」，`ref = min(页面宽, 页面高)`；
`font_px = 字号% / 100 × ref`，`margin_px = 边距% / 100 × ref`。

| 参数 | 控件 | 范围 / 步进 | 默认 |
|---|---|---|---|
| 水印文字 | 多行文本（3 行高，回车换行） | — | 机密文件 |
| 字体 | 下拉（中文显示名，真值为英文原名；能排中文的排前面） | 系统字体 | Microsoft YaHei |
| 字号 % | 滑块 + 数字框 + 步进器 | 0.5 – 30，步进 1 | 4 |
| 四周边距 % | 同上，提示「每个水印四周留白」 | 0 – 20，步进 1 | 3 |
| 旋转角度 | **圆盘** + 数字框 + 步进器 | −180 – 180°，步进 1 | 30 |
| 不透明度 % | 滑块 + 数字框 + 步进器 | 5 – 100，步进 1 | 30 |
| 颜色 | 6 个预设色块，无自定义取色 | — | `#d32f2f` |

关键行为契约：

- **平铺是唯一且固定的版式**：没有开关、没有 X/Y 偏移、没有预览拖拽定位。
  网格用「首尾贴齐 + 整轴均分」（`k = floor(span/step)`，`gap = span/k`），`MAX_TILES = 4000`，
  超出则 `extra_gap` ×1.35 倍增回退 + 均匀抽稀。
- **角度是循环量**：`(-180, 180]` 半开半闭，越界取模而非钳制（输 360 得 0、350 得 −10）；
  **顺时针为正**，渲染时取负补偿。圆盘上贯穿圆心的方向线就是文字真实走向，箭头区分 θ 与 θ+180°。
- **数字框越界钳到最近边界；角度例外走取模**。非法（非数字）输入：红框 + 红字提示 1200ms 自动复原。
- **绝不覆盖原文件**：输出加 `_水印版` 后缀，同名自动加 `(1)` / `(2)`；先写 `.part` 再改名，中断不留半成品。
- **保存位置在完成后选择**：产物先写受控暂存目录 `%TEMP%\WatermarkTool\staging\<GUID>`，
  处理完成后弹「选择保存位置」（单文件「另存为」、多文件选文件夹）；确认后才落盘，
  取消则全部丢弃并清理暂存；跨卷自动退化为复制 + 删除，同名仍走 `UniquePath()`。
- **元数据跟随**：EXIF 朝向 / DPI / ICC 写回输出；BMP / GIF 无容器则跳过，单项写失败逐个剥离重试，不拖垮导出。
- **预览即所见**：预览层 1:1 渲染后整体缩放，与「全分辨率输出再缩到同一尺寸」字形密度一致。
- 批处理期间**参数面板整体冻结**并取消在途预览；状态文字实时反馈「正在处理 i / n」。底部只有一个主按钮：空闲「开始添加水印」，处理中原地变红为「取消处理」，点它立即中断且不落盘；结束后自动恢复。**底部进度条与独立取消按钮均已移除**。
- 预览防抖 150ms、画布 resize 防抖 90ms；后台线程结果经 generation 计数丢弃过期帧。
- **调参不闪**：与原版 `_need_loading` 对齐，只有首次 / 切文件 / 翻页才显示载入态；调参时保留上一帧、原地复用 `WriteableBitmap` 写像素，中间没有空白帧。新参数到达会取消在跑的旧帧，避免大图拖滑块时 CPU 空转。

---

## 六、DLP / 透明加密文件（可选能力）

加文件时先读头部魔数 `88 7d 1c` 探测，命中才走解密，普通文件零额外开销。解密通道按顺序回退：
`LDDec dec.exe` → `cmd /c type` → `powershell ReadAllBytes`，**以产物内容判定成功**。
明文只落 `%TEMP%\wm-dlp-*` 受控临时目录：**从列表移除 / 清空时立即 `Release()` 删除并回退字节计数**，
退出时 `ReleaseAll()` 兜底。`Release()` 只认该目录前缀，普通文件路径传进去是空操作，绝不碰原件。

每个明文目录由创建它的进程用 `.owner.lock` 独占（`FileShare.None`）持有，进程被强杀 / 崩溃时
内核立刻放锁 —— 下一次启动时 `CleanupOrphanPlaintexts()` 只清「能拿到锁」的孤儿目录，
正在运行的其它实例拿不到锁，不会被误删。没有锁文件的旧版遗留目录按最后写入时间判断
（超过 30 分钟才清），避免误伤刚创建、尚未写入锁的目录。自检第 13 项 `dlp-orphan`
覆盖孤儿 / 活跃 / 旧格式三种情况。

把 `dec.exe` 放在 `tools/LDDec/` 或设置 `WM_LDDEC_EXE`。其它环境变量（均可选）：

| 变量 | 含义 |
|---|---|
| `WM_DLP_MAGIC` | 自定义魔数（十六进制） |
| `WM_DLP_ENABLE` | `0` 关闭整个探测 |
| `WM_LDDEC_EXE` | dec.exe 绝对路径 |
| `WM_DLP_DECRYPT_CMD` | 自定义解密命令 |
| `WM_DLP_TIMEOUT` / `WM_DLP_BUDGET` | 单通道超时 / 整批总预算（秒） |
| `WM_DLP_MAX_BYTES` | 本次明文总量上限 |

**能否解密取决于本机管理员策略**，工具只负责「探测 → 调用已授权组件 → 用明文出图」；
无可用通道时该文件被跳过并明确报因，不影响同批其它文件。

---

## 七、与原版的实现差异（行为不变，手段换平台）

| 维度 | 原版 | 重写版 |
|---|---|---|
| 栅格化 | Pillow | SixLabors.ImageSharp（编解码/缩放/元数据） + GDI+（文字/旋转） |
| PDF 读取 | PyMuPDF | PdfiumViewer（栅格化） + PDFsharp（读 MediaBox / /Rotate） |
| PDF 写出 | PyMuPDF `show_pdf_page` | PDFsharp `XImage` + 自动 `/SMask`（文档版本 ≥ 1.4） |
| 拖拽 | tkinterdnd2 | WPF `AllowDrop` + `DataFormats.FileDrop` |
| 后台模型 | Tk `after` 轮询队列 | 单工作线程 + `Dispatcher.BeginInvoke` |
| 打包 | PyInstaller 单文件（运行时自解压到 `%TEMP%\_MEI*`） | **v1.0.1 起同样是单文件**：Costura.Fody 把 11 个托管 dll 与 `pdfium.dll` 嵌入 exe，发一个 exe、零旁挂文件、无需装运行时；按内容哈希复用临时目录，不每次解压（见 §二） |
| `/Rotate` 页 | 由 PyMuPDF 处理 | **显式补偿**：按 MediaBox 渲染图层、绘制角度 = `WrapDeg(角度 − rotate)`、并对 PDFsharp 的「视觉尺寸坐标系」补 y 偏移（见下） |

> **PDFsharp 1.50 的坑（已修，附自检护栏）**：`PdfPage.Width/Height` 在 `/Rotate 90` 时返回的是
> **视觉尺寸**（842×595），`XGraphics` 只做一次「高度 = 视觉高」的翻转，内容流却始终活在
> MediaBox 坐标系里。直接按 595×842 画会被平移 `0 -247`，漏掉一段。
> 修复：图层按 MediaBox 尺寸渲染，绘制时把 `视觉高 − MediaBox 高` 的偏移显式补回；
> `SelfTest` 对 90° / 270° 各检查「视觉尺寸 + 四角墨迹覆盖率均匀 + 内容方向」，`[UITEST]` 再走一遍真实窗口。
>
> **pdfium 的坑（v1.0.3 修）**：`PdfDocument.PageSizes` 对 `/Rotate 90` 返回的是**视觉尺寸**
> （842×595），`FPDF_RenderPageBitmap` 会自动应用页面 `/Rotate`，其 rotation 参数是**额外**旋转。
> 预览端曾误以为「pdfium 不转，要调用方传」而再传一次 90°，结果整页内容侧躺。
> 现在 `MediaDocument.PageImage` 固定传 `Rotate0`；写出端不走这条路径，未受影响。

---

## 八、已知限制（1–11 沿用原版，12 为 C# 版新增）

1. 多帧图片（动画 GIF / 多页 TIFF）只处理首帧，输出单帧文件，日志标注「仅首帧（共 N 帧）」。
2. 相邻水印可见空隙「不小于」`边距 × 2`，实际按整轴均分只会略大（最多 `(k+1)/k` 倍）。
3. 30° 旋转下像素级墨迹检测有 ≤2px 测量偏差（抗锯齿），摆放本身精确。
4. 预览的 PDF 页按显示分辨率栅格化，放大时略糊；最终输出始终全分辨率。
5. 输出沿用原扩展名；JPEG / BMP / GIF 压平 alpha（白底）；BMP / GIF 无 EXIF / ICC / DPI 容器。
6. PDF 光栅倍率按页面大小自适应：A4 及以内 2×，A0 自动降到 1×，**版式不变**。
7. 透明底 PNG 加水印后透明区保持透明；个别看图软件显示成棋盘底是查看器行为。
8. 仅在 Windows 上验证（依赖 DPI 感知、GDI+ 与 pdfium 原生库）。
9. DLP 解密能否成功取决于运行环境（见 §六）。
10. **带打开口令的 PDF 不支持**：添加时直接拒绝并提示；只设所有者口令的 PDF 不受影响。
    非口令类失败（native 组件缺失、文件损坏、IO 错误）不会误报成口令问题，会原样上抛真实原因。
11. 单文件版启动时会在 `%TEMP%\Costura\<内容哈希>\` 释放约 19 MB 依赖并**跨启动复用**；
    **每个 exe 版本各占一个目录，旧版本不会自动清理**（本机两个版本累计实测 38 MB），
    手动删除后下次启动自动重建。企业 DLP / 杀软可能扫描该目录，冷启动偶尔会多花一点时间。
    启动开销尚无纯启动专项测量，见 §二。
    启动时会把该目录（含已存在的哈希子目录）的 ACL 收紧为「当前用户 + SYSTEM +
    Administrators」并**断开继承**，新建的版本目录随之继承这套规则；若 `TEMP` 不在
    `%LOCALAPPDATA%` 下（共享可写目录），日志会记一条 WARN。默认 `%TEMP%` 本就只有当前用户
    可写，这层是补配置异常的漏。**同账号多人共用 / 管理员攻击者不在此防护范围**——那种场景
    攻击者能直接改 exe，只能靠 Authenticode 签名 + WDAC / AppLocker 白名单。

12. **不支持 BigTIFF（64 位 TIFF 扩展）**：v1.0.2 起按魔数在入口拒绝并提示另存为普通 TIFF / PNG。
    原因是 ImageSharp 2.1.11 的 BigTIFF 解码器存在 IFD 条目数不推进的死循环
    （`CVE-2026-106116`，24 字节的畸形文件即可让解码永不返回，取消无效），而 net48 无法升级到
    修复版。经典 TIFF（单文件 < 4 GB）不受影响。

日志在 `%LOCALAPPDATA%\WatermarkTool\logs\`，按进程分文件（`runtime-<pid>.log`），只留最近 5 份，
未捕获异常另写 `error.log`。

---

## 九、版本与发布

| 项 | 值 |
|---|---|
| 当前版本 | **v1.0.3**（2026-12-11） |
| 程序集版本 | 1.0.3.0，唯一真源 `Directory.Build.props` |
| 仓库 | https://github.com/Sword6988/watermark-tool-wpf |
| 许可 | MIT（[LICENSE](LICENSE)） |
| CI | `.github/workflows/build.yml`：windows-latest + .NET 10 SDK，锁定还原 → Release 构建 → XAML 资源键校验 → SmokeTest → 无头 UI 自检 → 单文件空目录验收，报告与快照上传 artifact |
| Release 产物 | `WatermarkTool-v1.0.3-win-x64.exe`（17.7 MB 单文件），由 `tools/Package.ps1` 生成并附到 GitHub Release；v1.0.0 的目录版 zip 保留在旧 Release 作对照 |

`--uitest --headless` / `--uishot --headless` 不需要桌面会话，CI 每次构建都跑（见 §三）；
不带 `--headless` 的真窗口版仍是发版前的本地门禁。`--selftest` 经
`tools/VerifyOneFile.ps1` 在 CI 里以单文件 exe 形式再跑一遍。
完整变更与审计结论见 [CHANGELOG.md](CHANGELOG.md) 与
[docs/AUDIT-2026-12-10.md](docs/AUDIT-2026-12-10.md)。

> `docs/preview/ui_busy.png` 是真实窗口快照，文件列表里能看到本机测试用的绝对路径；
> 它只用于核对处理中态视觉，不含任何凭据。
