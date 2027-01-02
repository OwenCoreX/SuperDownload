# SwarmShift™ 机制与分层管家架构详解

**语言：** 简体中文 · [English (US)](swarmshift-architecture.md)

> **SwarmShift™** —— *蜂群调度，动态换挡：连接如蜂群扑向文件，分块在空闲者之间实时转移，激进程度随网络状况自动升降。*

本文档系统介绍 `SuperDownload.Core` 内置 **SwarmShift™** 下载引擎的 **5 层协作机制** 与 **4 大核心调度管家 + 4 大协同专业管家**。

---

## 目录

1. [核心设计理念](#1-核心设计理念)
2. [五层机制总览](#2-五层机制总览)
3. [核心调度四管家](#3-核心调度四管家)
4. [四大协同专业管家](#4-四大协同专业管家)
5. [六档下载策略参数对照](#5-六档下载策略参数对照)
6. [各层与管家的协作时序](#6-各层与管家的协作时序)

---

## 1. 核心设计理念

**SwarmShift™** 由两个相互咬合的核心思想驱动：

- **Swarm（蜂群协同并发）**
  - **自适应微切片 (`AdaptiveMicroChunkingStrategy`)**：按文件大小与当前策略自动决定分块粒度，避免小文件线程吃不饱、大文件碎片与请求头过多。
  - **工作窃取 (`Work Stealing`)**：空闲 Worker 主动从慢速分块的剩余字节区间中“窃取”一半工作量，彻底消除传统多线程“卡在 99%”的尾块拖慢。
  - **尾请求对冲 (`Hedged Requests`)**：在收尾阶段对掉队分块发起并发对冲竞速，先完成者胜出并取消慢速副本。
  - **多源与多 IP 条带化 (`MirrorSourceManager` + `HappyEyeballsConnector`)**：自动将并发连接铺开到多个镜像源和多个 CDN 边缘 IP，突破单 IP 限速。

- **Shift（动态智能换挡）**
  - **外层宏观策略换挡 + 内层微观 AIMD 并发控制 + 瞬时限流熔断**：起跑前根据客观物理指标预判初始档位，下载过程中每 14 秒评估一次宏观策略升降档，同时以秒级窗口执行慢启动（`SlowStart` / HyStart）、拥塞探测（`Probing`）、稳态锁档（`Locked` / ProbeBW）与过载回退（`Throttled`）。

---

## 2. 五层机制总览

```mermaid
flowchart TD
    L1["Layer 1: 探测与策略预判层<br/>(HttpHeadRequest · DownloadStrategySelector)"]
    L2["Layer 2: 多源与多 IP 网络调度层<br/>(MirrorSourceManager · HappyEyeballsConnector · DirectNetworkConnector)"]
    L3["Layer 3: 微切片与蜂群调度层<br/>(AdaptiveMicroChunkingStrategy · DownloadJobTracker · WorkerPoolScheduler)"]
    L4["Layer 4: 动态换挡与流控反馈层<br/>(Strategy · Adaptive AIMD · Throttle · TokenBucketRateLimiter)"]
    L5["Layer 5: 传输、无锁落盘与持久化校验层<br/>(ChunkDownloader · DownloadEngine · DownloadCheckpointManager · MultiHashCalculator)"]

    L1 --> L2 --> L3 --> L4 --> L5
    L5 -. "RTT / 吞吐量 / 429·503 / 重试遥测反馈" .-> L4
    L4 -. "动态调整并发上限、策略档位与节点冷却" .-> L3
    L4 -. "边缘 IP 与镜像源健康度衰减/冷却" .-> L2
```

### 各层职责说明

| 层级 | 核心组件 | 职责说明 |
| :--- | :--- | :--- |
| **Layer 1**<br/>探测与策略预判层 | `HttpHeadRequest`<br/>`DownloadStrategySelector`<br/>`MetalinkMirrorExtractor`<br/>`ExpectedHashExtractor` | 探测文件大小、`Range` 支持、`ETag`/`Last-Modified`、镜像源与期望哈希；基于客观延迟（RTT/TTFB）、文件大小与本地/私网边界预判初始策略档位。 |
| **Layer 2**<br/>多源与多 IP 网络调度层 | `MirrorSourceManager`<br/>`HappyEyeballsConnector`<br/>`DirectNetworkConnector` | 管理主源与 RFC 6249 / Metalink 镜像源；通过 RFC 8305 IPv4/IPv6 双栈竞速与多 IP CDN 条带化健康池分散连接；支持 `Direct` 模式物理网卡绑定绕过代理/TUN。 |
| **Layer 3**<br/>微切片与蜂群调度层 | `AdaptiveMicroChunkingStrategy`<br/>`DownloadJobTracker`<br/>`WorkerPoolScheduler` | 将文件切分为自适应微块并投递至无锁队列（不支持 `Range` 或未知大小则降级为单流）；协调空闲 Worker 进行工作窃取（Work Stealing）、尾块对冲竞速（Hedged Requests）与相对慢速淘汰（Straggler Eviction）。 |
| **Layer 4**<br/>动态换挡与流控反馈层 | `WorkerPoolScheduler.Strategy`<br/>`WorkerPoolScheduler.Adaptive`<br/>`WorkerPoolScheduler.Throttle`<br/>`TokenBucketRateLimiter` | 执行宏观策略自动升降档、微观 AIMD 并发爬坡与回退、429/503 冷却与动态低速熔断，以及全局异步令牌桶热更新限速。 |
| **Layer 5**<br/>传输、落盘与持久化校验层 | `ChunkDownloader`<br/>`RetryPolicyHelper`<br/>`DownloadEngine`<br/>`DownloadCheckpointManager`<br/>`MultiHashCalculator` | 复用 `ArrayPool<byte>` 缓冲流式读取与 HTTP/2→1.1 自动降级重试；通过 `RandomAccess.WriteAsync` 无锁随机写盘；原子保存带 HMAC-SHA256 防篡改签名的断点快照，并在完成后单次读取并行校验多算法哈希。 |

---

## 3. 核心调度四管家

在并发与策略控制层面（`DownloadStrategySelector` + `WorkerPoolScheduler` 内部），SwarmShift™ 由 **4 位职责严格解耦的调度管家（1 号 ~ 4 号管家）** 分工协作，避免“误判重连”或“双重砍并发”：

| 编号 | 管家名称 | 代码位置 | 触发时机与核心职责 |
| :---: | :--- | :--- | :--- |
| **1 号管家** | **起跑前静态策略预判管家** | `DownloadStrategySelector`<br/>(`SelectInitialStrategy`) | **起跑前执行一次**：当模式为 `Auto` 时，按严格优先级预判初始档位：<br/>1. 不支持 `Range` 或文件 `< 10 MB` → `UltraConservative`；<br/>2. 延迟缺失/无效 → 中性回退 `Conservative`；<br/>3. 回环/私网/链路本地且延迟 `<= 15 ms` 且文件 `>= 50 MB` → `UltraAggressive`；<br/>4. 延迟 `<= 80 ms` 且 `>= 50 MB` → `Aggressive`（公网最高封顶于此）；<br/>5. 中延迟（`80 ~ 200 ms`）→ `Conservative`；高延迟（`> 200 ms`）→ `UltraConservative`。 |
| **2 号管家** | **外层宏观策略换挡管家** | `WorkerPoolScheduler.Strategy.cs`<br/>(`EvaluateAutoStrategy`) | **运行期每 14 秒评估一次（切换冷却 18 秒）**：仅在 `Auto` 模式下工作，负责在 `UltraConservative` ↔ `Conservative` ↔ `Aggressive` 之间升降档（出于安全封顶，**永不自动升至 `UltraAggressive`**）：<br/>• **硬限流降档**：窗口内出现 HTTP `429` / `6xx` / `ENHANCE_YOUR_CALM`，立即降一档；<br/>• **软故障降档**：窗口内累计 `>= 2` 次 `503` / 超时 / 连接重置 / 低速熔断，降一档（若 4 号管家已砍过并发，则执行 `ClampAfterThrottle` 仅收紧上限不重复砍半；否则按 `0.65x` 平滑降步）；<br/>• **健康升档**：无错误、延迟未膨胀且单 Worker 吞吐 `> 1 MB/s` 或整体增速 `>= 1.25x`（且 `>= 512 KB/s`），平滑升档。 |
| **3 号管家** | **内层微观 AIMD 并发管家** | `WorkerPoolScheduler.Adaptive.cs`<br/>(`TickAdaptiveController`) | **高频动态微调（先经历握手冷静期，再进入稳态采样窗口）**：维护五种状态机相位（`Disabled` / `SlowStart` / `Probing` / `Locked` / `Throttled`）：<br/>• **慢启动 (`SlowStart` + HyStart)**：吞吐提升 `>= 12%` 且 RTT 余量健康时成步长爬坡；<br/>• **探测 (`Probing`)**：试探性加并发，有效则保留，拥塞则回退；<br/>• **锁档 (`Locked` + ProbeBW)**：稳定在最优并发附近，每隔 15 秒尝试一次向上探针；<br/>• **相对慢速淘汰 (`EvaluateRelativeStragglers`)**：当某活跃 Worker 连续两次速率 `< 全局中位数 × 25%` 且剩余 `>= 1 MB` 时，温和断开重连至更快节点，**不计入错误重试、不触发降并发**。 |
| **4 号管家** | **瞬时限流与熔断管家** | `WorkerPoolScheduler.Throttle.cs`<br/>(`NotifyRateLimited` / `NotifyServerOverloaded`) | **事件驱动毫秒级响应**：<br/>• **HTTP 429 / 503 紧急制动**：立即将并发减半/回退至安全下限，遵循服务端 `Retry-After`（无响应头时采用指数退避冷却），并向所有在途请求广播等待信号；<br/>• **动态低速熔断 (`GetEffectiveLowSpeedThresholdBps`)**：按 `min(配置上限, 全局速率 / 活跃数 × 20%)`（下限 `1024 B/s`）动态识别真僵尸连接并重连，避免弱网高并发下误杀正常分块。 |

---

## 4. 四大协同专业管家

除了核心调度的四位管家外，`SuperDownload.Core` 还由 **4 个垂直领域的专业管家** 负责执行、网络、限速与持久化保障：

1. **分块与蜂群协同管家 (`AdaptiveMicroChunkingStrategy` + `DownloadJobTracker`)**
   - 根据文件大小与策略自动切分微块（默认上下界 `512 KB ~ 128 MB`，支持用户配置 `512 KB ~ 64 MB`）。
   - 追踪每个在途分块的字节进度与生命周期；空闲 Worker 通过 `TryStealChunk` 从慢块窃取一半剩余区间，并在尾块阶段通过 `TryAcquireHedgedTask` 发起对冲竞速。

2. **多源与多 IP 路由管家 (`MirrorSourceManager` + `HappyEyeballsConnector` + `DirectNetworkConnector`)**
   - `MirrorSourceManager` 按 `EMA 吞吐量 / (在途并发数 + 1)` 选出最优源，失败冷却 `5s`、429 限流冷却 `10s`（上限 `15s`）并将估算速度衰减为 `0.7x`。
   - `HappyEyeballsConnector` 实现 RFC 8305 双栈交错竞速（`50 ms` 双栈错峰 / `250 ms` 后续候选间隔），按主机维护边缘 IP 健康池，结合连接 RTT、实时 EMA 吞吐与租约数实现多 IP CDN 条带化。
   - `DirectNetworkConnector` 在 `Direct` 模式下将套接字绑定至物理网卡（Windows `IP_UNICAST_IF` / macOS `IP_BOUND_IF`；Linux 因权限限制静默降级为禁用代理直连），并在检测到 Fake-IP (`198.18.0.0/15`) 时直连 DNS 获取真实公网 IP。

3. **全局令牌桶限速管家 (`TokenBucketRateLimiter`)**
   - 所有分块 Worker 与单流下载共享同一异步令牌桶；支持运行时通过 TUI 快捷键无阻塞热更新限速值，并立即唤醒等待中的协程。

4. **断点续传与防篡改校验管家 (`DownloadCheckpointManager` + `DownloadEngine` + `MultiHashCalculator`)**
   - `DownloadEngine` 在 `*.superdownload.downloading` 临时文件上执行异步无锁 `RandomAccess.WriteAsync`。
   - `DownloadCheckpointManager` 原子落盘 `*.superdownload.downloading.json`，内置 **HMAC-SHA256 完整性签名**，配合 `ETag` / `Last-Modified` 校验防止缓存篡改或远端文件变更导致损坏。
   - 下载完成后由 `MultiHashCalculator` 借助 `ArrayPool<byte>` 单次读取磁盘即可并行完成多算法哈希校验。

---

## 5. 六档下载策略参数对照

| 策略档位 | 初始并发 | 慢启动初值 | 自适应上限 | 最大分块 | 工作窃取 | 尾请求对冲 | 最低分块限速 |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **`Auto`** | 动态预判 | 动态 | 动态 | 动态 | 动态 | 动态 | 动态 |
| **`UltraConservative`** | `4` | `2` (禁用自适应) | `4` | `128 MB` | 关闭 | 关闭 | `0` (仅真假死超时) |
| **`Conservative`** | `8` | `4` | `12` | `64 MB` | 开启 (`>= 2 MB`) | 开启 (1 副本, 延迟 6s) | `16 KB/s` |
| **`Aggressive`** | `16` | `12` | `64` | `32 MB` | 开启 (`>= 1 MB`) | 开启 (2 副本, 延迟 3s) | `32 KB/s` |
| **`UltraAggressive`** | `32` | `24` | `64` | `16 MB` | 开启 (`>= 512 KB`) | 开启 (3 副本, 延迟 2s) | `64 KB/s` |
| **`Custom`** | 用户配置 | 用户配置 | 用户配置 | 用户配置 | 用户配置 | 用户配置 | 用户配置 |

> **全局并发硬上限**：无论策略或自适应上限如何设置，均受 `DownloadOption.MaxSupportedConcurrency`（默认配置上限 `64`）与用户设置的 `globalMaxConcurrencyLimit` 约束，以防止 TCP 拥塞退避、磁盘随机写 I/O 争用与 GC 开销。

---

## 6. 各层与管家的协作时序

1. **起跑阶段**：`HttpHeadRequest` 探测目标资源 → **1 号管家 (`DownloadStrategySelector`)** 选定初始策略档位 → `AdaptiveMicroChunkingStrategy` 切分微块 → `DownloadEngine` 预分配临时文件并加载/创建 `DownloadCheckpointManager` 断点快照。
2. **蜂群并发阶段**：`WorkerPoolScheduler` 唤醒初始 Worker → **路由管家 (`MirrorSourceManager` + `HappyEyeballsConnector`)** 为每个请求挑选最健康的镜像源与边缘 IP → `ChunkDownloader` 经过 **限速管家 (`TokenBucketRateLimiter`)** 获取令牌后无锁写入磁盘。
3. **动态换挡与自愈阶段**：
   - 若遭遇 `429`/`503`：**4 号管家 (`Throttle`)** 毫秒级减半并发并进入 `Retry-After` 冷却，同时通知 `MirrorSourceManager` / `HappyEyeballsConnector` 冷却故障源/IP；
   - 若网络平稳或缓慢波动：**3 号管家 (`Adaptive AIMD`)** 持续在 `SlowStart → Probing → Locked` 间微调并发，并通过相对慢速淘汰温和替换拖后腿连接；
   - 每隔 14 秒：**2 号管家 (`Strategy`)** 汇总窗口错误率与单 Worker 吞吐，决定是否宏观升降档；
   - 进入尾盘阶段：`DownloadJobTracker` 自动触发 **工作窃取** 与 **尾请求对冲竞速**，加速最后几个分块收口。
4. **收尾校验阶段**：所有分块落盘完成后，原子重命名临时文件、清理断点文件，并由 `MultiHashCalculator` 完成单次多算法哈希校验。

---

## 相关文档

- [下载界面参数与遥测指标说明](download-telemetry-guide.zh-CN.md) ([English](download-telemetry-guide.md))
- [CLI 命令行使用指南](cli-usage.zh-CN.md) ([English](cli-usage.md))
- [项目主页说明](README.zh-CN.md) ([English](../README.md))
