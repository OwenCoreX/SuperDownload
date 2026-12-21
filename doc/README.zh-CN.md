</p>
<h1 align="center">
  <span>SuperDownload</span>
</h1>

<div align="center">
  <a href="../README.md">English</a> | <b>简体中文</b>
</div>

<p align="center">
  <span align="center">基于 C# 与 .NET 构建的高性能多线程下载管理器。</span>
</p>

<div align="center">

[![License](https://img.shields.io/github/license/OwenCoreX/SuperDownload?color=blue)](LICENSE)
[![Release](https://img.shields.io/github/v/release/OwenCoreX/SuperDownload?color=green)](https://github.com/OwenCoreX/SuperDownload/releases/latest)
[![.NET](https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Downloads](https://img.shields.io/github/downloads/OwenCoreX/SuperDownload/total?color=brightgreen)](https://github.com/OwenCoreX/SuperDownload/releases)

</div>

<h3 align="center">
  <a href="#-亮点">亮点</a>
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

## ✨ 核心亮点

### 🚀 SuperDownload.Core（核心下载引擎）

1. **⚡ 自适应微切片策略 (Adaptive Micro-Chunking)**
   根据文件大小自动在 **1 MB ~ 64 MB** 之间动态选择分块粒度，并支持 **512 KB ~ 64 MB** 自定义上下界。小文件秒开多线程，大文件避免碎片与请求头开销；面对未知大小的文件时，自动平滑降级为单流下载。
2. **🤝 工作窃取消除尾块拖慢 (Work Stealing)**
   空闲工作线程会主动从慢速任务的剩余字节区间中“窃取”一半工作量，彻底告别传统多线程下载“卡在 99%”的尴尬。
3. **🏁 尾请求对冲降低长尾延迟 (Hedged Requests)**
   当某个分块变成拖后腿的掉队节点时，调度器会自动发起并发对冲请求竞速下载，先完成者胜出，显著压缩长尾延迟。
4. **📈 慢启动 + AIMD 自适应并发控制 (Adaptive Concurrency Control)**
   结合实时吞吐量、往返延迟 (RTT)、重试率以及 HTTP `429`/`503` `Retry-After` 信号，内置握手冷静期与稳态采样窗口，自动在慢启动爬坡与拥塞回退间切换——告别盲猜线程数。
5. **🌐 RFC 8305 双栈竞速与多 IP CDN 条带化 (Happy Eyeballs & Multi-IP Striping)**
   自研 IPv4/IPv6 双栈连接器，按域名维护边缘 IP 健康池，实时追踪握手延迟与故障冷却，让并发任务自动分散到多个高速边缘节点，轻松突破单 IP 限速。
6. **🛰️ 直连模式物理网卡绑定 (Direct Network Binding)**
   在 Windows 上通过 Winsock `IP_UNICAST_IF` 将套接字直接绑定到物理网卡，并在检测到 Fake-IP (`198.18.0.0/15`) 时直连 DNS 解析真实公网 IP，利落地绕过 Clash、Mihomo、sing-box 等系统代理与 TUN 虚拟网卡。
7. **🌍 开放标准镜像发现与多源调度 (Mirror Discovery & Scheduling)**
   自动解析 RFC 6249 响应头与 Metalink (`.meta4` / `.metalink`) 伴随文件来发现镜像源，由管理器基于实时速度与在途并发数动态选优，遇错或限流自动冷却切换。
8. **🔐 HMAC-SHA256 防篡改断点续传 (Tamper-Proof Resume)**
   断点快照采用原子落盘并内置 HMAC-SHA256 完整性签名，配合 `ETag` / `Last-Modified` 变更检测，安全识别被篡改或远端已更新的缓存文件。
9. **🔍 自动哈希提取与单次多算法校验 (Multi-Hash Verification)**
   自动从 URL 参数、HTTP 响应头及同目录校验文件中提取期望哈希；借助 `ArrayPool<byte>` 仅读取一次磁盘，即可并行计算多种校验和，既快又省 I/O。
10. **🚦 无阻塞令牌桶限速与极简依赖 (Token Bucket Rate Limiter & Minimal Deps)**
    全局共享异步令牌桶限速器，支持下载途中实时热更新限速值并立即唤醒等待协程。整个核心库基于 **.NET 11**，仅依赖 **2** 个轻量 NuGet 包。

### 🖥️ SuperDownload.ConsoleApp（零依赖终端界面）

1. **🎨 零外部依赖的 htop 风格界面 (TrueColor TUI)**
   拒绝重型 UI 框架，纯原生 ANSI 搭配行级差异刷新告别闪烁。拥有正宗 Linux `htop` 风格的可折行底部功能栏、鼠标点击命中检测以及完整的键盘快捷键。
2. **📊 实时速率图与系统仪表盘 (Live Speed Chart & Metrics)**
   内置线程安全环形缓冲区，渲染精致的 `▁▂▃▄▅▆▇█` 实时速率柱形图；同时提供 CPU、内存、线程数、句柄数、磁盘写入吞吐、GC 暂停占比与剩余空间的双风格监控栏。
3. **🩺 双语智能错误诊断 (Error Advisor)**
   将枯燥的网络异常、HTTP 状态码、TLS 证书错误、Captive Portal 劫持或磁盘不足，精准翻译为人话标题 + 可能原因 + 可执行排查建议 + 完整异常链，直接以彩色提示块呈现在终端。
4. **⚙️ 零闪烁内联交互与完整工作流 (Flicker-Free Workflow)**
   支持在下载进行中无清屏内联调整限速，自带启动确认编辑、历史记录管理、内置日志查看器、中英文双语本地化与汇总报告页面，开箱即用。
5. **📋 纯原生 Win32 剪贴板集成 (Native Clipboard Integration)**
   `ConsoleApp` 实现了真正的**零第三方 NuGet 依赖**，仅通过原生 Win32 P/Invoke 即可完成可靠的剪贴板 URL 读取与结果复制，让发布包保持极致轻量化。

---

## 📦 安装

### 前置要求

- **.NET 11 SDK**（仅从源码构建时需要）
- **支持平台：** **Windows** (x64)、**macOS** (arm64 / x64) 与 **Linux** (x64 / arm64)。
  > *注：Winsock `IP_UNICAST_IF` 物理网卡直连绑定与原生 Win32 剪贴板集成仅在 Windows 平台生效；核心下载功能与 TrueColor TUI 终端界面完整支持 Windows、macOS 与 Linux。*

### 方式一：下载预编译二进制文件（推荐）

1. 前往 [Releases](https://github.com/OwenCoreX/SuperDownload/releases) 页面。
2. 下载对应平台的压缩包：
   - **Windows (x64)：** `SuperDownload-ConsoleApp-win-x64.zip`
   - **macOS (Apple Silicon / Intel)：** `SuperDownload-ConsoleApp-osx-arm64.tar.gz` / `SuperDownload-ConsoleApp-osx-x64.tar.gz`
   - **Linux (x64 / arm64)：** `SuperDownload-ConsoleApp-linux-x64.tar.gz` / `SuperDownload-ConsoleApp-linux-arm64.tar.gz`
3. 解压到你喜欢的目录：
   - **Windows (PowerShell)：** 解压 zip 后运行 `.\SuperDownload.ConsoleApp.exe`。
   - **macOS / Linux：**
     ```bash
     chmod +x ./SuperDownload.ConsoleApp
     ./SuperDownload.ConsoleApp
     ```

### 方式二：从源码构建

```bash
git clone [https://github.com/OwenCoreX/SuperDownload.git](https://github.com/OwenCoreX/SuperDownload.git)
cd SuperDownload

# 直接运行零依赖控制台应用
dotnet run --project SuperDownload.ConsoleApp -c Release
```

## 📚 文档

- **快速上手与命令行参数：** 直接启动 `SuperDownload.ConsoleApp` 即可进入交互式 htop 风格 TUI，或传入 `--help` 查看支持的命令行参数。
- **配置说明 (`.jsonc`)：** 通过本地配置文件调整自适应微切片上下界 (`512 KB – 64 MB`)、限速值、直连模式（Windows）以及界面语言（English / 简体中文）。
- **架构深度解析：** 关于 `SuperDownload.Core` 的详细指南（AIMD 并发控制、RFC 8305 双栈连接器、HMAC-SHA256 断点快照、RFC 6249 / Metalink 镜像发现）请参阅 [`doc/`](https://github.com/OwenCoreX/SuperDownload/tree/main/doc) 目录。
- **快捷键与日志：** 按下 TUI 底部功能栏对应的功能键，即可内联调整限速、浏览下载历史或打开内置日志查看器。

---

## 📰 更新日志

### v1.0.1 — 默认 User-Agent 与三语本地化修复

- **按操作系统自动匹配的浏览器 User-Agent：** 新增 `DownloadOption.GetDefaultUserAgent()`，自动检测当前操作系统（Windows、macOS 或 Linux x86_64/aarch64）并加载配套的主流 Chrome `User-Agent` 请求头，提升对限制自定义下载器标识的服务器与镜像站点的兼容性。
- **错误与日志三语补全（`en-US` / `zh-CN` / `zh-TW`）：** 补齐错误诊断顾问（Error Advisor）、HTTP 状态码说明、排查建议与诊断提示标签的繁体中文（`zh-TW`）译文，避免部分语言回退显示其他语言文本。
- **系统异常与核心诊断日志本地化：** 新增对 `SocketException`、磁盘空间不足等系统级异常以及核心引擎诊断日志（分块重试、空闲超时、对冲竞速、慢连接驱逐、HTTPS 降级）的三语格式化输出，避免界面语言与日志/错误信息语言混杂，并修复诊断日志中 `[Chunk #N]` 标签重复显示的问题。

### v1.0.0 — 首次发布

- **跨平台支持：** 基于 .NET 11，支持 **Windows**、**macOS** 与 **Linux**。
- **核心引擎 (`SuperDownload.Core`)：** 带来自适应微切片、工作窃取、尾请求对冲、慢启动 + AIMD 并发控制、RFC 8305 双栈竞速与多 IP CDN 条带化、Winsock 直连网卡绑定（Windows）、Metalink / RFC 6249 镜像发现、HMAC-SHA256 防篡改断点续传、单次多算法哈希校验与实时异步令牌桶限速器。
- **终端界面 (`SuperDownload.ConsoleApp`)：** 推出零第三方依赖的 ANSI TrueColor TUI，内置行级差异刷新、`▁▂▃▄▅▆▇█` 实时速率柱形图、系统仪表盘、双语智能错误诊断、内联限速调整、历史记录管理、内置日志查看器以及原生 Win32 剪贴板集成（Windows）。

> 完整的提交历史与往期版本请参阅 [Releases 页面](https://github.com/OwenCoreX/SuperDownload/releases)。