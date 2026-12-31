# SuperDownload 下载界面参数与遥测指标说明

**语言：** 简体中文 · [English (US)](download-telemetry-guide.md)

本文档详细介绍 SuperDownload 下载进行中界面（`DownloadSessionScreen`，由 **SwarmShift™** 引擎驱动）展示的每一项参数、图标与状态标签的含义。

> **提示：** 下载过程中按 `M` 可在 **详细(Detail)** 与 **简洁(Simple)** 遥测视图(Telemetry View)之间实时切换。在较窄的终端窗口下，底部性能栏、状态栏与快捷键栏会自动换行(Auto-Wrap)，不会截断尾部信息。

---

## 1. 顶部元数据栏(Metadata Header)

屏幕最上方固定显示当前下载任务的基本探测(Probe)信息：

| 字段 | 示例 | 含义 |
| --- | --- | --- |
| **文件名(File Name)** | `Windows11.iso` | 从 URL、`Content-Disposition` 响应头或用户自定义解析出的目标文件名。 |
| **文件大小(File Size)** | `8.43 GB` | 服务器返回的资源总大小（若服务器未返回 `Content-Length` 则显示未知）。 |
| **断点续传(Resumable)** | `是` / `否` | 服务器是否支持 HTTP `Range` 分片请求（`206 Partial Content`），决定能否多线程分块与断点续传。 |
| **多线程(Multi-Thread)** | `是 (1100 块)` / `否 (单流)` | 是否启用自适应微分块(Adaptive Micro-Chunking)多线程下载，以及当前任务划分的总分块(Chunk)数。 |
| **代理(Proxy)** | `http://127.0.0.1:7890` | 当前使用的代理地址（仅在配置了代理时显示）。 |

---

## 2. 实时速率图(Speed Chart)与进度区

### 实时速率图(Live Speed Chart)
位于进度条上方，使用 Unicode 方块字符（`▁▂▃▄▅▆▇█`）绘制近期下载吞吐量(Throughput)曲线。当终端高度较小时会自动缩小或隐藏，以优先保证日志与底部状态可见。

### 传输摘要与分段进度条(Segment Progress Bar)
- **动态指示符(Spinner)**：`⠋`（下载中）、`‖`（已暂停）、`✓`（已完成）。
- **百分比与速率**：总完成百分比、已下载 / 总大小、实时下载速度与等效带宽(Bandwidth)（如 `137.44 MB/s (1.15 Gbps)`）以及预计剩余时间(`ETA`)。
- **IDM 风格分段进度条**：
  - **深绿色(`█`)**：已下载完成并落盘(Flushed to Disk)的分块。
  - **亮绿色(`█`)**：当前有活跃工作线程(Active Worker)正在下载的分块。
  - **深灰色(`░`)**：尚未开始的待下载分块(Queued Chunk)。

---

## 3. 性能与系统资源监视栏(Performance Monitor)

实时展示进程 CPU、内存、磁盘写入与网络概览。在 **简洁(Simple)** 模式下，仅显示核心仪表条(Meter)与计数（`CPU`、`Mem`、`Thr`、`Hnd`、`DiskW`、`GC`）。

| 参数 | 示例 | 含义 |
| --- | --- | --- |
| **`CPU[...]`** | `CPU[\|\|\| 24.5%]` | 当前 SuperDownload 进程的 CPU 占用率(CPU Usage)。颜色随负载变化：**绿**（< 50%）→ **黄**（50–79%）→ **红**（≥ 80%）。 |
| **`Mem[...]`** | `Mem[\|\|\| 120M/16G/32G]` | 内存仪表条，格式为 `本进程工作集(Working Set) / 系统已用内存(System Used) / 系统总内存(Total RAM)`。超过 60% 变青色，超过 85% 变红色。 |
| **`Thr`** | `Thr: 48` | SuperDownload 进程当前持有的操作系统总线程数(OS Threads)，包含线程池(Thread Pool)、网络 I/O 与 UI 线程。 |
| **`Hnd`** | `Hnd: 950` | 进程当前打开的系统句柄数(Handles，Windows)或文件描述符数(File Descriptors，Linux/macOS)，包括套接字(Socket)与文件句柄。 |
| **`GC`** | `GC: 12/3/1 (0.4%)` | **详细模式：** .NET 垃圾回收(Garbage Collection)各代触发次数 `Gen0 / Gen1 / Gen2` 及 GC 暂停时间占比(Pause Ratio)。暂停占比越低说明吞吐越平滑。 |
| **`Alloc`** | `Alloc: 4.2M/s` | **详细模式：** .NET 运行时每秒托管内存分配速率(Managed Allocation Rate)。 |
| **`DiskW`** | `DiskW: 2.1G @ 135M/s (1.5ms)` | 累计写入磁盘总量(Disk Write)、当前实时磁盘写入速率，以及（详细模式下）平均磁盘写 I/O 延迟(I/O Latency，单位毫秒)。 |
| **`剩余(Free)`** | `剩余: 250G` | **详细模式：** 目标保存路径所在磁盘分区的当前可用剩余空间(Free Disk Space)。 |
| **`Net`** | `Net: ▁▂▃▄▅▆▇█ (Avg: 120M/s Peak: 150M/s)` | **详细模式：** 紧凑型近期速率迷你图(Sparkline)，以及本次会话的平均速率(`Avg`)与峰值速率(`Peak`)。 |

