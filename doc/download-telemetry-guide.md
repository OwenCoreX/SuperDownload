# SuperDownload Live Download Telemetry & Parameters Guide

**Language:** English (US) · [简体中文](download-telemetry-guide.zh-CN.md)

This guide explains every metric, badge, and status indicator displayed on SuperDownload's live download screen (`DownloadSessionScreen`), powered by the **SwarmShift™** engine.

> **Tip:** Press `M` during a download to switch between **Detail** mode (full telemetry) and **Simple** mode (compact view). On narrow terminals, the bottom telemetry and action rows automatically wrap onto multiple lines so no metrics are cut off.

---

## 1. Top Metadata Header

The fixed header at the top of the screen summarizes the target file and probe results:

| Field | Example | Meaning |
| --- | --- | --- |
| **File Name** | `Windows11.iso` | Target filename resolved from the URL, `Content-Disposition`, or user override. |
| **File Size** | `8.43 GB` | Total file size reported by the server (`Unknown` if the server omits `Content-Length`). |
| **Resumable** | `Yes` / `No` | Whether the server supports HTTP `Range` requests (`206 Partial Content`) for multi-threading and resume. |
| **Multi-Thread** | `Yes (1100 chunks)` / `No (Single-stream)` | Whether adaptive micro-chunking is active and how many chunks the file was split into. |
| **Proxy** | `http://127.0.0.1:7890` | Active proxy endpoint (shown only when a proxy is configured). |

---

## 2. Live Speed Chart & Progress Area

### Live Speed Chart
Rendered above the progress bar using Unicode blocks (`▁▂▃▄▅▆▇█`), showing recent download throughput over time. It automatically shrinks or hides on short terminal windows.

### Transfer Summary & Segment Progress Bar
- **Spinner**: `⠋` (actively downloading), `‖` (paused), `✓` (completed).
- **Percentage & Size**: Overall completion percentage, downloaded bytes vs. total bytes, real-time speed with bandwidth equivalent (e.g., `137.44 MB/s (1.15 Gbps)`), and estimated time remaining (`ETA`).
- **IDM-Style Segment Bar**:
  - **Dark Green (`█`)**: Chunks already downloaded and flushed to disk.
  - **Bright Green (`█`)**: Chunks currently being downloaded by active workers.
  - **Dark Gray (`░`)**: Chunks still queued and not yet started.

---

## 3. Performance & Resource Monitor Bar

Displays real-time process, disk, and network metrics. In **Simple** mode, only the core meters (`CPU`, `Mem`, `Thr`, `Hnd`, `DiskW`, `GC`) are shown.

| Parameter | Example | Meaning |
| --- | --- | --- |
| **`CPU[...]`** | `CPU[\|\|\| 24.5%]` | Current SuperDownload process CPU usage. Color shifts from **green** (< 50%) → **yellow** (50–79%) → **red** (≥ 80%). |
| **`Mem[...]`** | `Mem[\|\|\| 120M/16G/32G]` | Memory meter formatted as `Process Working Set / System Used / Total System RAM`. Color shifts at 60% (cyan) and 85% (red). |
| **`Thr`** | `Thr: 48` | Total OS threads currently held by the SuperDownload process (including thread pool, I/O, and UI threads). |
| **`Hnd`** | `Hnd: 950` | Open OS handles (Windows) or file descriptors (Linux/macOS), including sockets and file handles. |
| **`GC`** | `GC: 12/3/1 (0.4%)` | **Detail mode:** .NET Garbage Collection counts for `Gen0 / Gen1 / Gen2` followed by GC pause-time percentage. Lower pause % means smoother throughput. |
| **`Alloc`** | `Alloc: 4.2M/s` | **Detail mode:** Managed memory allocation rate per second inside the .NET runtime. |
| **`DiskW`** | `DiskW: 2.1G @ 135M/s (1.5ms)` | Cumulative bytes written to disk, current disk write rate, and (in Detail mode) average disk write I/O latency in milliseconds. |
| **`Free`** | `Free: 250G` | **Detail mode:** Remaining free disk space on the target download drive/partition. |
| **`Net`** | `Net: ▁▂▃▄▅▆▇█ (Avg: 120M/s Peak: 150M/s)` | **Detail mode:** Compact inline speed sparkline alongside session average (`Avg`) and peak (`Peak`) speeds. |

---

## 4. Live Status & SwarmShift™ Telemetry Bar

### Row 1: Scheduler & Worker Pool

| Parameter | Example | Meaning |
| --- | --- | --- |
| **`State`** | `Downloading` / `Paused` | Current task lifecycle state (`Downloading`, `Paused`, `Completed`, `Failed`, `Canceled`). |
| **`Thr(Act, Init)`** | `32(32, 16) [Lock 32/64]` | Worker pool counts formatted as `TotalWorkers(ActiveWorkers, InitialConfiguredWorkers)`. When adaptive concurrency is active, an extra phase badge `[Phase EffectiveMax/MaxCap]` appears (see table below). |
| **`Idle`** | `Idle: 0` | Number of worker slots currently idle (waiting for queued chunks or tail completion). |
| **`Steals`** | `Steals: 15` | Number of times an idle worker proactively stole the remaining range of a slow peer's chunk (**Work Stealing**). |
| **`Hedge`** | `Hedge: 4 (W 2)` | Shown when **Hedged Request Racing** activates on tail stragglers: `4` backup racing requests started, `W 2` means the backup request won the race `2` times. |
| **`Chunks`** | `Chunks: 950/1100` | Completed chunks out of total chunks. |
| **`Lim:`** | `Lim: 50.00 MB/s` | Shown when a live download speed limit is active (press `L` to adjust or set `0` for unlimited). |
| **`W:`** | `W: 8.0M/s~25.0M/s` | **Detail mode:** Speed spread across active workers (`SlowestWorker ~ FastestWorker`), useful for spotting uneven CDN edges or stragglers. |
| **`Slow:`** | `Slow: #1099 (1.0M)` | **Detail mode (≥ 90% progress):** Highlights the slowest active tail chunk index (`#1099`) and its remaining bytes so you can see what is holding up completion. |

