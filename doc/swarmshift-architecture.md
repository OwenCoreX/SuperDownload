# SwarmShift™ Mechanism & Multi-Layer Manager Architecture

**Language:** English (US) · [简体中文](swarmshift-architecture.zh-CN.md)

> **SwarmShift™** — *Swarm scheduling, dynamic shifting: connections swarm the file, chunks transfer live to idle workers, and aggressiveness adapts automatically to network conditions.*

This document provides a deep dive into the **SwarmShift™** download engine inside `SuperDownload.Core`, covering its **5-Layer Architecture** and **4 Core Scheduling Managers + 4 Supporting Domain Managers**.

---

## Table of Contents

1. [Core Philosophy](#1-core-philosophy)
2. [5-Layer Architecture Overview](#2-5-layer-architecture-overview)
3. [The 4 Core Scheduling Managers](#3-the-4-core-scheduling-managers)
4. [The 4 Supporting Domain Managers](#4-the-4-supporting-domain-managers)
5. [6 Strategy Tiers Reference](#5-6-strategy-tiers-reference)
6. [End-to-End Collaboration Flow](#6-end-to-end-collaboration-flow)

---

## 1. Core Philosophy

**SwarmShift™** is built around two interlocking ideas:

- **Swarm (Collaborative Parallelism)**
  - **Adaptive Micro-Chunking (`AdaptiveMicroChunkingStrategy`)**: Dynamically chooses chunk granularity based on file size and active strategy, avoiding under-utilized threads on small files and excessive header overhead on large files.
  - **Work Stealing**: Idle workers proactively steal half of the remaining byte range from slow chunks, eliminating the classic "stuck at 99%" tail stall.
  - **Hedged Requests**: During the endgame tail phase, the scheduler races concurrent backup requests for straggling chunks; whichever finishes first wins and cancels the slower copy.
  - **Multi-Source & Multi-IP Striping (`MirrorSourceManager` + `HappyEyeballsConnector`)**: Automatically spreads concurrent connections across multiple mirrors and CDN edge IPs to bypass single-IP rate limits.

- **Shift (Dynamic Shifting)**
  - **Macro Strategy Shifting + Micro AIMD Concurrency + Reactive Throttling**: Predicts the initial tier from objective pre-flight metrics, evaluates macro tier upgrades/downgrades every 14 seconds during transfer, and runs a second-level loop of `SlowStart` (HyStart), `Probing`, `Locked` (with periodic `ProbeBW`), and `Throttled` recovery.

---

## 2. 5-Layer Architecture Overview

```mermaid
flowchart TD
    L1["Layer 1: Pre-Flight Probe & Strategy Selection<br/>(HttpHeadRequest · DownloadStrategySelector)"]
    L2["Layer 2: Multi-Source & Multi-IP Network Layer<br/>(MirrorSourceManager · HappyEyeballsConnector · DirectNetworkConnector)"]
    L3["Layer 3: Micro-Chunking & Swarm Scheduling Layer<br/>(AdaptiveMicroChunkingStrategy · DownloadJobTracker · WorkerPoolScheduler)"]
    L4["Layer 4: Dynamic Shifting & Flow Control Layer<br/>(Strategy · Adaptive AIMD · Throttle · TokenBucketRateLimiter)"]
    L5["Layer 5: Transport, Lock-Free Disk I/O & Persistence Layer<br/>(ChunkDownloader · DownloadEngine · DownloadCheckpointManager · MultiHashCalculator)"]

    L1 --> L2 --> L3 --> L4 --> L5
    L5 -. "RTT / Throughput / 429·503 / Retry Telemetry" .-> L4
    L4 -. "Concurrency, Tier & Cooldown Updates" .-> L3
    L4 -. "Health Decay & Cooldown" .-> L2
```

### Layer Responsibilities

| Layer | Key Components | Responsibilities |
| :--- | :--- | :--- |
| **Layer 1**<br/>Pre-Flight Probe & Strategy Selection | `HttpHeadRequest`<br/>`DownloadStrategySelector`<br/>`MetalinkMirrorExtractor`<br/>`ExpectedHashExtractor` | Probes file size, `Range` support, `ETag`/`Last-Modified`, mirrors, and expected hashes; selects the initial strategy tier from objective RTT/TTFB, file size, and LAN/loopback locality. |
| **Layer 2**<br/>Multi-Source & Multi-IP Network Layer | `MirrorSourceManager`<br/>`HappyEyeballsConnector`<br/>`DirectNetworkConnector` | Manages primary + RFC 6249 / Metalink mirrors; spreads connections via RFC 8305 dual-stack racing and Multi-IP CDN Striping; supports physical NIC binding in `Direct` mode to bypass system proxies/TUNs. |
| **Layer 3**<br/>Micro-Chunking & Swarm Scheduling Layer | `AdaptiveMicroChunkingStrategy`<br/>`DownloadJobTracker`<br/>`WorkerPoolScheduler` | Partitions files into adaptive micro-chunks (or falls back to single-stream when size is unknown or `Range` is unsupported); coordinates Work Stealing, tail Hedged Requests, and IDM-style relative straggler eviction. |
| **Layer 4**<br/>Dynamic Shifting & Flow Control Layer | `WorkerPoolScheduler.Strategy`<br/>`WorkerPoolScheduler.Adaptive`<br/>`WorkerPoolScheduler.Throttle`<br/>`TokenBucketRateLimiter` | Drives macro strategy tier shifting, micro AIMD concurrency scaling, 429/503 cooldowns & low-speed circuit breaking, and shared async token-bucket rate limiting. |
| **Layer 5**<br/>Transport, Lock-Free Disk I/O & Persistence Layer | `ChunkDownloader`<br/>`RetryPolicyHelper`<br/>`DownloadEngine`<br/>`DownloadCheckpointManager`<br/>`MultiHashCalculator` | Streams with pooled `ArrayPool<byte>` buffers and HTTP/2→1.1 fallback retries; performs lock-free `RandomAccess.WriteAsync` disk writes; persists atomic HMAC-SHA256 checkpoints and verifies multi-hashes in a single pass. |

---

## 3. The 4 Core Scheduling Managers

Inside concurrency and strategy control (`DownloadStrategySelector` + `WorkerPoolScheduler`), SwarmShift™ delegates decisions to **4 strictly decoupled scheduling managers (Manager #1 – #4)** so transient hiccups are isolated and concurrency is never double-penalized:

| ID | Manager | Implementation | Trigger & Responsibilities |
| :---: | :--- | :--- | :--- |
| **Manager #1** | **Pre-Flight Strategy Selector** | `DownloadStrategySelector`<br/>(`SelectInitialStrategy`) | **Runs once before enqueueing chunks**: When `Auto` is active, evaluates objective physical rules in strict priority order:<br/>1. `Range` unsupported or file `< 10 MB` → `UltraConservative`;<br/>2. Missing/invalid latency → neutral fallback `Conservative`;<br/>3. Loopback/private-LAN with latency `<= 15 ms` and file `>= 50 MB` → `UltraAggressive`;<br/>4. Latency `<= 80 ms` and `>= 50 MB` → `Aggressive` (public-address initial ceiling);<br/>5. Medium latency (`80–200 ms`) → `Conservative`; high latency (`> 200 ms`) → `UltraConservative`. |
| **Manager #2** | **Macro Strategy Shift Manager** | `WorkerPoolScheduler.Strategy.cs`<br/>(`EvaluateAutoStrategy`) | **Evaluates every 14s (18s switch cooldown)**: Active in `Auto` mode, stepping tiers across `UltraConservative` ↔ `Conservative` ↔ `Aggressive` (never auto-upgrades to `UltraAggressive` as a safety cap):<br/>• **Hard rate-limit downgrade**: Steps down immediately on HTTP `429` / `6xx` / `ENHANCE_YOUR_CALM`;<br/>• **Soft-fault downgrade**: Steps down on `>= 2` `503`/timeout/reset/low-speed faults (uses `ClampAfterThrottle` if Manager #4 already cut workers in the same window so concurrency is not slashed twice, otherwise steps down smoothly by `0.65x`);<br/>• **Healthy upgrade**: Steps up when error-free, latency is healthy, and per-worker speed `> 1 MB/s` or aggregate growth `>= 1.25x` (`>= 512 KB/s`). |
| **Manager #3** | **Micro AIMD Concurrency Manager** | `WorkerPoolScheduler.Adaptive.cs`<br/>(`TickAdaptiveController`) | **High-frequency micro-scaling (warmup cooldown + steady-state sampling window)**: Manages 5 phases (`Disabled`, `SlowStart`, `Probing`, `Locked`, `Throttled`):<br/>• **SlowStart (HyStart)**: Ramps up when throughput improves `>= 12%` and RTT headroom remains healthy;<br/>• **Probing**: Tests higher concurrency and retains gains or pulls back on congestion;<br/>• **Locked (ProbeBW)**: Holds optimal concurrency and probes upward every 15s;<br/>• **Relative Straggler Eviction (`EvaluateRelativeStragglers`)**: Softly reconnects active workers running `< 25%` of pool median for 2 consecutive checks (`>= 1 MB` remaining) without counting retries or slashing concurrency. |
| **Manager #4** | **Reactive Throttle & Circuit-Breaker Manager** | `WorkerPoolScheduler.Throttle.cs`<br/>(`NotifyRateLimited` / `NotifyServerOverloaded`) | **Millisecond-level reactive protection**:<br/>• **HTTP 429 / 503 emergency brake**: Immediately halves/rolls back concurrency to a safe floor, honors `Retry-After` (or exponential backoff cooldown), and pauses in-flight requests;<br/>• **Dynamic low-speed circuit breaker (`GetEffectiveLowSpeedThresholdBps`)**: Computes `min(configuredCap, aggregateBps / activeWorkers * 0.20)` (floor `1024 B/s`) to abort true zombie sockets without falsely killing healthy chunks on slow links. |

---

## 4. The 4 Supporting Domain Managers

Alongside the 4 core scheduling managers, `SuperDownload.Core` relies on **4 specialized domain managers** for execution, networking, rate limiting, and persistence:

1. **Chunk & Swarm Coordinator (`AdaptiveMicroChunkingStrategy` + `DownloadJobTracker`)**
   - Splits files into adaptive micro-chunks (default bounds `512 KB – 128 MB`; user-configurable `512 KB – 64 MB`).
   - Tracks per-chunk byte progress and lifecycle; idle workers call `TryStealChunk` to split remaining ranges from slow peers, and `TryAcquireHedgedTask` during the tail phase to race hedged backups.

2. **Multi-Source & Multi-IP Route Manager (`MirrorSourceManager` + `HappyEyeballsConnector` + `DirectNetworkConnector`)**
   - `MirrorSourceManager` picks the best mirror using `EMA throughput / (inFlight + 1)`, applying `5s` failure cooldowns, `10s` rate-limit cooldowns (up to `15s`), and `0.7x` failure speed decay.
   - `HappyEyeballsConnector` implements RFC 8305 dual-stack racing (`50 ms` dual-stack stagger / `250 ms` subsequent candidate delay) with a per-host edge IP health pool tracking connect RTT, live EMA throughput, active leases, and failure cooldowns (`5s–30s`).
   - `DirectNetworkConnector` binds sockets directly to physical NICs in `Direct` mode (Windows `IP_UNICAST_IF` / macOS `IP_BOUND_IF`; Linux gracefully falls back to proxy-disabled direct connections) and bypasses Fake-IP (`198.18.0.0/15`) via direct DNS resolution.

3. **Global Token Bucket Manager (`TokenBucketRateLimiter`)**
   - Shared async token bucket across all chunk workers and single-stream downloads; supports lock-free runtime hot-reloading from TUI shortcuts and immediately wakes waiting tasks.

4. **Checkpoint & Integrity Manager (`DownloadCheckpointManager` + `DownloadEngine` + `MultiHashCalculator`)**
   - `DownloadEngine` performs lock-free asynchronous `RandomAccess.WriteAsync` writes to `*.superdownload.downloading`.
   - `DownloadCheckpointManager` atomically persists `*.superdownload.downloading.json` with an **HMAC-SHA256 integrity signature** and `ETag` / `Last-Modified` validation.
   - `MultiHashCalculator` computes multiple hash algorithms in parallel in a single disk read pass using `ArrayPool<byte>`.

---

## 5. 6 Strategy Tiers Reference

| Strategy | Base Workers | SlowStart Init | Max Adaptive | Max Chunk | Work Stealing | Hedged Requests | Min Chunk Speed |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **`Auto`** | Dynamic | Dynamic | Dynamic | Dynamic | Dynamic | Dynamic | Dynamic |
| **`UltraConservative`** | `4` | `2` (Adaptive Off) | `4` | `128 MB` | Off | Off | `0` (True stall only) |
| **`Conservative`** | `8` | `4` | `12` | `64 MB` | On (`>= 2 MB`) | On (1 copy, 6s delay) | `16 KB/s` |
| **`Aggressive`** | `16` | `12` | `64` | `32 MB` | On (`>= 1 MB`) | On (2 copies, 3s delay) | `32 KB/s` |
| **`UltraAggressive`** | `32` | `24` | `64` | `16 MB` | On (`>= 512 KB`) | On (3 copies, 2s delay) | `64 KB/s` |
| **`Custom`** | User-defined | User-defined | User-defined | User-defined | User-defined | User-defined | User-defined |

> **Global Concurrency Ceiling:** All strategies and adaptive ceilings are bounded by `DownloadOption.MaxSupportedConcurrency` (default `64`) and the user's `globalMaxConcurrencyLimit` to prevent TCP congestion backoff, random-write disk I/O contention, and GC overhead.

---

## 6. End-to-End Collaboration Flow

1. **Pre-Flight**: `HttpHeadRequest` probes the target → **Manager #1 (`DownloadStrategySelector`)** selects the initial strategy → `AdaptiveMicroChunkingStrategy` creates micro-chunks → `DownloadEngine` pre-allocates the temporary file and loads/creates the `DownloadCheckpointManager` snapshot.
2. **Swarm Execution**: `WorkerPoolScheduler` spawns initial workers → **Route Managers (`MirrorSourceManager` + `HappyEyeballsConnector`)** select the healthiest mirror and edge IP → `ChunkDownloader` acquires tokens from **`TokenBucketRateLimiter`** and writes lock-free to disk.
3. **Dynamic Shifting & Self-Healing**:
   - On `429`/`503`: **Manager #4 (`Throttle`)** halves concurrency and enters `Retry-After` cooldown while notifying `MirrorSourceManager` / `HappyEyeballsConnector` to cool down the affected endpoint;
   - During steady transfer: **Manager #3 (`Adaptive AIMD`)** scales workers across `SlowStart → Probing → Locked` and evicts relative stragglers;
   - Every 14s: **Manager #2 (`Strategy`)** evaluates window faults and per-worker throughput to shift macro tiers;
   - In the endgame: `DownloadJobTracker` triggers **Work Stealing** and **Hedged Requests** to close out the final chunks rapidly.
4. **Completion & Verification**: Once all chunks flush to disk, the temporary file is atomically renamed, the checkpoint is cleaned up, and `MultiHashCalculator` verifies integrity in a single pass.

---

## Related Documentation

- [Live Download Telemetry & Parameters Guide](download-telemetry-guide.md) ([简体中文](download-telemetry-guide.zh-CN.md))
- [CLI Command Usage Guide](cli-usage.md) ([简体中文](cli-usage.zh-CN.md))
- [Project README](../README.md) ([简体中文](README.zh-CN.md))