---

## 4. 实时状态与 SwarmShift™ 遥测栏(Telemetry Bar)

### 第 1 行：调度器(Scheduler)与工人线程池(Worker Pool)

| 参数 | 示例 | 含义 |
| --- | --- | --- |
| **`状态(State)`** | `下载中` / `已暂停` | 当前任务生命周期状态（下载中、已暂停、已完成、失败、已取消）。 |
| **`线程(活跃, 原始)`** | `32(32, 16) [Lock 32/64]` | 格式为 `当前总线程数(活跃下载线程数, 初始配置线程数)`。启用自适应并发(Adaptive Concurrency)时，后方会附带阶段徽标 `[阶段 当前并发上限/最大并发上限]`（见下表）。 |
| **`空闲(Idle)`** | `空闲: 0` | 当前处于空闲等待状态的工作线程数（如等待队列分配或收尾阶段）。 |
| **`窃取(Steals)`** | `窃取: 15` | **工作窃取(Work Stealing)** 累计次数——空闲线程从慢速线程手中动态接管剩余分块区间的次数。 |
| **`对冲(Hedge)`** | `对冲: 4 (胜 2)` | 当末尾慢块触发 **对冲备份竞速(Hedged Request Racing)** 时显示：已发起 `4` 次备份竞速请求，其中备份连接抢先完成（胜出）`2` 次。 |
| **`分块(Chunks)`** | `分块: 950/1100` | 已完成分块数 / 总分块数。 |
| **`限速(Limit):`** | `限速: 50.00 MB/s` | 开启实时限速(Live Speed Limit)时显示当前限速值（按 `L` 可随时调整，输入 `0` 取消限速）。 |
| **`W:`** | `W: 8.0M/s~25.0M/s` | **详细模式：** 活跃线程间的速度分布区间（`最慢线程 ~ 最快线程`），便于观察边缘节点(Edge Node)速度是否均衡或存在拖尾慢连接(Straggler)。 |
| **`Slow:`** | `Slow: #1099 (1.0M)` | **详细模式（进度 ≥ 90% 时显示）：** 标出当前最慢的收尾分块(Tail Straggler)编号（`#1099`）及其剩余字节数，方便定位收尾耗时原因。 |

#### 自适应并发阶段徽标(`[阶段 当前上限/最大上限]`)

| 徽标 | 阶段名称 | 含义 |
| --- | --- | --- |
| **`SS`** | 慢启动(Slow Start) | 下载刚开始时快速爬坡提升并发数，以迅速探测链路可用带宽。 |
| **`Probe`** | 探测(Probing) | 按加性增/乘性减(`AIMD`)机制温和试探更高并发，寻找吞吐量最佳平衡点。 |
| **`Lock`** | 锁定(Locked) | 吞吐量已趋于稳定并到达最优平台期(Plateau)，保持当前并发稳定下载。 |
| **`Throt`** | 限流退避(Throttled) | 检测到服务端背压(Backpressure，如限流、超时或吞吐下降)，主动收缩并发以恢复稳定。 |

---

### 第 2 行：网络连接、重试与完整性 *（详细模式）*

