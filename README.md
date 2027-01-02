<h1 align="center">
  <span style="display: block;">SuperDownload</span>
  <span style="display: block; font-size: 0.6em;">Powered by SwarmShift™</span>
</h1>

<div align="center">
  <b>English</b> | <a href="doc/README.zh-CN.md">简体中文</a>
</div>

<p align="center">
  <span align="center">A high-performance, multi-threaded download manager built with C# and .NET, powered by the <b>SwarmShift™</b> engine.</span>
</p>

<div align="center">

[![License](https://img.shields.io/github/license/OwenCoreX/SuperDownload?color=blue)](LICENSE)
[![Release](https://img.shields.io/github/v/release/OwenCoreX/SuperDownload?color=green)](https://github.com/OwenCoreX/SuperDownload/releases/latest)
[![.NET](https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Downloads](https://img.shields.io/github/downloads/OwenCoreX/SuperDownload/total?color=brightgreen)](https://github.com/OwenCoreX/SuperDownload/releases)

</div>

<h3 align="center">
  <a href="#-swarmshift-engine">SwarmShift™</a>
  <span> · </span>
  <a href="#-highlights">Highlights</a>
  <span> · </span>
  <a href="#-installation">Installation</a>
  <span> · </span>
  <a href="#-documentation">Documentation</a>
  <span> · </span>
  <a href="#-whats-new">Release notes</a>
</h3>

<details open>
<summary><b>📸 Screenshots & TUI Demos (Click to collapse)</b></summary>
<br>

<p align="center">
  <img src="doc/images/en-demo-console-home.png" alt="SuperDownload.ConsoleApp Home (Demo)" width="80%">
  <br>
  <em>SuperDownload.ConsoleApp Home (Demo)</em>
</p>


<p align="center">
  <img src="doc/images/en-demo-downloading.png" alt="SuperDownload.ConsoleApp Downloading Page (Demo)" width="80%">
  <br>
  <em>SuperDownload.ConsoleApp Downloading Page (Demo)</em>
</p>

<br>

<p align="center">
  <img src="doc/images/en-demo-task-confirm.png" alt="SuperDownload.ConsoleApp Confirm Page (Demo)" width="80%">
  <br>
  <em>SuperDownload.ConsoleApp Confirm Page (Demo)</em>
</p>

<br>

<p align="center">
  <img src="doc/images/en-demo-download-result.png" alt="SuperDownload.ConsoleApp Task Result Page (Demo)" width="80%">
  <br>
  <em>SuperDownload.ConsoleApp Task Result Page (Demo)</em>
</p>

<br>

<p align="center">
  <img src="doc/images/en-demo-about.png" alt="SuperDownload.ConsoleApp About Page (Demo)" width="80%">
  <br>
  <em>SuperDownload.ConsoleApp About Page (Demo)</em>
</p>

</details>

## 🐝 SwarmShift™ Engine

> **SwarmShift™** — *Swarm scheduling, dynamic shifting: connections swarm the file, chunks transfer live to idle workers, and aggressiveness adapts automatically to network conditions.*

**SwarmShift™** is the core download engine inside `SuperDownload.Core`, built around two interlocking ideas:

- **Swarm (Collaborative Parallelism):** Adaptive micro-chunking splits files into right-sized pieces, idle workers proactively steal remaining ranges from slow peers, hedged requests race stragglers, and RFC 8305 multi-IP striping + mirror scheduling fan connections out across fast edge nodes.
- **Shift (Dynamic Adaptation):** Slow Start + AIMD concurrency control and runtime strategy tier switching continuously read throughput, RTT, retries, and `429`/`503` backpressure to shift gears automatically—scaling up on clean high-bandwidth links and backing off smoothly under congestion.

## ✨ Highlights

### 🚀 SuperDownload.Core (SwarmShift™ Download Engine)

1. **⚡ Adaptive Micro-Chunking**
   Dynamically scales chunk sizes between **1 MB and 64 MB** based on file size, with customizable bounds from **512 KB to 64 MB**. Small files spin up multi-threading almost instantly, while large files avoid fragmentation and header overhead. When a file size is unknown, it smoothly falls back to a single stream.
2. **🤝 Work Stealing**
   Idle workers proactively "steal" half of the remaining byte range from slower tasks, finally putting an end to the classic multi-threaded download nightmare of getting stuck at 99%.
3. **🏁 Hedged Requests**
   When a chunk turns into a straggler, the scheduler automatically fires a concurrent hedged request to race it. Whichever finishes first wins, noticeably cutting down tail latency.
4. **📈 Adaptive Download Strategies & Slow Start + AIMD Concurrency Control**
   Built-in strategy presets (`Auto`, `UltraConservative`, `Conservative`, `Aggressive`, `UltraAggressive`, `Custom`) with a pre-flight selector and runtime automatic tier switching. Tracks real-time throughput, round-trip time (RTT), retry rates, and HTTP `429`/`503` `Retry-After` signals, with a configurable global concurrency ceiling (`globalMaxConcurrencyLimit`, default `64`) and `"auto"` concurrency cap—no more guessing thread counts.
5. **🌐 RFC 8305 Happy Eyeballs & Multi-IP CDN Striping**
   Features a custom IPv4/IPv6 dual-stack connector that maintains a per-domain edge IP health pool, tracking handshake latency and failure cooldowns in real time. Concurrent tasks are spread across multiple fast edge nodes to easily bypass single-IP throttling.
6. **🛰️ Direct Network Binding**
   On Windows (via Winsock `IP_UNICAST_IF`) and macOS (via `IP_BOUND_IF`), sockets bind directly to the physical network adapter. When a Fake-IP (`198.18.0.0/15`) is detected, it resolves the real public IP directly over DNS—cleanly bypassing system proxies and TUN virtual adapters like Clash, Mihomo, and sing-box. On Linux, `SO_BINDTODEVICE` requires `root` privileges (`CAP_NET_RAW`), so physical NIC binding is not implemented and `Direct` mode disables the system proxy while silently falling back to a standard connection.
7. **🌍 Open-Standard Mirror Discovery & Scheduling**
   Automatically parses RFC 6249 response headers and Metalink (`.meta4` / `.metalink`) sidecar files to discover mirrors. The manager dynamically picks the best source based on real-time speed and in-flight concurrency, putting failing or throttled mirrors on cooldown automatically.
8. **🔐 Tamper-Proof Resume with HMAC-SHA256**
   Checkpoints are written atomically and protected with an HMAC-SHA256 integrity signature. Paired with `ETag` / `Last-Modified` change detection, it safely spots tampered or remotely updated cache files.
9. **🔍 Automatic Hash Extraction & Single-Pass Multi-Hash Verification**
   Automatically pulls expected hashes from URL parameters, HTTP response headers, and sidecar checksum files. Using `ArrayPool<byte>`, it reads from disk just once to compute multiple checksums in parallel—fast and gentle on I/O.
10. **🚦 Non-Blocking Token Bucket Rate Limiter & Minimal Dependencies**
    A globally shared async token bucket limiter supports live rate updates mid-download and immediately wakes waiting tasks. Built on **.NET 11**, the core library relies on just **2** lightweight NuGet packages.

### 🖥️ SuperDownload.ConsoleApp (Minimal-Dependency TUI & CLI)

1. **🎨 Zero-UI-Framework htop-Style TrueColor TUI**
   Skips heavy UI frameworks in favor of pure ANSI escape sequences with row-level diffing for a flicker-free experience. Features a dual HSL gradient startup banner (`SuperDownload` + `SwarmShift™`), customizable bottom taskbar colors with luminance-based contrast, OSC 9;4 OS taskbar/tab progress, dynamic terminal tab titles, mouse click & hover tracking, and full keyboard shortcuts (`Command+` on macOS).
2. **📊 Live Speed Chart & System Metrics Dashboard**
   Uses a thread-safe ring buffer to render crisp `▁▂▃▄▅▆▇█` real-time speed sparklines, alongside a unified `detail`/`simple` monitoring bar tracking CPU, memory, threads, handles, disk write throughput, GC pause ratio, free disk space, live strategy tier, and mirror health/hedge/cooldown telemetry.
3. **🩺 Trilingual Error Advisor, HTML Guard & HTTP Response Inspector**
   Translates cryptic network exceptions, HTTP status codes, TLS certificate errors, captive portal hijacks, and disk-full issues into plain-language titles, likely causes, actionable troubleshooting steps, and full exception chains (`en-US` / `zh-CN` / `zh-TW`), alongside an interactive HTTP response header & redirect details viewer, `Mask Data` privacy toggle for signed URLs, and automatic HTML webpage detection warnings.
4. **⚙️ Flicker-Free Inline Controls, Settings Tabs & Built-in Updater**
   Adjust speed limits inline while downloading without clearing the screen. Includes `htop`-tabbed settings, startup clipboard URL prefill with lightweight `HEAD` probing, cross-platform native folder picker, history management, built-in log viewer, terminal capability diagnostics, and an integrated GitHub Releases `UpdateScreen` with Markdown release notes and SHA-256 hash handoff.
5. **💻 Full CLI Mode, Cross-Platform Clipboard & Native Integration**
   Powered solely by `System.CommandLine` with zero UI framework dependencies, offering `download`, `resume`, `config`, `history`, `update`, `about`, and `completion` subcommands plus `curl` passthrough, cross-platform clipboard integration (Windows, macOS, Linux), native folder picking, and `PerMonitorV2` DPI awareness on Windows—keeping the published binary ultra-lean.
6. **📋 Transparent Clipboard Access**
   Reads your clipboard once solely to detect downloadable URLs, with an explicit on-screen notice.
7. **🙈 One-Key Data Masking**
   Toggle `F6 Mask Data` directly in the TUI footer to mask sensitive paths, URLs, or endpoints when sharing screenshots or recordings.

## 📦 Installation

### Prerequisites

* **.NET 11 SDK** (required if building from source)
* **Supported Platforms:** **Windows** (x64), **macOS** (arm64 / x64), and **Linux** (x64 / arm64).
  > *Note: Direct physical adapter binding (`Direct` mode TUN bypass) supports Windows (`IP_UNICAST_IF`) and macOS (`IP_BOUND_IF`). On Linux, `SO_BINDTODEVICE` requires `root` privileges and is not currently implemented—`Direct` mode disables the system proxy and silently falls back to a standard connection. Core downloading features, cross-platform clipboard & folder picking, and the TrueColor TUI run across Windows, macOS, and Linux.*

### Option 1: Download Pre-built Binaries (Recommended)

1. Go to the [Releases](https://github.com/OwenCoreX/SuperDownload/releases) page.
2. Download the archive for your platform:
   * **Windows (x64):** `SuperDownload-ConsoleApp-win-x64.zip`
   * **macOS (Apple Silicon / Intel):** `SuperDownload-ConsoleApp-osx-arm64.tar.gz` / `SuperDownload-ConsoleApp-osx-x64.tar.gz`
   * **Linux (x64 / arm64):** `SuperDownload-ConsoleApp-linux-x64.tar.gz` / `SuperDownload-ConsoleApp-linux-arm64.tar.gz`
3. Extract the archive to your preferred directory:
   * **Windows (PowerShell):** Expand the zip and run `.\SuperDownload.ConsoleApp.exe`.
   * **macOS / Linux:**
     ```bash
     chmod +x ./SuperDownload.ConsoleApp
     ./SuperDownload.ConsoleApp
     ```

### Option 2: Build from Source

```bash
git clone https://github.com/OwenCoreX/SuperDownload.git
cd SuperDownload

# Run the console app directly
dotnet run --project src/SuperDownload.ConsoleApp -c Release
```

## 📚 Documentation

- **Live Download Telemetry & Parameters Guide:** Want to know what every metric, badge, and status indicator on the live download screen means (`CPU`/`Mem`/`GC`/`Alloc`/`DiskW`, `Thr(Act, Init)`, `SS`/`Probe`/`Lock`/`Throt`, `Steals`, `Hedge`, `Conn`, `RTT`, `Retry`, `ChanQ`, `SwarmShift™` strategy tags, and more)? Read the full reference in [Live Download Telemetry & Parameters Guide](doc/download-telemetry-guide.md) ([简体中文](doc/download-telemetry-guide.zh-CN.md)).
- **Quick Start & CLI Usage:** Launch `SuperDownload.ConsoleApp` directly to enter the interactive htop-style TUI, or use the `System.CommandLine` CLI (`download`, `resume`, `config`, `history`, `update`, `about`, `completion`, plus `curl` passthrough). See the full reference and shell auto-completion registration guide (`PowerShell`, `Bash`, `Zsh`, `Fish`) in [CLI Command Usage Guide](doc/cli-usage.md) ([简体中文](doc/cli-usage.zh-CN.md)).
- **Configuration (`.jsonc`):** Tune **SwarmShift™** adaptive micro-chunk bounds (`512 KB – 64 MB`), download strategy presets, rate limits, direct network binding (Windows / macOS), and UI language (`English` / `简体中文` / `繁體中文`) via your local configuration file.
- **Architecture Deep Dive:** Detailed guides covering the **SwarmShift™** engine (`SuperDownload.Core` — AIMD concurrency control, RFC 8305 dual-stack connector, HMAC-SHA256 checkpoints, and RFC 6249 / Metalink mirror discovery) can be found in the `doc/` directory.
- **Keyboard Shortcuts & Logs:** Press the corresponding function keys shown on the bottom bar of the TUI to adjust speed limits inline, browse download history, or open the built-in log viewer.

## 📰 What's New

### v1.2.0 — Full CLI Mode, Built-in Self-Updater, Interactive TUI & Privacy Upgrades

- **Full CLI Mode (`System.CommandLine`):** Added a complete non-interactive CLI alongside the TUI, featuring `download`, `resume`, `config`, `history`, `update`, `about`, and `completion` subcommands, `curl`-style parameter passthrough, shell auto-completion scripts (`PowerShell`, `Bash`, `Zsh`, `Fish`), trilingual localized help/status output, SSH/headless config editor fallback, and cross-platform non-zero exit codes. See [CLI Command Usage Guide](doc/cli-usage.md).
- **Built-in Update Checker & Markdown Release Notes:** Added GitHub Releases update checking (`SemVerVersion`, `AppVersionResolver`), platform-specific asset matching, expected SHA-256 hash handoff for verified update downloads, an `htop`-style `UpdateScreen` integrated into Home & About, and a zero-dependency `TerminalMarkdownRenderer` supporting GFM styles, alerts, and clickable OSC 8 links.
- **TUI Interaction, Settings Tabs & Clipboard Prefill:** Redesigned `SettingsScreen` with `htop` category tabs and a minimalist form layout; added cross-platform mouse hover tracking and taskbar/tab hover highlights across full-screen views; added dynamic terminal tab titles, startup clipboard URL prefill with lightweight `HEAD` downloadable probing, privacy notice bar, mouse onboarding hint with clickable resume arrows, macOS `Command+` shortcut labels, and alternate-screen scrollback artifact prevention.
- **Privacy Masking, HTML Guard & Probing Resilience:** Added a synced `Mask Data` (`Yes`/`No`) toggle on Home and Confirm taskbars to redact signed URL query parameters and credentials; added MIME and payload-based HTML webpage detection with warning diagnostics in Confirm, Summary, History, and Logs; added incomplete signed CDN URL detection in probe advice and `HEAD` `400`/`403`/`404` fallback to `GET Range 0-0`.
- **Fallback Naming & Network Fixes:** Exposed `FallbackFileNameStrategy` options in `.jsonc` settings mapped cleanly to `DownloadOption`; added macOS `IP_BOUND_IF` TUN bypass in `DirectNetworkConnector`; fixed connection telemetry to avoid reporting local proxy IPs and loopback RTTs.
- **Build, Tests & Packaging:** Migrated to `.slnx`, upgraded NuGet packages and MSTest v4 assertions, and verified Unix `.tar.gz` executable bit preservation in CI/Release workflows.

### v1.1.0 — Introducing SwarmShift™, Adaptive Strategies, Cross-Platform UX & Telemetry Upgrade

- **SwarmShift™ Engine Identity:** Officially named the `SuperDownload.Core` engine **SwarmShift™** (*Swarm scheduling, dynamic shifting*), complete with a dual HSL gradient startup banner and dedicated engine metadata in the About & Diagnostics screen.
- **Adaptive Download Strategies (`DownloadStrategy`):** Added `Auto`, `UltraConservative`, `Conservative`, `Aggressive`, `UltraAggressive`, and `Custom` presets with pre-flight static selection (`DownloadStrategySelector`), runtime automatic tier switching, strategy-aware chunking, resume strategy persistence, and decoupled fault-free latency handling.
- **Concurrency Ceiling & Engine Tuning:** Introduced configurable `globalMaxConcurrencyLimit` (default `64`) and `"auto"` support for `autoMaxConcurrencyCap`, alongside tuning for adaptive chunking, work stealing, hedged requests, and worker pool throttling.
- **HTTP Response Inspector & Robustness:** Captured structured HTTP response headers during probing (and preserved them across resumed downloads) with a new Confirm Screen HTTP Response Details view; added `6xx` status retry handling, improved exception chain formatting, fixed cross-platform invalid filename sanitization, and standardized speed units (`Byte/s`, `KB/s`, `MB/s`, `GB/s`).
- **Cross-Platform Native UX:** Added cross-platform clipboard support (Windows, macOS, Linux), cross-platform native folder picker with inline save-path editing on the confirm screen, cross-platform URL launcher, Windows `PerMonitorV2` DPI awareness, and OSC 9;4 terminal taskbar progress.
- **Visuals, Telemetry & Diagnostics:** Introduced the dual startup HSL gradient banner (180-color wheel), customizable taskbar colors with luminance-based contrast, unified htop performance bar with `detail`/`simple` telemetry modes and narrow-terminal auto-wrapping (so bottom performance, status, and action rows never clip), live **SwarmShift™** strategy display (showing active tier duration in Auto mode or thread range in Manual mode) alongside mirror health/hedge/cooldown metrics, upgraded tabbed About & Diagnostics screen (with wrapped clickable paths, Open Source section, and terminal capability diagnostics including Windows Terminal DefTerm detection), redesigned Summary screen with a top `htop` section tab bar (defaulting to General Summary, with single-column scrolling, diagnostic issue badges, and error details view), bilingual Live Download Telemetry & Parameters Guide (`doc/download-telemetry-guide.md`), and compact `HtopBar` overflow layout fixes.
- **Testing & CI/CD:** Added a comprehensive unit test suite (`SuperDownload.Tests`, 16 test classes / 286 tests, including deterministic `TimeProvider` tests) and GitHub Actions CI & multi-platform Release workflows.

### v1.0.1 — User-Agent & Localization Fixes

- **OS-Aware Browser User-Agent:** Added `DownloadOption.GetDefaultUserAgent()` to automatically detect the host OS (Windows, macOS, or Linux x86_64/aarch64) and select the matching mainstream Chrome `User-Agent` header for better compatibility with servers and mirrors that restrict custom downloaders.
- **Trilingual Error & Log Localization (`en-US` / `zh-CN` / `zh-TW`):** Completed Traditional Chinese (`zh-TW`) translations across Error Advisor, HTTP status descriptions, diagnostic tips, and runtime log events so no language falls back to another.
- **OS & Core Diagnostic Message Localization:** Added localized formatting for `SocketException` / disk-full OS errors and core engine diagnostic logs (chunk retries, read idle timeouts, hedged races, straggler evictions, and HTTPS downgrades) to prevent mismatched language output in the TUI, and removed duplicate `[Chunk #N]` tags in diagnostic log lines.

### v1.0.0 — Initial Release

- **Cross-Platform Support:** Runs across **Windows**, **macOS**, and **Linux** with .NET 11.
- **Core Engine (`SuperDownload.Core`):** Introduced adaptive micro-chunking (1 MB–64 MB auto / 512 KB–64 MB custom), work stealing, hedged requests, Slow Start + AIMD concurrency control, RFC 8305 Happy Eyeballs multi-IP striping, Winsock direct network binding (Windows), Metalink / RFC 6249 mirror discovery, HMAC-SHA256 resumable checkpoints, single-pass multi-hash verification, and a live async token bucket rate limiter.
- **Terminal UI (`SuperDownload.ConsoleApp`):** Launched a zero-dependency ANSI TrueColor TUI with row-level diffing, real-time `▁▂▃▄▅▆▇█` sparkline charts, system metrics dashboard, bilingual Error Advisor, inline speed-limit controls, history manager, built-in log viewer, and native Win32 clipboard integration (Windows).

> For full commit history and older versions, check the [Releases page](https://github.com/OwenCoreX/SuperDownload/releases).