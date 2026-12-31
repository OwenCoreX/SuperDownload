using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Authentication;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class DownloadSessionWrappingTests
{
    private static string JoinRowText(IReadOnlyList<ColoredSegment> segments)
    {
        var sb = new StringBuilder();
        foreach (ColoredSegment seg in segments)
        {
            sb.Append(seg.Text);
        }

        return sb.ToString();
    }

    [TestMethod]
    public void BuildDetailStatusRows_NarrowWidth_WrapsInsteadOfDroppingTrailingInfo()
    {
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
        using var screen = new DownloadSessionScreen(zh, telemetryMode: "detail");

        var sched = new SchedulerTelemetrySnapshot(
            QueuedChunkCount: 420,
            ActiveBufferBytes: 16 * 1024 * 1024,
            BufferSize: 131072,
            FastestWorkerBps: 25_000_000,
            SlowestWorkerBps: 8_000_000,
            SlowestActiveChunkIndex: 1099,
            SlowestActiveChunkRemainingBytes: 1024 * 1024,
            ConfiguredWorkers: 16,
            EffectiveMaxWorkers: 32,
            MaxAdaptiveWorkers: 64,
            AdaptivePhase: AdaptiveScalingPhase.Locked,
            RequestedStrategy: DownloadStrategy.Auto,
            EffectiveStrategy: DownloadStrategy.Aggressive,
            HedgeStartedCount: 4,
            HedgeWonCount: 2,
            AvailableMirrors: 3,
            TotalMirrors: 3,
            StrategyElapsedSeconds: 83);

        var dt = new DownloadTelemetrySnapshot(
            RttMs: 32,
            JitterMs: 5,
            NewConnections: 16,
            TotalRequests: 1100,
            ConnectionReuseRate: 98.5,
            RemoteIp: "203.0.113.42",
            ServerOrCdnHint: "Cloudflare",
            RouteLabel: "Direct",
            TotalRetryCount: 2,
            Retry429Count: 0,
            Retry503Count: 0,
            RetryTimeoutCount: 2,
            RetryResetCount: 0,
            RetryOtherCount: 0,
            DiskWriteLatencyMs: 1.5,
            IntegrityBadge: "SHA256 Pending",
            ServerLocation: "Nanjing, Jiangsu, China");

        var status = new SessionStatusInfo(
            StateText: "下载中",
            ActiveWorkers: 32,
            IdleWorkers: 0,
            TotalWorkers: 32,
            StealCount: 15,
            CompletedChunks: 950,
            TotalChunks: 1100,
            WarningCount: 1,
            ErrorCount: 0,
            LastHttpStatusCode: 206,
            HttpVersion: new Version(2, 0),
            TlsInfo: new TlsConnectionInfo(true, SslProtocols.Tls13, "TLS_AES_256_GCM_SHA384"),
            SpeedLimitBytesPerSecond: 100_000_000,
            ProgressPercent: 95.0,
            SchedulerTelemetry: sched,
            DownloadTelemetry: dt);

        IReadOnlyList<IReadOnlyList<ColoredSegment>> rows = screen.BuildDetailStatusRows(status, width: 64);

        // Must wrap onto more than 4 rows at narrow width instead of dropping groups.
        Assert.IsTrue(rows.Count > 4, $"Expected wrapped rows > 4 at width 64, got {rows.Count}.");

        string fullText = string.Join('\n', rows.Select(JoinRowText));
        StringAssert.Contains(fullText, "950/1100");
        StringAssert.Contains(fullText, "Slow: #1099");
        StringAssert.Contains(fullText, "ChanQ: 420");
        StringAssert.Contains(fullText, "SHA256 Pending");
        StringAssert.Contains(fullText, "TLS 1.3");
        StringAssert.Contains(fullText, "SwarmShift 自动 (激进, Aggressive | 1m23s)");
        StringAssert.Contains(fullText, "3/3");
    }

    [TestMethod]
    public void BuildStatusRows_NarrowWidth_WrapsAllSimpleMetricsAndHttpTls()
    {
        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
        using var screen = new DownloadSessionScreen(en, telemetryMode: "simple");

        var status = new SessionStatusInfo(
            StateText: "Downloading",
            ActiveWorkers: 16,
            IdleWorkers: 0,
            TotalWorkers: 16,
            StealCount: 5,
            CompletedChunks: 50,
            TotalChunks: 100,
            WarningCount: 0,
            ErrorCount: 0,
            LastHttpStatusCode: 206,
            HttpVersion: new Version(2, 0),
            TlsInfo: new TlsConnectionInfo(true, SslProtocols.Tls13, "TLS_AES_256_GCM_SHA384"),
            SpeedLimitBytesPerSecond: 50_000_000);

        IReadOnlyList<IReadOnlyList<ColoredSegment>> rows = screen.BuildStatusRows(status, width: 52);

        Assert.IsTrue(rows.Count >= 3, $"Expected >= 3 wrapped rows at width 52, got {rows.Count}.");
        string fullText = string.Join('\n', rows.Select(JoinRowText));
        StringAssert.Contains(fullText, "50/100");
        StringAssert.Contains(fullText, "HTTP 206");
        StringAssert.Contains(fullText, "HTTP/2");
        StringAssert.Contains(fullText, "TLS 1.3");
    }

    [TestMethod]
    public void PerformanceMonitor_RenderDetail_NarrowWidth_WrapsInsteadOfDroppingTrailingMetrics()
    {
        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
        var snap = new PerformanceSnapshot(
            CpuPercent: 24.5,
            WorkingSetBytes: 120L * 1024 * 1024,
            SystemUsedMemoryBytes: 16L * 1024 * 1024 * 1024,
            TotalMemoryBytes: 32L * 1024 * 1024 * 1024,
            MemoryPercent: 50.0,
            ThreadCount: 48,
            HandleCount: 950,
            DiskWriteBytes: 2L * 1024 * 1024 * 1024,
            DiskWriteBytesPerSecond: 135_000_000,
            GcPausePercent: 0.4,
            FreeDiskBytes: 250L * 1024 * 1024 * 1024);

        IReadOnlyList<IReadOnlyList<ColoredSegment>> rows = PerformanceMonitor.RenderDetail(
            snap,
            width: 64,
            en,
            diskIoLatencyMs: 2.1,
            netSparkline: "▁▂▃▄▅▆▇█",
            netAvgBps: 120_000_000,
            netPeakBps: 150_000_000);

        Assert.IsTrue(rows.Count > 2, $"Expected wrapped perf rows > 2 at width 64, got {rows.Count}.");
        string fullText = string.Join('\n', rows.Select(JoinRowText));
        StringAssert.Contains(fullText, "CPU");
        StringAssert.Contains(fullText, "Mem");
        StringAssert.Contains(fullText, "GC");
        StringAssert.Contains(fullText, "Avg:");
        StringAssert.Contains(fullText, "Peak:");
    }
}