| 参数 | 示例 | 含义 |
| --- | --- | --- |
| **`Conn`** | `Conn: 16/1100 (98%)` | 格式为 `新建连接数(New Connections) / 总请求数(Total Requests) (连接复用率 Reuse Rate%)`。复用率越高，说明长连接(Keep-Alive) / 多路复用(Multiplexing)效率越高，握手开销越小。 |
| **`RTT`** | `RTT: 32ms (±5ms)` | 到目标服务器的平滑往返延迟(Round-Trip Time)及网络抖动(Jitter，`±ms`)。当延迟 ≥ 250 ms 时高亮为黄色。 |
| **节点与路由(Endpoint & Route)** | `203.0.113.42 (Cloudflare) Direct` | 解析出的远端服务器 IP、识别到的内容分发网络(`CDN`) / 服务端特征（如有）以及连接路由（`Direct` 直连或代理）。 |
| **`Retry`** | `Retry: 2 (TO:2)` | 累计重试(Retry)次数与分类明细：`429`（触发限流 Rate Limit）、`503`（服务不可用 Service Unavailable）、`TO`（超时 Timeout）、`RST`（连接重置 Connection Reset）、`Oth`（其他瞬时错误 Other）。 |
| **`ChanQ`** | `ChanQ: 420` | 调度器内部通道(`System.Threading.Channels`)中当前排队等待线程领取的分块数量(Queued Chunks)。 |
| **完整性徽标(Integrity Badge)** | `SHA256 Pending` / `Verified` / `Mismatch` | 当任务存在预期哈希(Expected Checksum，如响应头或外部校验值)时，实时显示校验状态（待校验 / 已通过 / 不匹配）。 |

---

### 第 3 行：健康状态、HTTP 与 TLS

| 参数 | 示例 | 含义 |
| --- | --- | --- |
| **健康状态(Health)** | `正常` / `1 警告` / `2 错误` | 当前下载会话的诊断健康度：无异常显示 `正常(OK)`，发生警告(Warning)或错误(Error)时显示对应计数。 |
| **HTTP 状态码(HTTP Status)** | `HTTP 206 Partial Content` | 最近一次服务端响应的 HTTP 状态码（多线程分块正常为 `206`，单流为 `200`，出现 `429`/`503` 说明服务端存在限流或过载）。 |
| **HTTP 协议(HTTP Version)** | `HTTP/2` / `HTTP/3` / `HTTP/1.1` | 当前连接实际协商使用的 HTTP 协议版本。 |
| **TLS 加密(TLS Info)** | `TLS 1.3 AES_256_GCM_SHA384` | 当前传输层安全协议(`TLS`)版本与密码套件(Cipher Suite)；HTTP/3 显示 `TLS 1.3 (QUIC)`，明文 HTTP 显示 `No TLS`。 |

---

### 第 4 行：服务器位置、SwarmShift™ 策略与镜像 *（详细模式）*

| 参数 | 示例 | 含义 |
| --- | --- | --- |
| **`位置(Location)`** | `位置: Nanjing, Jiangsu, China` | 远端服务器或 CDN 边缘节点的地理归属位置(GeoIP Location，无法解析时显示 `未知(Unknown)`)。 |
| **`策略(Strategy)`** | `策略: SwarmShift 自动 (激进, Aggressive \| 1m23s)` | 当前 **SwarmShift™** 引擎模式（`自动 Auto` / `手动 Manual`）、生效档位（`保守 Conservative` / `均衡 Balanced` / `激进 Aggressive` / `自定义 Custom`），自动模式附带当前档位持续时长，手动模式附带线程范围。 |
| **策略动态标签(Strategy Tags)** | `↓限流退避 12s` / `↓限流降速` / `↓已降档` | 当引擎触发限流冷却倒计时(Cooldown，`↓限流退避 Xs`)、进入限流收缩(Throttled，`↓限流降速`)或自动降档保护(Downgraded，`↓已降档`)时显示在策略后方。 |
| **`镜像(Mirrors)`** | `镜像: 3/3 可用` | 启用多镜像源(Multi-Mirror，如 Metalink 或多镜像地址)下载时，显示 `健康可用镜像数 / 总镜像数`。 |

---

## 5. 底部交互功能栏(Action Bar)

底部 `htop` 风格操作栏同时支持 **键盘快捷键(Keyboard Shortcuts)** 与 **鼠标点击(Mouse Clicks)**：

| 快捷键 | 功能 | 说明 |
| --- | --- | --- |
| **`P`** | 暂停 / 继续(Pause / Resume) | 平滑暂停或恢复当前下载任务。 |
| **`B`** | 挂起返回(Back / Keep) | 保持当前下载在后台运行，返回下载中心主界面。 |
| **`C`** | 取消(Cancel) | 取消当前下载任务。 |
| **`E`** | 展开日志(Expand Logs) | 打开全屏可滚动的完整实时事件日志查看器(Log Viewer)。 |
| **`L`** | 限速(Speed Limit) | 在底部弹出实时限速输入框（支持 `10M`、`500K`、`100Mbps`，输入 `0` 取消限速）。 |
| **`M`** | 遥测: 详细 / 简洁(Telemetry Mode) | 在详细遥测视图与简洁视图之间一键切换。 |
