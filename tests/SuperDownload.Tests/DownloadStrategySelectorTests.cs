using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class DownloadStrategySelectorTests
{
    private const long MiB = 1024L * 1024;

    private static DownloadOption AutoOption(ProxyMode proxyMode = ProxyMode.System) => new()
    {
        Strategy = DownloadStrategy.Auto,
        ProxyMode = proxyMode
    };

    private static HttpHeadRequestItem CreateProbe(
        string url = "https://cdn.example.com/archive.iso",
        string? finalUrl = null,
        long? contentLength = 100 * MiB,
        bool supportsRange = true,
        double? probeRttMs = 30.0,
        double? probeTtfbMs = null,
        string? remoteIp = "93.184.216.34",
        string? serverLocation = null) => new()
    {
        Url = url,
        FinalUrl = finalUrl,
        ContentLength = contentLength,
        SupportsRange = supportsRange,
        ProbeRttMs = probeRttMs,
        ProbeTtfbMs = probeTtfbMs,
        RemoteIp = remoteIp,
        ServerLocation = serverLocation
    };

    #region Item 1: Pre-flight Strategy Priority & Public Ceiling

    [TestMethod]
    public void SelectInitialStrategy_NullOption_ThrowsArgumentNullException()
    {
        Assert.ThrowsException<ArgumentNullException>(() =>
            DownloadStrategySelector.SelectInitialStrategy(CreateProbe(), null!));
    }

    [DataTestMethod]
    [DataRow(DownloadStrategy.UltraConservative)]
    [DataRow(DownloadStrategy.Conservative)]
    [DataRow(DownloadStrategy.Aggressive)]
    [DataRow(DownloadStrategy.UltraAggressive)]
    [DataRow(DownloadStrategy.Custom)]
    public void SelectInitialStrategy_ManualStrategy_ReturnsManualRuleDirectly(DownloadStrategy manualStrategy)
    {
        var option = new DownloadOption { Strategy = manualStrategy };
        var probe = CreateProbe(supportsRange: false, contentLength: 1024, probeRttMs: 500);

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(probe, option);

        Assert.AreEqual(manualStrategy, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.Manual, result.Rule);
    }

    [TestMethod]
    public void SelectInitialStrategy_RangeUnsupported_TakesPrecedenceOverSmallFile()
    {
        var probe = CreateProbe(supportsRange: false, contentLength: 1 * MiB, probeRttMs: 1.0, remoteIp: "127.0.0.1");

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(probe, AutoOption());

        Assert.AreEqual(DownloadStrategy.UltraConservative, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.RangeUnsupported, result.Rule);
    }

    [TestMethod]
    public void SelectInitialStrategy_SmallFileThresholdBoundary_StrictlyLessThan10MiB()
    {
        var justBelow = CreateProbe(contentLength: 10 * MiB - 1, probeRttMs: 10.0);
        var exactThreshold = CreateProbe(contentLength: 10 * MiB, probeRttMs: 10.0);

        StrategySelectionResult belowResult = DownloadStrategySelector.SelectInitialStrategy(justBelow, AutoOption());
        StrategySelectionResult exactResult = DownloadStrategySelector.SelectInitialStrategy(exactThreshold, AutoOption());

        Assert.AreEqual(DownloadStrategy.UltraConservative, belowResult.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.SmallFile, belowResult.Rule);

        // 10 MiB is not < 10 MiB, and not >= 50 MiB, so low latency falls into MediumLatency (Conservative).
        Assert.AreEqual(DownloadStrategy.Conservative, exactResult.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.MediumLatency, exactResult.Rule);
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow(0.0)]
    [DataRow(-12.5)]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    public void SelectInitialStrategy_MissingOrInvalidLatency_FallsBackToConservative(double? invalidRtt)
    {
        var probe = CreateProbe(probeRttMs: invalidRtt, probeTtfbMs: null);

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(probe, AutoOption());

        Assert.AreEqual(DownloadStrategy.Conservative, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.MissingLatencyFallback, result.Rule);
        Assert.IsNull(result.EffectiveLatencyMs);
    }

    [TestMethod]
    public void SelectInitialStrategy_NullProbe_FallsBackToConservative()
    {
        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(null, AutoOption());

        Assert.AreEqual(DownloadStrategy.Conservative, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.MissingLatencyFallback, result.Rule);
    }

    [TestMethod]
    public void SelectInitialStrategy_PublicInternet_UltraLowLatencyLargeFile_IsCappedAtAggressive()
    {
        var probe = CreateProbe(
            url: "https://cdn.example.com/linux.iso",
            contentLength: 500 * MiB,
            probeRttMs: 2.0,
            remoteIp: "1.1.1.1");

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(probe, AutoOption());

        Assert.AreEqual(DownloadStrategy.Aggressive, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.LowLatencyLargeFile, result.Rule);
        Assert.AreEqual(2.0, result.EffectiveLatencyMs);
        Assert.AreEqual("RTT", result.MetricLabel);
    }

    [DataTestMethod]
    [DataRow(50 * MiB - 1, 15.0, DownloadStrategy.Conservative, StrategySelectionRule.MediumLatency)]
    [DataRow(50 * MiB, 15.0, DownloadStrategy.Aggressive, StrategySelectionRule.LowLatencyLargeFile)]
    [DataRow(50 * MiB, 80.0, DownloadStrategy.Aggressive, StrategySelectionRule.LowLatencyLargeFile)]
    [DataRow(50 * MiB, 80.1, DownloadStrategy.Conservative, StrategySelectionRule.MediumLatency)]
    [DataRow(50 * MiB, 200.0, DownloadStrategy.Conservative, StrategySelectionRule.MediumLatency)]
    [DataRow(50 * MiB, 200.1, DownloadStrategy.UltraConservative, StrategySelectionRule.HighLatency)]
    public void SelectInitialStrategy_PublicLatencyAndSizeBoundaries_MatchExpectedRule(
        long contentLength,
        double rttMs,
        DownloadStrategy expectedStrategy,
        StrategySelectionRule expectedRule)
    {
        var probe = CreateProbe(contentLength: contentLength, probeRttMs: rttMs, remoteIp: "8.8.8.8");

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(probe, AutoOption());

        Assert.AreEqual(expectedStrategy, result.EffectiveStrategy);
        Assert.AreEqual(expectedRule, result.Rule);
    }

    #endregion

    #region Item 2: Private LAN / Loopback Detection & RemoteIp Authority

    [DataTestMethod]
    [DataRow("127.0.0.1")]
    [DataRow("::1")]
    [DataRow("10.0.0.1")]
    [DataRow("172.16.0.1")]
    [DataRow("172.31.255.254")]
    [DataRow("192.168.1.100")]
    [DataRow("169.254.10.20")]
    [DataRow("::ffff:192.168.1.1")]
    [DataRow("::ffff:10.0.0.5")]
    [DataRow("fc00::1")]
    [DataRow("fd12:3456:789a::1")]
    [DataRow("fe80::1")]
    public void SelectInitialStrategy_PrivateOrLoopbackRemoteIp_EnablesUltraAggressiveAt15ms(string privateIp)
    {
        var probe = CreateProbe(
            url: "https://files.example.com/big.bin",
            contentLength: 50 * MiB,
            probeRttMs: 15.0,
            remoteIp: privateIp);

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(probe, AutoOption());

        Assert.AreEqual(DownloadStrategy.UltraAggressive, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.PrivateLanUltraLowLatency, result.Rule);
    }

    [TestMethod]
    public void SelectInitialStrategy_PrivateLanAbove15ms_DropsToAggressive()
    {
        var probe = CreateProbe(
            contentLength: 50 * MiB,
            probeRttMs: 15.1,
            remoteIp: "192.168.1.2");

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(probe, AutoOption());

        Assert.AreEqual(DownloadStrategy.Aggressive, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.LowLatencyLargeFile, result.Rule);
    }

    [DataTestMethod]
    [DataRow("172.15.255.254")]
    [DataRow("172.32.0.1")]
    [DataRow("169.253.0.1")]
    [DataRow("::ffff:8.8.8.8")]
    [DataRow("2001:4860:4860::8888")]
    public void SelectInitialStrategy_PublicRemoteIpNearPrivateBoundaries_RemainsCappedAtAggressive(string publicIp)
    {
        var probe = CreateProbe(
            url: "http://nas/archive.bin",
            contentLength: 100 * MiB,
            probeRttMs: 1.0,
            remoteIp: publicIp);

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(probe, AutoOption());

        Assert.AreEqual(DownloadStrategy.Aggressive, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.LowLatencyLargeFile, result.Rule);
    }

    [DataTestMethod]
    [DataRow("http://localhost:8080/big.bin")]
    [DataRow("http://storage.localhost/big.bin")]
    [DataRow("http://nas.local/big.bin")]
    [DataRow("http://intranet-server/big.bin")]
    [DataRow("http://192.168.10.5/big.bin")]
    [DataRow("http://[::1]:8080/big.bin")]
    public void SelectInitialStrategy_LocalHostnameWithoutRemoteIp_EnablesUltraAggressive(string url)
    {
        var probe = CreateProbe(
            url: url,
            contentLength: 100 * MiB,
            probeRttMs: 3.0,
            remoteIp: null);

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(probe, AutoOption());

        Assert.AreEqual(DownloadStrategy.UltraAggressive, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.PrivateLanUltraLowLatency, result.Rule);
    }

    [TestMethod]
    public void SelectInitialStrategy_RemoteIpOverridesLocalHostnameHeuristic()
    {
        // Even if URL hostname looks local (e.g. hosts override), a public RemoteIp is authoritative.
        var probe = CreateProbe(
            url: "http://localhost/file.iso",
            contentLength: 100 * MiB,
            probeRttMs: 2.0,
            remoteIp: "93.184.216.34");

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(probe, AutoOption());

        Assert.AreEqual(DownloadStrategy.Aggressive, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.LowLatencyLargeFile, result.Rule);
    }

    #endregion

    #region Item 3: Proxy Route Latency Switching & Local Proxy Guard

    [TestMethod]
    public void SelectInitialStrategy_CustomProxy_PrefersTtfbAndIgnoresLocalProxyRemoteIp()
    {
        var probe = CreateProbe(
            url: "https://cdn.example.com/big.iso",
            contentLength: 100 * MiB,
            probeRttMs: 1.0,
            probeTtfbMs: 120.0,
            remoteIp: "127.0.0.1");

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(
            probe,
            AutoOption(ProxyMode.Custom));

        Assert.AreEqual(DownloadStrategy.Conservative, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.MediumLatency, result.Rule);
        Assert.AreEqual(120.0, result.EffectiveLatencyMs);
        Assert.AreEqual("TTFB", result.MetricLabel);
    }

    [TestMethod]
    public void SelectInitialStrategy_CustomProxy_LowTtfbPublicHost_DoesNotPromoteToUltraAggressive()
    {
        var probe = CreateProbe(
            url: "https://cdn.example.com/big.iso",
            contentLength: 100 * MiB,
            probeRttMs: 1.0,
            probeTtfbMs: 10.0,
            remoteIp: "127.0.0.1");

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(
            probe,
            AutoOption(ProxyMode.Custom));

        Assert.AreEqual(DownloadStrategy.Aggressive, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.LowLatencyLargeFile, result.Rule);
        Assert.AreEqual("TTFB", result.MetricLabel);
    }

    [TestMethod]
    public void SelectInitialStrategy_CustomProxy_Sub5msRttWithoutTtfb_FallsBackToMissingLatency()
    {
        var probe = CreateProbe(
            url: "https://cdn.example.com/big.iso",
            contentLength: 100 * MiB,
            probeRttMs: 1.5,
            probeTtfbMs: null,
            remoteIp: "127.0.0.1");

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(
            probe,
            AutoOption(ProxyMode.Custom));

        Assert.AreEqual(DownloadStrategy.Conservative, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.MissingLatencyFallback, result.Rule);
        Assert.AreEqual("TTFB", result.MetricLabel);
    }

    [TestMethod]
    public void SelectInitialStrategy_CustomProxy_RttAtOrAbove5msWithoutTtfb_FallsBackToRtt()
    {
        var probe = CreateProbe(
            url: "https://cdn.example.com/big.iso",
            contentLength: 100 * MiB,
            probeRttMs: 25.0,
            probeTtfbMs: null,
            remoteIp: "127.0.0.1");

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(
            probe,
            AutoOption(ProxyMode.Custom));

        Assert.AreEqual(DownloadStrategy.Aggressive, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.LowLatencyLargeFile, result.Rule);
        Assert.AreEqual(25.0, result.EffectiveLatencyMs);
        Assert.AreEqual("RTT", result.MetricLabel);
    }

    [TestMethod]
    public void SelectInitialStrategy_SystemProxyWithLocalProxyLocation_UsesProxyRoute()
    {
        var probe = CreateProbe(
            url: "https://cdn.example.com/big.iso",
            contentLength: 100 * MiB,
            probeRttMs: 1.0,
            probeTtfbMs: 250.0,
            remoteIp: "127.0.0.1",
            serverLocation: "Local Proxy");

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(
            probe,
            AutoOption(ProxyMode.System));

        Assert.AreEqual(DownloadStrategy.UltraConservative, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.HighLatency, result.Rule);
        Assert.AreEqual("TTFB", result.MetricLabel);
    }

    [TestMethod]
    public void SelectInitialStrategy_DirectMode_IgnoresLocalProxyServerLocationTag()
    {
        var probe = CreateProbe(
            url: "http://127.0.0.1:8080/big.iso",
            contentLength: 100 * MiB,
            probeRttMs: 2.0,
            probeTtfbMs: 250.0,
            remoteIp: "127.0.0.1",
            serverLocation: "Local Proxy");

        StrategySelectionResult result = DownloadStrategySelector.SelectInitialStrategy(
            probe,
            AutoOption(ProxyMode.Direct));

        Assert.AreEqual(DownloadStrategy.UltraAggressive, result.EffectiveStrategy);
        Assert.AreEqual(StrategySelectionRule.PrivateLanUltraLowLatency, result.Rule);
        Assert.AreEqual("RTT", result.MetricLabel);
    }

    #endregion
}