#### Adaptive Concurrency Phase Badges (`[Phase EffMax/MaxCap]`)

| Badge | Phase | Meaning |
| --- | --- | --- |
| **`SS`** | Slow Start | Ramping up active workers rapidly after download start to probe available bandwidth. |
| **`Probe`** | Probing | Incrementally testing higher concurrency (AIMD additive increase) to find the throughput sweet spot. |
| **`Lock`** | Locked | Throughput has stabilized at the optimal concurrency plateau; worker count is held steady. |
| **`Throt`** | Throttled | Backpressure detected (rate limits, timeouts, or throughput drop); concurrency is reduced to stabilize the transfer. |

---

### Row 2: Network, Connections & Integrity *(Detail Mode)*

| Parameter | Example | Meaning |
| --- | --- | --- |
| **`Conn`** | `Conn: 16/1100 (98%)` | `NewConnections / TotalRequests (ReuseRate%)`. High reuse % means HTTP keep-alive / multiplexing is working efficiently with minimal TCP/TLS handshake overhead. |
| **`RTT`** | `RTT: 32ms (±5ms)` | Smoothed round-trip time to the server and jitter (`±ms`). Turns yellow when latency ≥ 250 ms. |
| **Endpoint & Route** | `203.0.113.42 (Cloudflare) Direct` | Resolved remote IP address, detected CDN/server hint (when available), and route mode (`Direct` or proxy). |
| **`Retry`** | `Retry: 2 (TO:2)` | Total retry count and categorized breakdown: `429` (rate limited), `503` (service unavailable), `TO` (timeout), `RST` (connection reset), `Oth` (other transient errors). |
| **`ChanQ`** | `ChanQ: 420` | Number of chunks currently queued in the internal scheduler channel waiting to be claimed by workers. |
| **Integrity Badge** | `SHA256 Pending` / `Verified` / `Mismatch` | Shown when an expected checksum was supplied or auto-discovered (e.g., via headers or `.sha256` sidecar) to indicate verification status. |

---

### Row 3: Health, HTTP & TLS

| Parameter | Example | Meaning |
| --- | --- | --- |
| **Health** | `OK` / `1W` / `2E` | Session health indicator: `OK` (no issues), `NW` (warning count), `NE` (error count). |
| **HTTP Status** | `HTTP 206 Partial Content` | Most recent HTTP response status code from the server (`206` is normal for multi-threaded range downloads; `200` for single-stream; `429`/`503` indicates server backpressure). |
| **HTTP Version** | `HTTP/2` / `HTTP/3` / `HTTP/1.1` | Negotiated HTTP protocol version. |
| **TLS Info** | `TLS 1.3 AES_256_GCM_SHA384` | Active transport encryption protocol and negotiated cipher suite (or `TLS 1.3 (QUIC)` for HTTP/3, or `No TLS` for plain HTTP). |

---

### Row 4: Location, SwarmShift™ Strategy & Mirrors *(Detail Mode)*

| Parameter | Example | Meaning |
| --- | --- | --- |
| **`Loc`** | `Loc: Nanjing, Jiangsu, China` | Resolved geographic location of the remote server/edge node (`Unknown` if GeoIP lookup is unavailable). |
| **`Strategy`** | `Strategy: SwarmShift Auto (Aggressive \| 1m23s)` | Active **SwarmShift™** engine mode (`Auto` or `Manual`), current strategy tier (`Conservative`, `Balanced`, `Aggressive`, `Custom`), and either elapsed time in the current tier (Auto mode) or configured thread range (Manual mode). |
| **Strategy Status Tags** | `↓Throttle 12s` / `↓Throttled` / `↓Downgraded` | Appears next to Strategy when SwarmShift™ enters rate-limit cooldown (`↓Throttle Xs`), throttles concurrency (`↓Throttled`), or automatically shifts down to a safer tier (`↓Downgraded`). |
| **`Mirrors`** | `Mirrors: 3/3 OK` | Shown when multiple mirror URLs (e.g., Metalink or user-supplied mirrors) are active, displaying `HealthyMirrors / TotalMirrors`. |

---

## 5. Bottom Interactive Action Bar

All bottom bar actions support both **keyboard shortcuts** and **mouse clicks**:

| Key | Action | Description |
| --- | --- | --- |
| **`P`** | Pause / Resume | Gracefully pauses or resumes the active download. |
| **`B`** | Back (Keep) | Returns to the Download Center while keeping the task running in the background. |
| **`C`** | Cancel | Cancels the current download task. |
| **`E`** | Expand Logs | Opens the full-screen scrollable event log viewer. |
| **`L`** | Limit | Opens an inline live speed-limit prompt (e.g., `10M`, `500K`, `100Mbps`, or `0` to disable). |
| **`M`** | Telemetry: Detail / Simple | Toggles between the full Detail telemetry dashboard and the compact Simple view. |
