using System.Net;
using System.Net.Sockets;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine
{
    /// <summary>
    /// Objective rule matched during pre-flight static download strategy selection.
    /// 起跑前静态下载策略预判命中的客观规则标识。
    /// </summary>
    public enum StrategySelectionRule
    {
        Manual = 0,
        RangeUnsupported = 1,
        SmallFile = 2,
        MissingLatencyFallback = 3,
        PrivateLanUltraLowLatency = 4,
        LowLatencyLargeFile = 5,
        MediumLatency = 6,
        HighLatency = 7
    }

    /// <summary>
    /// Structured result of pre-flight static download strategy selection based on objective physical metrics.
    /// Localized display text is intentionally delegated to the presentation layer.
    /// 基于客观物理指标（RTT/TTFB、文件大小、Range 支持与本地/私网边界）的结构化起跑前静态策略预判结果；
    /// 本地化文案渲染交由表现层基于规则与指标参数统一处理。
    /// </summary>
    public sealed record StrategySelectionResult(
        DownloadStrategy EffectiveStrategy,
        StrategySelectionRule Rule,
        double? EffectiveLatencyMs = null,
        string? MetricLabel = null)
    {
        public string RuleName => Rule.ToString();

        /// <summary>
        /// Formats a neutral English diagnostic summary suitable for structured engine logs.
        /// 生成用于引擎日志的中性英文诊断摘要。
        /// </summary>
        public string FormatDiagnosticReason()
        {
            string metric = string.IsNullOrWhiteSpace(MetricLabel) ? "RTT" : MetricLabel;
            string latency = EffectiveLatencyMs is double ms && double.IsFinite(ms) && ms > 0
                ? $"{ms:F0}ms"
                : "n/a";

            return Rule switch
            {
                StrategySelectionRule.Manual => $"Manual preset ({EffectiveStrategy})",
                StrategySelectionRule.RangeUnsupported => "Range unsupported",
                StrategySelectionRule.SmallFile => "Small file (< 10 MB)",
                StrategySelectionRule.MissingLatencyFallback => "Latency unavailable; neutral fallback",
                StrategySelectionRule.PrivateLanUltraLowLatency => $"LAN/Loopback, {metric} {latency} (<= 15ms), >= 50 MB",
                StrategySelectionRule.LowLatencyLargeFile => $"{metric} {latency} (<= 80ms), >= 50 MB",
                StrategySelectionRule.MediumLatency => $"{metric} {latency}",
                StrategySelectionRule.HighLatency => $"{metric} {latency} (> 200ms)",
                _ => RuleName
            };
        }
    }

    /// <summary>
    /// Decoupled pre-flight strategy selector that inspects objective probe metrics
    /// (Range support, content length, RTT/TTFB, and loopback/private-LAN locality guard for UltraAggressive)
    /// to pick the initial <see cref="DownloadStrategy"/> when <see cref="DownloadStrategy.Auto"/> is active.
    /// 与调度器解耦的起跑前静态策略选择器：基于客观物理指标（Range 支持、文件大小、探测 RTT/TTFB）
    /// 预判初始档位；公网地址最高封顶至 Aggressive，仅回环或私有/链路本地局域网且满足极低延迟大文件时才自动进入 UltraAggressive。
    /// </summary>
    public static class DownloadStrategySelector
    {
        private const long SmallFileThresholdBytes = 10L * 1024 * 1024;
        private const long LargeFileThresholdBytes = 50L * 1024 * 1024;
        private const double UltraLowRttThresholdMs = 15.0;
        private const double LowRttThresholdMs = 80.0;
        private const double HighRttThresholdMs = 200.0;
        private const double LocalProxyRttFloorMs = 5.0;

        /// <summary>
        /// Selects the initial effective <see cref="DownloadStrategy"/> for a download task.
        /// If <paramref name="option"/> specifies a manual tier, returns it directly;
        /// if <see cref="DownloadStrategy.Auto"/>, evaluates objective physical rules in strict priority order.
        /// 为下载任务选择初始生效策略；若用户手动指定了档位则直接返回，若为 Auto 则严格按客观指标优先级预判。
        /// </summary>
        public static StrategySelectionResult SelectInitialStrategy(HttpHeadRequestItem? probe, DownloadOption option)
        {
            ArgumentNullException.ThrowIfNull(option);

            if (option.Strategy != DownloadStrategy.Auto)
            {
                return new StrategySelectionResult(
                    option.Strategy,
                    StrategySelectionRule.Manual);
            }

            // Rule 1: Range unsupported or small file (< 10 MB) -> UltraConservative
            if (probe != null && (!probe.SupportsRange || (probe.ContentLength is long len and > 0 and < SmallFileThresholdBytes)))
            {
                return new StrategySelectionResult(
                    DownloadStrategy.UltraConservative,
                    !probe.SupportsRange ? StrategySelectionRule.RangeUnsupported : StrategySelectionRule.SmallFile);
            }

            bool isProxyRoute = option.ProxyMode == ProxyMode.Custom ||
                                (option.ProxyMode != ProxyMode.Direct &&
                                 string.Equals(probe?.ServerLocation, "Local Proxy", StringComparison.OrdinalIgnoreCase));

            // Determine objective latency metric:
            // When routing through a proxy, prefer full HTTP response header duration (TTFB) so a ~1ms local proxy connect RTT
            // is not mistaken for ultra-low origin latency.
            (double? latencyMs, string metricLabel) = ResolveEffectiveLatency(probe, isProxyRoute);
            bool isLargeFile = probe?.ContentLength is >= LargeFileThresholdBytes;

            // Missing or invalid RTT/TTFB -> neutral Conservative fallback
            if (latencyMs is not double effectiveMs || !double.IsFinite(effectiveMs) || effectiveMs <= 0)
            {
                return new StrategySelectionResult(
                    DownloadStrategy.Conservative,
                    StrategySelectionRule.MissingLatencyFallback,
                    EffectiveLatencyMs: null,
                    MetricLabel: metricLabel);
            }

            string? url = !string.IsNullOrWhiteSpace(probe?.FinalUrl) ? probe.FinalUrl : probe?.Url;
            Uri.TryCreate(url, UriKind.Absolute, out Uri? uri);
            string? host = uri?.Host;
            string? effectiveRemoteIp = isProxyRoute ? null : probe?.RemoteIp;
            bool isLoopbackOrPrivateLan = IsLoopbackOrPrivateTarget(host, effectiveRemoteIp);

            // Rule 2: Loopback / RFC 1918 / IPv4 Link-Local / IPv6 ULA or Link-Local / mDNS or intranet hostname
            // + ultra-low latency (<= 15ms) + large file (>= 50 MB) -> UltraAggressive
            // Public internet addresses are strictly capped at Aggressive in Stage 1 to avoid triggering edge WAF / per-IP rate limits.
            if (isLoopbackOrPrivateLan && effectiveMs <= UltraLowRttThresholdMs && isLargeFile)
            {
                return new StrategySelectionResult(
                    DownloadStrategy.UltraAggressive,
                    StrategySelectionRule.PrivateLanUltraLowLatency,
                    effectiveMs,
                    metricLabel);
            }

            // Rule 3: Low latency (0 < latency <= 80ms) + large file (>= 50 MB) -> Aggressive (ceiling for all public addresses)
            if (effectiveMs <= LowRttThresholdMs && isLargeFile)
            {
                return new StrategySelectionResult(
                    DownloadStrategy.Aggressive,
                    StrategySelectionRule.LowLatencyLargeFile,
                    effectiveMs,
                    metricLabel);
            }

            // Rule 4: Medium latency (80 < latency <= 200ms), or low latency on medium/unknown-size file -> Conservative
            if (effectiveMs <= HighRttThresholdMs)
            {
                return new StrategySelectionResult(
                    DownloadStrategy.Conservative,
                    StrategySelectionRule.MediumLatency,
                    effectiveMs,
                    metricLabel);
            }

            // Rule 5: High latency (> 200ms) -> UltraConservative
            return new StrategySelectionResult(
                DownloadStrategy.UltraConservative,
                StrategySelectionRule.HighLatency,
                effectiveMs,
                metricLabel);
        }

        private static bool IsLoopbackOrPrivateTarget(string? host, string? remoteIp)
        {
            // When the actual connected remote IP is known, treat it as the source of truth
            // so public IPs cannot be misclassified by hostname heuristics.
            if (!string.IsNullOrWhiteSpace(remoteIp) &&
                IPAddress.TryParse(remoteIp.Trim().Trim('[', ']'), out IPAddress? parsedRemote))
            {
                return IsLoopbackOrPrivateIp(parsedRemote);
            }

            if (!string.IsNullOrWhiteSpace(host))
            {
                string trimmedHost = host.Trim().Trim('[', ']').TrimEnd('.');
                if (trimmedHost.Length == 0)
                {
                    return false;
                }

                if (IPAddress.TryParse(trimmedHost, out IPAddress? hostIp))
                {
                    return IsLoopbackOrPrivateIp(hostIp);
                }

                // Loopback / RFC 6761 *.localhost / mDNS *.local / single-label intranet hostnames (e.g. nas, intranet-server)
                if (trimmedHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                    trimmedHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
                    trimmedHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                    (!trimmedHost.Contains('.') && !trimmedHost.Contains(':')))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsLoopbackOrPrivateIp(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip))
            {
                return true;
            }

            if (ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = ip.GetAddressBytes();
                // RFC 1918 private networks (10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16)
                // and RFC 3927 IPv4 Link-Local / APIPA (169.254.0.0/16)
                return b[0] == 10 ||
                       (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                       (b[0] == 192 && b[1] == 168) ||
                       (b[0] == 169 && b[1] == 254);
            }

            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                byte[] b = ip.GetAddressBytes();
                // IPv6 Unique Local Address (fc00::/7) or Link-Local (fe80::/10)
                return (b[0] & 0xFE) == 0xFC || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80);
            }

            return false;
        }

        private static (double? LatencyMs, string MetricLabel) ResolveEffectiveLatency(
            HttpHeadRequestItem? probe,
            bool isProxyRoute)
        {
            if (probe == null)
            {
                return (null, "RTT");
            }

            if (isProxyRoute)
            {
                if (probe.ProbeTtfbMs is double ttfb && double.IsFinite(ttfb) && ttfb > 0)
                {
                    return (ttfb, "TTFB");
                }

                if (probe.ProbeRttMs is double rtt && double.IsFinite(rtt) && rtt >= LocalProxyRttFloorMs)
                {
                    return (rtt, "RTT");
                }

                return (null, "TTFB");
            }

            if (probe.ProbeRttMs is double directRtt && double.IsFinite(directRtt) && directRtt > 0)
            {
                return (directRtt, "RTT");
            }

            if (probe.ProbeTtfbMs is double directTtfb && double.IsFinite(directTtfb) && directTtfb > 0)
            {
                return (directTtfb, "TTFB");
            }

            return (null, "RTT");
        }
    }
}
