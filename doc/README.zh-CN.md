<h1 align="center">
  <span style="display: block;">SuperDownload</span>
  <span style="display: block; font-size: 0.6em;">搭载 SwarmShift™ 引擎</span>
</h1>

<div align="center">
  <a href="../README.md">English</a> | <b>简体中文</b>
</div>

<p align="center">
  <span align="center">基于 C# 与 .NET 构建的高性能多线程下载管理器，搭载 <b>SwarmShift™</b> 核心下载引擎。</span>
</p>

<div align="center">

[![License](https://img.shields.io/github/license/OwenCoreX/SuperDownload?color=blue)](../LICENSE)
[![Release](https://img.shields.io/github/v/release/OwenCoreX/SuperDownload?color=green)](https://github.com/OwenCoreX/SuperDownload/releases/latest)
[![.NET](https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Downloads](https://img.shields.io/github/downloads/OwenCoreX/SuperDownload/total?color=brightgreen)](https://github.com/OwenCoreX/SuperDownload/releases)

</div>

<h3 align="center">
  <a href="#-swarmshift-引擎">SwarmShift™</a>
  <span> · </span>
  <a href="#-核心亮点">亮点</a>
  <span> · </span>
  <a href="#-安装">安装</a>
  <span> · </span>
  <a href="#-文档">文档</a>
  <span> · </span>
  <a href="#-更新日志">更新日志</a>
</h3>

<details open>
<summary><b>📸 截图 & TUI 页面示例 (点击此处以收起)</b></summary>
<br>

<p align="center">
  <img src="images/zh-demo-console-home.png" alt="SuperDownload.ConsoleApp 主页 (演示)" width="80%">
  <br>
  <em>SuperDownload.ConsoleApp 主页 (演示)</em>
</p>

<p align="center">
  <img src="images/zh-demo-downloading.png" alt="SuperDownload.ConsoleApp 下载页面 (演示)" width="80%">
  <br>
  <em>SuperDownload.ConsoleApp 下载页面 (演示)</em>
</p>

<br>

<p align="center">
  <img src="images/zh-demo-task-confirm.png" alt="SuperDownload.ConsoleApp 任务确认页面 (演示)" width="80%">
  <br>
  <em>SuperDownload.ConsoleApp 任务确认页面 (演示)</em>
</p>

<br>

<p align="center">
  <img src="images/zh-demo-download-result.png" alt="SuperDownload.ConsoleApp 任务总结页面 (演示)" width="80%">
  <br>
  <em>SuperDownload.ConsoleApp 任务总结页面 (演示)</em>
</p>

<br>

<p align="center">
  <img src="images/zh-demo-about.png" alt="SuperDownload.ConsoleApp 关于 (演示)" width="80%">
  <br>
  <em>SuperDownload.ConsoleApp 关于 (演示)</em>
</p>

</details>

## 🐝 SwarmShift™ 引擎

> **SwarmShift™** —— *蜂群调度，动态换挡：连接如蜂群扑向文件，分块在空闲者之间实时转移，激进程度随网络状况自动升降。*

**SwarmShift™** 是 `SuperDownload.Core` 内置的核心下载引擎，由两大核心机制协同驱动：

- **Swarm（蜂群协同并发）：** 自适应微切片将文件拆分为恰到好处的分块，空闲工作线程主动从慢节点窃取剩余区间，尾请求对冲竞速消除长尾拖慢，并结合 RFC 8305 多 IP CDN 条带化与镜像源调度将连接铺开到多个高速边缘节点。
- **Shift（动态智能换挡）：** 慢启动 + AIMD 并发控制与运行时策略自动升降档持续追踪吞吐量、RTT、重试率与 `429`/`503` 限流信号——带宽充裕时果断升档拉满速度，网络拥塞时平滑降档稳住吞吐。

## ✨ 核心亮点

### 🚀 SuperDownload.Core（SwarmShift™ 核心下载引擎）

1. **⚡ 自适应微切片策略 (Adaptive Micro-Chunking)**
   根据文件大小自动在 **1 MB ~ 64 MB** 之间动态选择分块粒度，并支持 **512 KB ~ 64 MB** 自定义上下界。小文件秒开多线程，大文件避免碎片与请求头开销；面对未知大小的文件时，自动平滑降级为单流下载。
2. **🤝 工作窃取消除尾块拖慢 (Work Stealing)**
   空闲工作线程会主动从慢速任务的剩余字节区间中“窃取”一半工作量，彻底告别传统多线程下载“卡在 99%”的尴尬。
3. **🏁 尾请求对冲降低长尾延迟 (Hedged Requests)**
   当某个分块变成拖后腿的掉队节点时，调度器会自动发起并发对冲请求竞速下载，先完成者胜出，显著压缩长尾延迟。
4. **📈 自适应下载策略与慢启动 + AIMD 并发控制 (Adaptive Strategies & Concurrency Control)**
   内置 `Auto`、`UltraConservative`、`Conservative`、`Aggressive`、`UltraAggressive`、`Custom` 六档下载策略，支持起跑前静态预判与下载中基于网络反馈的**运行时自动升降档**。结合实时吞吐量、往返延迟 (RTT)、重试率与 HTTP `429`/`503` `Retry-After` 信号，并支持可配置的全局并发硬上限（`globalMaxConcurrencyLimit`，默认 `64`）与 `"auto"` 并发天花板——彻底告别盲猜线程数。
5. **🌐 RFC 8305 双栈竞速与多 IP CDN 条带化 (Happy Eyeballs & Multi-IP Striping)**
   自研 IPv4/IPv6 双栈连接器，按域名维护边缘 IP 健康池，实时追踪握手延迟与故障冷却，让并发任务自动分散到多个高速边缘节点，轻松突破单 IP 限速。
6. **🛰️ 直连模式物理网卡绑定 (Direct Network Binding)**
   在 Windows 上通过 Winsock `IP_UNICAST_IF`、在 macOS 上通过 `IP_BOUND_IF` 将套接字直接绑定到物理网卡，并在检测到 Fake-IP (`198.18.0.0/15`) 时直连 DNS 解析真实公网 IP，利落地绕过 Clash、Mihomo、sing-box 等系统代理与 TUN 虚拟网卡。在 Linux 上，由于 `SO_BINDTODEVICE` 需要 `root` 权限（或 `CAP_NET_RAW`），暂不实现物理网卡绑定，使用 `Direct` 模式时将禁用系统代理并静默降级为普通连接。
7. **🌍 开放标准镜像发现与多源调度 (Mirror Discovery & Scheduling)**
   自动解析 RFC 6249 响应头与 Metalink (`.meta4` / `.metalink`) 伴随文件来发现镜像源，由管理器基于实时速度与在途并发数动态选优，遇错或限流自动冷却切换。
8. **🔐 HMAC-SHA256 防篡改断点续传 (Tamper-Proof Resume)**
   断点快照采用原子落盘并内置 HMAC-SHA256 完整性签名，配合 `ETag` / `Last-Modified` 变更检测，安全识别被篡改或远端已更新的缓存文件。
9. **🔍 自动哈希提取与单次多算法校验 (Multi-Hash Verification)**
   自动从 URL 参数、HTTP 响应头及同目录校验文件中提取期望哈希；借助 `ArrayPool<byte>` 仅读取一次磁盘，即可并行计算多种校验和，既快又省 I/O。
10. **🚦 无阻塞令牌桶限速与极简依赖 (Token Bucket Rate Limiter & Minimal Deps)**
    全局共享异步令牌桶限速器，支持下载途中实时热更新限速值并立即唤醒等待协程。整个核心库基于 **.NET 11**，仅依赖 **2** 个轻量 NuGet 包。

### 🖥️ SuperDownload.ConsoleApp（轻量级终端界面 & CLI）

1. **🎨 零 UI 框架依赖的 htop 风格界面 (TrueColor TUI)**
   拒绝重型 UI 框架，纯原生 ANSI 搭配行级差异刷新告别闪烁。内置双段式启动 HSL 渐变 Banner（`SuperDownload` + `SwarmShift™`）、可自定义底部任务栏配色（基于亮度自适应前景色对比度）、OSC 9;4 系统任务栏/终端标签页进度条、动态终端标签页标题、鼠标点击与悬停高亮以及完整的键盘快捷键（macOS 显示 `Command+` 组合键）。
2. **📊 实时速率图与系统仪表盘 (Live Speed Chart & Metrics)**
   内置线程安全环形缓冲区，渲染精致的 `▁▂▃▄▅▆▇█` 实时速率柱形图；同时提供统一的 `detail`/`simple` 双模式监控栏，实时展示 CPU、内存、线程数、句柄数、磁盘写入吞吐、GC 暂停占比、剩余空间、实时策略档位以及镜像健康度、对冲竞速与冷却状态。
3. **🩺 三语智能错误诊断、HTML 误下预警与 HTTP 响应详情视图**
   将枯燥的网络异常、HTTP 状态码、TLS 证书错误、Captive Portal 劫持或磁盘不足，精准翻译为人话标题 + 可能原因 + 可执行排查建议 + 完整异常链（支持 `en-US` / `zh-CN` / `zh-TW`）；任务确认页提供结构化 HTTP 响应头与重定向详情视图，支持 `Mask Data` 一键隐藏签名链接敏感参数，并自动识别 HTML 网页响应发出预警。
4. **⚙️ 零闪烁内联交互、分栏设置与内置自更新器**
   支持在下载进行中无清屏内联调整限速，提供 `htop` 分类页签式设置界面、启动剪贴板 URL 自动探测预填、跨平台原生文件夹选择器、历史记录管理、内置日志查看器、终端能力诊断，以及集成 GitHub Releases 检查、`TerminalMarkdownRenderer` 发行说明渲染与 SHA-256 校验接力的更新界面。
5. **💻 全功能 CLI 模式、跨平台剪贴板与原生集成**
   界面层零第三方 UI 框架依赖，仅引入 `System.CommandLine` 提供完整的命令行模式（支持 `download`、`resume`、`config`、`history`、`update`、`about`、`completion` 子命令与 `curl` 参数透传），同时完整支持 Windows、macOS 与 Linux 跨平台剪贴板读写、原生文件夹选择以及 Windows `PerMonitorV2` 高 DPI 感知，让发布包保持极致轻量化。
6. **📋 透明的剪贴板访问 (Transparent Clipboard Access)**
   仅读取一次剪贴板用于检测可下载链接，并在屏幕上明确提示。
7. **🙈 一键隐私脱敏 (One-Key Data Masking)**
   直接在 TUI 底部栏按 `F6 Mask Data` 即可一键隐藏敏感路径、URL 或终端节点，方便安全分享截图或录屏。

---

## 📦 安装

### 前置要求

- **.NET 11 SDK**（仅从源码构建时需要）
- **支持平台：** **Windows** (x64)、**macOS** (arm64 / x64) 与 **Linux** (x64 / arm64)。
  > *注：直连模式（`Direct`）物理网卡绑定绕过 TUN 支持 Windows（`IP_UNICAST_IF`）与 macOS（`IP_BOUND_IF`）；在 Linux 上因 `SO_BINDTODEVICE` 需要 `root` 权限暂不实现，使用 `Direct` 模式时将禁用系统代理并静默降级为普通连接。核心下载功能、跨平台剪贴板与原生文件夹选择器以及 TrueColor TUI 终端界面完整支持 Windows、macOS 与 Linux。*

### 方式一：下载预编译二进制文件（推荐）

1. 前往 [Releases](https://github.com/OwenCoreX/SuperDownload/releases) 页面。
2. 下载对应平台的压缩包：
   - **Windows (x64)：** `SuperDownload-ConsoleApp-win-x64.zip`
   - **macOS (Apple Silicon / Intel)：** `SuperDownload-ConsoleApp-osx-arm64.tar.gz` / `SuperDownload-ConsoleApp-osx-x64.tar.gz`
   - **Linux (x64 / arm64)：** `SuperDownload-ConsoleApp-linux-x64.tar.gz` / `SuperDownload-ConsoleApp-linux-arm64.tar.gz`
3. 解压到任意一个目录：
   - **Windows (PowerShell)：** 解压 zip 后运行 `.\SuperDownload.ConsoleApp.exe`。
   - **macOS / Linux：**
     ```bash
     chmod +x ./SuperDownload.ConsoleApp
     ./SuperDownload.ConsoleApp
     ```

### 方式二：从源码构建

```bash
git clone https://github.com/OwenCoreX/SuperDownload.git
cd SuperDownload

# 直接运行控制台应用
dotnet run --project src/SuperDownload.ConsoleApp -c Release
```

## 📚 文档

- **下载界面参数与遥测指标说明：** 想了解下载进行中界面上各项指标、阶段徽标与状态标签的含义（如 `CPU`/`Mem`/`GC`/`Alloc`/`DiskW`、`线程(活跃, 原始)`、`SS`/`Probe`/`Lock`/`Throt`、`窃取`、`对冲`、`Conn`、`RTT`、`Retry`、`ChanQ`、`SwarmShift™` 策略标签等）？请参阅 [下载界面参数与遥测指标说明](download-telemetry-guide.zh-CN.md)（[English (US)](download-telemetry-guide.md)）。
- **快速上手与命令行（CLI）用法：** 直接启动 `SuperDownload.ConsoleApp` 即可进入交互式 htop 风格 TUI，或使用基于 `System.CommandLine` 的命令行模式（支持 `download`、`resume`、`config`、`history`、`update`、`about`、`completion` 及 `curl` 透传）。完整参数、示例与跨平台自动补全注册方法（`PowerShell`、`Bash`、`Zsh`、`Fish`）请参阅 [命令行（CLI）使用指南](cli-usage.zh-CN.md)（[English](cli-usage.md)）。
- **配置说明 (`.jsonc`)：** 通过本地配置文件调整 **SwarmShift™** 自适应微切片上下界 (`512 KB – 64 MB`)、下载策略预设、限速值、直连模式（Windows / macOS）以及界面语言（`English` / `简体中文` / `繁體中文`）。
- **架构深度解析：** 关于 **SwarmShift™** 核心引擎（`SuperDownload.Core` —— AIMD 并发控制、RFC 8305 双栈连接器、HMAC-SHA256 断点快照、RFC 6249 / Metalink 镜像发现）的详细指南请参阅 [`doc/`](https://github.com/OwenCoreX/SuperDownload/tree/main/doc) 目录。
- **快捷键与日志：** 按下 TUI 底部功能栏对应的功能键，即可内联调整限速、浏览下载历史或打开内置日志查看器。

---

## 📰 更新日志

### v1.2.0 — 全功能 CLI 模式、内置自更新器、交互式 TUI 与隐私安全升级

- **全功能命令行模式 (`System.CommandLine`)：** 在交互式 TUI 之外新增完整的非交互式 CLI，支持 `download`、`resume`、`config`、`history`、`update`、`about` 与 `completion` 子命令，支持 `curl` 风格参数透传、多 Shell 自动补全脚本生成（`PowerShell`、`Bash`、`Zsh`、`Fish`）、三语帮助与状态提示、SSH/无头环境配置编辑回退以及跨平台非零退出码。详见 [命令行（CLI）使用指南](cli-usage.zh-CN.md)。
- **内置更新检查与 Markdown 发行说明渲染：** 新增 GitHub Releases 更新检查（`SemVerVersion`、`AppVersionResolver`）、多平台发行包自动匹配与一键接力校验（Expected SHA-256 传递）、集成于主页与关于页面的 `htop` 风格 `UpdateScreen`，以及零依赖的 `TerminalMarkdownRenderer`（支持 GFM 样式、Alerts 提示块与 OSC 8 可点击链接）。
- **TUI 交互、分栏设置与剪贴板预填：** 重构「设置」页面为 `htop` 分类页签 + 极简表单布局；新增跨平台鼠标悬停追踪与底部任务栏/页签悬停高亮；新增动态终端标签页标题、启动剪贴板 URL 轻量级 `HEAD` 探测预填、隐私提示栏、鼠标引导提示与可点击续传箭头、macOS `Command+` 快捷键显示，以及备用屏幕下滚动残影清理。
- **隐私脱敏、HTML 误下预警与探测增强：** 在主页与确认页任务栏新增同步的 `Mask Data`（`Yes`/`No`）开关，用于遮蔽签名 URL 查询参数与凭据信息；新增基于 MIME 与负载内容的 HTML 网页响应检测，在确认、总结、历史与日志界面输出预警提示；增强探测失败建议中的不完整签名 CDN URL 识别，并在 `HEAD` 返回 `400`/`403`/`404` 时自动回退为 `GET Range 0-0` 探测。
- **回退文件名策略与网络修复：** 在 `.jsonc` 设置中开放 `FallbackFileNameStrategy` 配置并映射至 `DownloadOption`；新增 macOS `IP_BOUND_IF` 物理网卡直连绕过 TUN 支持；修复连接遥测中误报本地代理 IP 与回环 RTT 的问题。
- **工程化、测试与打包：** 迁移解决方案文件至 `.slnx`，升级 NuGet 依赖与 MSTest v4 断言，并在 CI/Release 工作流中校验 Unix `.tar.gz` 可执行权限位保留。

### v1.1.0 — 推出 SwarmShift™ 引擎、自适应下载策略、跨平台体验与遥测全面升级

- **SwarmShift™ 引擎正式亮相：** 为 `SuperDownload.Core` 核心引擎正式定名 **SwarmShift™**（*蜂群调度，动态换挡*），新增双段式 HSL 渐变启动 Banner，并在「关于与环境体检」页面展示专属引擎信息。
- **自适应下载策略与运行时自动升降档 (`DownloadStrategy`)：** 新增 `Auto`、`UltraConservative`、`Conservative`、`Aggressive`、`UltraAggressive`、`Custom` 六档预设策略，支持起跑前静态预判（`DownloadStrategySelector`）、下载中基于网络反馈动态升降档、策略感知分块与断点续传策略保持，并解耦无故障延迟波动引起的误降档。
- **并发上限与引擎调优：** 新增可配置的全局并发硬上限 `globalMaxConcurrencyLimit`（默认 `64`），`autoMaxConcurrencyCap` 支持 `"auto"` 自动托管；系统性调优自适应微切片、工作窃取、尾请求对冲与 Worker 池限流。
- **HTTP 响应详情与健壮性增强：** 探测阶段完整捕获结构化 HTTP 响应头（并修复断点续传时丢失响应头的问题），在任务确认页新增 HTTP 响应详情查看视图；新增非标准 `6xx` 状态码重试处理、优化异常链格式化、修复跨平台非法文件名字符集问题，并统一速率单位为 `Byte/s`、`KB/s`、`MB/s`、`GB/s`。
- **跨平台原生能力补齐：** 新增 macOS / Linux 跨平台剪贴板支持、跨平台原生文件夹选择器（支持确认页直接编辑保存路径）、跨平台默认浏览器链接打开、Windows `PerMonitorV2` 高 DPI 感知，以及 OSC 9;4 终端任务栏进度条支持。
- **视觉、遥测与诊断升级：** 新增双段式启动 HSL 渐变 Banner（180 色轮）、可自定义底部任务栏配色（带亮度对比度自适应）、统一的 htop 性能条与 `detail`/`simple` 双遥测模式（并支持窄窗口自动换行，防止底部性能/状态/快捷键信息被截断）、实时 **SwarmShift™** 策略显示（自动模式展示当前档位持续时长，手动模式展示线程范围）与镜像健康度/对冲/冷却指标、升级版分标签「关于与环境体检」页面（支持折行可点击路径、开源项目专区与含 Windows Terminal DefTerm 识别的终端能力诊断）、重构版「下载总结」页面（顶部 `htop` 栏目页签栏，默认定位「常规总结」、移除双栏改为清晰单栏滚动，支持警告/错误数量徽标与错误详情视图）、中英双语《下载界面参数与遥测指标说明》文档（`doc/download-telemetry-guide.zh-CN.md`），并修复 `HtopBar` 间距与折行紧凑排版。
- **单元测试与 CI/CD：** 新增完整单元测试套件（`SuperDownload.Tests`，共 16 个测试类 / 286 项测试，含注入 `TimeProvider` 的确定性调度测试）以及 GitHub Actions CI 与多平台自动发布工作流。

### v1.0.1 — 默认 User-Agent 与三语本地化修复

- **按操作系统自动匹配的浏览器 User-Agent：** 新增 `DownloadOption.GetDefaultUserAgent()`，自动检测当前操作系统（Windows、macOS 或 Linux x86_64/aarch64）并加载配套的主流 Chrome `User-Agent` 请求头，提升对限制自定义下载器标识的服务器与镜像站点的兼容性。
- **错误与日志三语补全（`en-US` / `zh-CN` / `zh-TW`）：** 补齐错误诊断顾问（Error Advisor）、HTTP 状态码说明、排查建议与诊断提示标签的繁体中文（`zh-TW`）译文，避免部分语言回退显示其他语言文本。
- **系统异常与核心诊断日志本地化：** 新增对 `SocketException`、磁盘空间不足等系统级异常以及核心引擎诊断日志（分块重试、空闲超时、对冲竞速、慢连接驱逐、HTTPS 降级）的三语格式化输出，避免界面语言与日志/错误信息语言混杂，并修复诊断日志中 `[Chunk #N]` 标签重复显示的问题。

### v1.0.0 — 首次发布

- **跨平台支持：** 基于 .NET 11，支持 **Windows**、**macOS** 与 **Linux**。
- **核心引擎 (`SuperDownload.Core`)：** 带来自适应微切片、工作窃取、尾请求对冲、慢启动 + AIMD 并发控制、RFC 8305 双栈竞速与多 IP CDN 条带化、Winsock 直连网卡绑定（Windows）、Metalink / RFC 6249 镜像发现、HMAC-SHA256 防篡改断点续传、单次多算法哈希校验与实时异步令牌桶限速器。
- **终端界面 (`SuperDownload.ConsoleApp`)：** 推出零第三方依赖的 ANSI TrueColor TUI，内置行级差异刷新、`▁▂▃▄▅▆▇█` 实时速率柱形图、系统仪表盘、双语智能错误诊断、内联限速调整、历史记录管理、内置日志查看器以及原生 Win32 剪贴板集成（Windows）。

> 完整的提交历史与往期版本请参阅 [Releases 页面](https://github.com/OwenCoreX/SuperDownload/releases)。