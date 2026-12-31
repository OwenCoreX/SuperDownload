using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;

namespace SuperDownload.ConsoleApp.UI
{
    public sealed partial class DownloadSessionScreen
    {
        private IReadOnlyList<IReadOnlyList<ColoredSegment>> BuildHeaderRows(SessionHeaderInfo? header, int width)
        {
            if (header == null)
            {
                return
                [
                    HtopBar.Title(_strings.DownloadCenterTitle, width)
                ];
            }

            var groups = new List<IReadOnlyList<ColoredSegment>>(5)
            {
                new ColoredSegment[]
                {
                    new(header.FileName, Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White)
                },
                new ColoredSegment[]
                {
                    new(header.FileSize, Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow)
                },
                new ColoredSegment[]
                {
                    new($"{_strings.SessionResumableLabel}: ", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new(
                        header.SupportsRange ? _strings.SessionYes : _strings.SessionNo,
                        Fg: header.SupportsRange ? UIColors.Green : UIColors.Red,
                        Bold: true,
                        FallbackFg: header.SupportsRange ? ConsoleColor.Green : ConsoleColor.Red)
                },
                new ColoredSegment[]
                {
                    new($"{_strings.SessionMultiThreadLabel}: ", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new(
                        header.MultiThread
                            ? _strings.SessionMultiThreadYes(header.ChunkCount)
                            : _strings.SessionMultiThreadNo,
                        Fg: header.MultiThread ? UIColors.Green : UIColors.Red,
                        Bold: true,
                        FallbackFg: header.MultiThread ? ConsoleColor.Green : ConsoleColor.Red)
                }
            };

            if (!string.IsNullOrWhiteSpace(header.ProxyLabel))
            {
                groups.Add(
                [
                    new ColoredSegment($"{_strings.SessionProxyShort}: ", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(header.ProxyLabel, Fg: UIColors.Blue, FallbackFg: ConsoleColor.Blue)
                ]);
            }

            var sep = new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);
            int sepWidth = TextWidth.Measure(sep.Text);

            var rows = new List<IReadOnlyList<ColoredSegment>>(2);
            var currentRow = new List<ColoredSegment>();
            int currentWidth = 0;

            for (int i = 0; i < groups.Count; i++)
            {
                IReadOnlyList<ColoredSegment> group = groups[i];
                int groupWidth = MeasureSegments(group);
                int needed = currentWidth > 0 ? sepWidth + groupWidth : groupWidth;

                if (currentWidth > 0 && currentWidth + needed > width && rows.Count == 0)
                {
                    rows.Add(currentRow);
                    currentRow = new List<ColoredSegment>();
                    currentWidth = 0;
                }

                if (currentWidth > 0)
                {
                    currentRow.Add(sep);
                    currentWidth += sepWidth;
                }

                for (int s = 0; s < group.Count; s++)
                {
                    currentRow.Add(group[s]);
                }

                currentWidth += groupWidth;
            }

            if (currentRow.Count > 0)
            {
                rows.Add(currentRow);
            }

            return rows;
        }

        internal IReadOnlyList<IReadOnlyList<ColoredSegment>> BuildStatusRows(SessionStatusInfo? status, int width)
        {
            if (status == null)
            {
                return
                [
                    [new ColoredSegment(_strings.StatusBarFallbackTitle, Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)]
                ];
            }

            Rgb stateColor = ResolveStateColor(status.StateText);

            var leftGroups = new List<IReadOnlyList<ColoredSegment>>(5)
            {
                new ColoredSegment[]
                {
                    new($"{_strings.StatusState}: ", Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                    new(status.StateText, Fg: stateColor, Bold: true, FallbackFg: AnsiWriter.ApproximateConsoleColor(stateColor))
                },
                new ColoredSegment[]
                {
                    new($"{_strings.StatusThreadsActive}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "{0}({1}, {2})",
                            status.TotalWorkers,
                            status.ActiveWorkers,
                            status.SchedulerTelemetry is { ConfiguredWorkers: > 0 } st ? st.ConfiguredWorkers : status.TotalWorkers),
                        Fg: UIColors.White,
                        FallbackFg: ConsoleColor.White)
                },
                new ColoredSegment[]
                {
                    new($"{_strings.StatusIdleShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new(status.IdleWorkers.ToString(CultureInfo.InvariantCulture), Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                },
                new ColoredSegment[]
                {
                    new($"{_strings.StatusStealsShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new(
                        status.StealCount.ToString(CultureInfo.InvariantCulture),
                        Fg: status.StealCount > 0 ? UIColors.Yellow : UIColors.Gray,
                        FallbackFg: status.StealCount > 0 ? ConsoleColor.Yellow : ConsoleColor.Gray)
                },
                new ColoredSegment[]
                {
                    new($"{_strings.StatusChunks}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new(
                        string.Format(CultureInfo.InvariantCulture, "{0}/{1}", status.CompletedChunks, status.TotalChunks),
                        Fg: UIColors.BrightGreen,
                        FallbackFg: ConsoleColor.Green)
                }
            };

            if (status.SchedulerTelemetry is { HedgeStartedCount: > 0 } simpleHedge)
            {
                leftGroups.Add(
                [
                    new ColoredSegment($"{_strings.StatusHedgeShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(
                        _strings.StatusHedgeSummary(simpleHedge.HedgeStartedCount, simpleHedge.HedgeWonCount),
                        Fg: simpleHedge.HedgeWonCount > 0 ? UIColors.BrightGreen : UIColors.Yellow,
                        FallbackFg: simpleHedge.HedgeWonCount > 0 ? ConsoleColor.Green : ConsoleColor.Yellow)
                ]);
            }

            if (status.SchedulerTelemetry is { TotalMirrors: > 1 } simpleMirrors)
            {
                (Rgb mirrorFg, ConsoleColor mirrorFallback) = ResolveMirrorHealthColor(simpleMirrors.AvailableMirrors, simpleMirrors.TotalMirrors);
                leftGroups.Add(
                [
                    new ColoredSegment($"{_strings.StatusMirrorsShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(
                        _strings.StatusMirrorsSummary(simpleMirrors.AvailableMirrors, simpleMirrors.TotalMirrors),
                        Fg: mirrorFg,
                        FallbackFg: mirrorFallback)
                ]);
            }

            if (status.SpeedLimitBytesPerSecond > 0)
            {
                leftGroups.Add(
                [
                    new ColoredSegment(
                        _strings.StatusSpeedLimitTag(FileHelper.FormatSpeed(status.SpeedLimitBytesPerSecond)),
                        Fg: UIColors.Yellow,
                        Bold: true,
                        FallbackFg: ConsoleColor.Yellow)
                ]);
            }

            List<IReadOnlyList<ColoredSegment>> rightGroups = BuildRightHealthAndHttpGroups(status);
            List<ColoredSegment> rightSegments = JoinSegmentGroups(rightGroups, new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
            int rightWidth = MeasureSegments(rightSegments);

            var sep = new ColoredSegment("  ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);
            int sepWidth = TextWidth.Measure(sep.Text);

            // Check if all left groups + gap + right segments fit on a single row
            int totalLeftWidth = 0;
            for (int i = 0; i < leftGroups.Count; i++)
            {
                if (i > 0) totalLeftWidth += sepWidth;
                totalLeftWidth += MeasureSegments(leftGroups[i]);
            }

            if (totalLeftWidth + 2 + rightWidth <= width)
            {
                var singleRow = new List<ColoredSegment>(20);
                for (int i = 0; i < leftGroups.Count; i++)
                {
                    if (i > 0) singleRow.Add(sep);
                    singleRow.AddRange(leftGroups[i]);
                }

                int padSpaces = width - totalLeftWidth - rightWidth;
                if (padSpaces > 0)
                {
                    singleRow.Add(new ColoredSegment(new string(' ', padSpaces)));
                }

                singleRow.AddRange(rightSegments);
                return [singleRow];
            }

            // Wrap cleanly across as many rows as needed so no status metrics or HTTP/TLS info are ever dropped.
            var rows = new List<IReadOnlyList<ColoredSegment>>(3);
            rows.AddRange(WrapGroupsToRows(leftGroups, width, sep));
            rows.AddRange(WrapGroupsToRows(
                rightGroups,
                width,
                new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)));
            return rows;
        }

        private List<IReadOnlyList<ColoredSegment>> BuildRightHealthAndHttpGroups(SessionStatusInfo status)
        {
            var groups = new List<IReadOnlyList<ColoredSegment>>(4);

            var healthSegs = new List<ColoredSegment>(3);
            if (status.WarningCount <= 0 && status.ErrorCount <= 0)
            {
                healthSegs.Add(new ColoredSegment(
                    _strings.StatusHealthy,
                    Fg: UIColors.Green,
                    Bold: true,
                    FallbackFg: ConsoleColor.Green));
            }
            else
            {
                if (status.WarningCount > 0)
                {
                    healthSegs.Add(new ColoredSegment(
                        _strings.StatusWarningsCount(status.WarningCount),
                        Fg: UIColors.Orange,
                        Bold: true,
                        FallbackFg: ConsoleColor.DarkYellow));
                }

                if (status.ErrorCount > 0)
                {
                    if (status.WarningCount > 0)
                    {
                        healthSegs.Add(new ColoredSegment(" ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
                    }

                    healthSegs.Add(new ColoredSegment(
                        _strings.StatusErrorsCount(status.ErrorCount),
                        Fg: UIColors.Red,
                        Bold: true,
                        FallbackFg: ConsoleColor.Red));
                }
            }

            groups.Add(healthSegs);

            if (status.LastHttpStatusCode.HasValue)
            {
                int code = status.LastHttpStatusCode.Value;
                (Rgb fg, ConsoleColor fallback) = ResolveHttpStatusColor(code);
                groups.Add(
                [
                    new ColoredSegment(
                        FormatHttpStatus(code),
                        Fg: fg,
                        Bold: true,
                        FallbackFg: fallback)
                ]);
            }
            else
            {
                groups.Add(
                [
                    new ColoredSegment(
                        "HTTP ---",
                        Fg: UIColors.DarkGray,
                        Bold: false,
                        FallbackFg: ConsoleColor.DarkGray)
                ]);
            }

            if (status.HttpVersion != null)
            {
                groups.Add(
                [
                    new ColoredSegment(
                        FormatHttpVersion(status.HttpVersion),
                        Fg: UIColors.HtopCyan,
                        Bold: true,
                        FallbackFg: ConsoleColor.Cyan)
                ]);
            }

            string? tlsLabel = FormatTlsInfo(status.TlsInfo, status.HttpVersion, out Rgb tlsColor, out ConsoleColor tlsFallback);
            if (!string.IsNullOrEmpty(tlsLabel))
            {
                groups.Add(
                [
                    new ColoredSegment(
                        tlsLabel,
                        Fg: tlsColor,
                        Bold: false,
                        FallbackFg: tlsFallback)
                ]);
            }

            return groups;
        }

        private static List<ColoredSegment> JoinSegmentGroups(
            IReadOnlyList<IReadOnlyList<ColoredSegment>> groups,
            ColoredSegment separator)
        {
            var result = new List<ColoredSegment>(groups.Count * 2);
            for (int i = 0; i < groups.Count; i++)
            {
                if (i > 0)
                {
                    result.Add(separator);
                }

                result.AddRange(groups[i]);
            }

            return result;
        }

        internal static string FormatHttpVersion(Version version)
        {
            return version.Major switch
            {
                3 => "HTTP/3",
                2 => "HTTP/2",
                1 => string.Format(CultureInfo.InvariantCulture, "HTTP/1.{0}", version.Minor),
                _ => string.Format(CultureInfo.InvariantCulture, "HTTP/{0}.{1}", version.Major, version.Minor)
            };
        }

        internal static string? FormatTlsInfo(
            TlsConnectionInfo? tlsInfo,
            Version? httpVersion,
            out Rgb color,
            out ConsoleColor fallback)
        {
            if (tlsInfo is { IsTls: true })
            {
                string protocolText = tlsInfo.Protocol switch
                {
                    SslProtocols.Tls13 => "TLS 1.3",
                    SslProtocols.Tls12 => "TLS 1.2",
                    (SslProtocols)768 => "TLS 1.1",
                    (SslProtocols)192 => "TLS 1.0",
                    _ => tlsInfo.Protocol != SslProtocols.None ? tlsInfo.Protocol.ToString() : "TLS"
                };

                color = tlsInfo.Protocol == SslProtocols.Tls13 ? UIColors.BrightGreen : UIColors.Green;
                fallback = ConsoleColor.Green;

                string? suite = ShortenCipherSuiteName(tlsInfo.CipherSuiteName);
                return string.IsNullOrEmpty(suite)
                    ? protocolText
                    : $"{protocolText} {suite}";
            }

            if (httpVersion is { Major: 3 })
            {
                color = UIColors.BrightGreen;
                fallback = ConsoleColor.Green;
                return "TLS 1.3 (QUIC)";
            }

            if (tlsInfo is { IsTls: false })
            {
                color = UIColors.Yellow;
                fallback = ConsoleColor.Yellow;
                return "No TLS";
            }

            color = UIColors.DarkGray;
            fallback = ConsoleColor.DarkGray;
            return null;
        }

        private static string? ShortenCipherSuiteName(string? rawSuite)
        {
            if (string.IsNullOrWhiteSpace(rawSuite))
            {
                return null;
            }

            string trimmed = rawSuite.Trim();
            if (trimmed.StartsWith("TLS_", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[4..];
            }

            trimmed = trimmed.Replace("_WITH_", "_", StringComparison.OrdinalIgnoreCase);
            return trimmed;
        }

        private static bool IsPausedState(string? stateText)
        {
            if (string.IsNullOrWhiteSpace(stateText))
            {
                return false;
            }

            return stateText.Contains("Paused", StringComparison.OrdinalIgnoreCase)
                || stateText.Contains("暂停", StringComparison.Ordinal);
        }

        private static bool ShouldAnimateSpinner(
            bool useIdmProgressBar,
            double progressPercent,
            IReadOnlyList<ColoredSegment>? transferStats,
            SessionStatusInfo? status)
        {
            return useIdmProgressBar
                && transferStats is { Count: > 0 }
                && ClampProgressPercent(progressPercent) < 100.0
                && !IsPausedState(status?.StateText);
        }

        private static ColoredSegment BuildSpinnerSegment(double clampedPercent, string? stateText, int spinnerFrame)
        {
            if (clampedPercent >= 100.0)
            {
                return new ColoredSegment("✓", Fg: UIColors.BrightGreen, Bold: true, FallbackFg: ConsoleColor.Green);
            }

            if (IsPausedState(stateText))
            {
                return new ColoredSegment("‖", Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow);
            }

            int idx = ((spinnerFrame % SpinnerFrames.Length) + SpinnerFrames.Length) % SpinnerFrames.Length;
            return new ColoredSegment(SpinnerFrames[idx], Fg: UIColors.Gray, Bold: false, FallbackFg: ConsoleColor.Gray);
        }

        private static int ComputeChartRowCount(int middleHeight, int width)
        {
            if (width < 28 || middleHeight < 5)
            {
                return 0;
            }

            if (middleHeight >= 10)
            {
                return 6; // 1 header + 5 bar rows
            }

            if (middleHeight >= 7)
            {
                return 5; // 1 header + 4 bar rows
            }

            return 3; // Auto-shrink: 1 header + 2 bar rows
        }

        private IReadOnlyList<ColoredSegment> BuildSpeedLimitPromptRow(
            string inputText,
            long currentLimitBps,
            string? errorText,
            int width)
        {
            string curLabel = currentLimitBps > 0
                ? FileHelper.FormatSpeed(currentLimitBps)
                : (_strings.IsZhCn ? "不限速" : "Unlimited");

            var segments = new List<ColoredSegment>(9)
            {
                new(" L ", Fg: UIColors.HtopBlack, Bg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Black, FallbackBg: ConsoleColor.Yellow),
                new($" [{curLabel}] ", Fg: UIColors.Gray, Bold: false, FallbackFg: ConsoleColor.Gray),
                new(_strings.SpeedLimitPromptLabel, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                new(inputText, Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White),
                new("█", Fg: UIColors.Yellow, Bold: false, FallbackFg: ConsoleColor.Yellow)
            };

            if (!string.IsNullOrWhiteSpace(errorText))
            {
                segments.Add(new ColoredSegment(
                    "  ✗ " + _strings.SpeedLimitInvalidInput(errorText),
                    Fg: UIColors.Red,
                    Bold: true,
                    FallbackFg: ConsoleColor.Red));
            }
            else if (width >= 72)
            {
                string hint = _strings.IsZhCn ? "  [Enter]应用 [Esc]取消" : "  [Enter]Apply [Esc]Cancel";
                segments.Add(new ColoredSegment(hint, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
            }

            return segments;
        }

        internal IReadOnlyList<IReadOnlyList<ColoredSegment>> BuildDetailStatusRows(SessionStatusInfo? status, int width)
        {
            if (status == null)
            {
                return BuildStatusRows(null, width);
            }

            Rgb stateColor = ResolveStateColor(status.StateText);
            SchedulerTelemetrySnapshot? sched = status.SchedulerTelemetry;
            DownloadTelemetrySnapshot? dt = status.DownloadTelemetry;

            // --- Status Row 1 ---
            // State Thr(Act) [Adaptive phase/cap] Idle Steals Chunks │ W: min~max/s (+ Slow: #id (rem) when >= 90%)
            var row1Groups = new List<IReadOnlyList<ColoredSegment>>(8)
            {
                new ColoredSegment[]
                {
                    new($"{_strings.StatusState}: ", Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                    new(status.StateText, Fg: stateColor, Bold: true, FallbackFg: AnsiWriter.ApproximateConsoleColor(stateColor))
                }
            };

            int configuredWorkers = sched is { ConfiguredWorkers: > 0 } ? sched.ConfiguredWorkers : status.TotalWorkers;
            var thrGroup = new List<ColoredSegment>(4)
            {
                new($"{_strings.StatusThreadsActive}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                new(
                    string.Format(CultureInfo.InvariantCulture, "{0}({1}, {2})", status.TotalWorkers, status.ActiveWorkers, configuredWorkers),
                    Fg: UIColors.White,
                    FallbackFg: ConsoleColor.White)
            };

            if (sched != null && sched.AdaptivePhase != AdaptiveScalingPhase.Disabled)
            {
                (string phaseTag, Rgb phaseColor, ConsoleColor phaseFallback) = sched.AdaptivePhase switch
                {
                    AdaptiveScalingPhase.SlowStart => ("SS", UIColors.Yellow, ConsoleColor.Yellow),
                    AdaptiveScalingPhase.Probing => ("Probe", UIColors.HtopCyan, ConsoleColor.Cyan),
                    AdaptiveScalingPhase.Locked => ("Lock", UIColors.BrightGreen, ConsoleColor.Green),
                    AdaptiveScalingPhase.Throttled => ("Throt", UIColors.Orange, ConsoleColor.DarkYellow),
                    _ => ("Auto", UIColors.Gray, ConsoleColor.Gray)
                };
                thrGroup.Add(new ColoredSegment(
                    string.Format(CultureInfo.InvariantCulture, " [{0} {1}/{2}]", phaseTag, sched.EffectiveMaxWorkers, sched.MaxAdaptiveWorkers),
                    Fg: phaseColor,
                    Bold: false,
                    FallbackFg: phaseFallback));
            }

            row1Groups.Add(thrGroup);

            row1Groups.Add(
            [
                new ColoredSegment($"{_strings.StatusIdleShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                new ColoredSegment(status.IdleWorkers.ToString(CultureInfo.InvariantCulture), Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
            ]);

            row1Groups.Add(
            [
                new ColoredSegment($"{_strings.StatusStealsShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                new ColoredSegment(
                    status.StealCount.ToString(CultureInfo.InvariantCulture),
                    Fg: status.StealCount > 0 ? UIColors.Yellow : UIColors.Gray,
                    FallbackFg: status.StealCount > 0 ? ConsoleColor.Yellow : ConsoleColor.Gray)
            ]);

            if (sched != null && sched.HedgeStartedCount > 0)
            {
                row1Groups.Add(
                [
                    new ColoredSegment($"{_strings.StatusHedgeShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(
                        _strings.StatusHedgeSummary(sched.HedgeStartedCount, sched.HedgeWonCount),
                        Fg: sched.HedgeWonCount > 0 ? UIColors.BrightGreen : UIColors.Yellow,
                        FallbackFg: sched.HedgeWonCount > 0 ? ConsoleColor.Green : ConsoleColor.Yellow)
                ]);
            }

            row1Groups.Add(
            [
                new ColoredSegment($"{_strings.StatusChunks}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                new ColoredSegment(
                    string.Format(CultureInfo.InvariantCulture, "{0}/{1}", status.CompletedChunks, status.TotalChunks),
                    Fg: UIColors.BrightGreen,
                    FallbackFg: ConsoleColor.Green)
            ]);

            if (status.SpeedLimitBytesPerSecond > 0)
            {
                row1Groups.Add(
                [
                    new ColoredSegment(
                        _strings.StatusSpeedLimitTag(FileHelper.FormatSpeed(status.SpeedLimitBytesPerSecond)),
                        Fg: UIColors.Yellow,
                        Bold: true,
                        FallbackFg: ConsoleColor.Yellow)
                ]);
            }

            if (sched != null && (sched.FastestWorkerBps > 0.0 || sched.SlowestWorkerBps > 0.0))
            {
                row1Groups.Add(
                [
                    new ColoredSegment("W: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(
                        $"{PerformanceMonitor.FormatCompactRate(sched.SlowestWorkerBps)}~{PerformanceMonitor.FormatCompactRate(sched.FastestWorkerBps)}",
                        Fg: UIColors.White,
                        FallbackFg: ConsoleColor.White)
                ]);
            }

            if (status.ProgressPercent >= 90.0 && sched?.SlowestActiveChunkIndex is int slowChunkIdx)
            {
                string remText = PerformanceMonitor.FormatCompactBytes(Math.Max(0L, sched.SlowestActiveChunkRemainingBytes));
                row1Groups.Add(
                [
                    new ColoredSegment(
                        string.Format(CultureInfo.InvariantCulture, "Slow: #{0} ({1})", slowChunkIdx, remText),
                        Fg: UIColors.Orange,
                        Bold: true,
                        FallbackFg: ConsoleColor.DarkYellow)
                ]);
            }

            // --- Status Row 2 ---
            // Conn: act/tot (Reuse%) RTT: Xms (±Yms) │ IP/CDN Route │ Retry: N (breakdown) │ ChanQ: Q │ HMAC/Integrity │ HTTP │ TLS
            var row2Groups = new List<IReadOnlyList<ColoredSegment>>(10);

            if (dt != null)
            {
                string connText = dt.TotalRequests > 0
                    ? string.Format(
                        CultureInfo.InvariantCulture,
                        "{0}/{1} ({2:F0}%)",
                        dt.NewConnections,
                        dt.TotalRequests,
                        Math.Clamp(dt.ConnectionReuseRate, 0.0, 100.0))
                    : "0/0";
                row2Groups.Add(
                [
                    new ColoredSegment("Conn: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(connText, Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                ]);

                if (dt.RttMs > 0.0)
                {
                    string rttText = dt.JitterMs > 0.0
                        ? string.Format(CultureInfo.InvariantCulture, "{0:F0}ms (±{1:F0}ms)", dt.RttMs, dt.JitterMs)
                        : string.Format(CultureInfo.InvariantCulture, "{0:F0}ms", dt.RttMs);
                    row2Groups.Add(
                    [
                        new ColoredSegment("RTT: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                        new ColoredSegment(rttText, Fg: dt.RttMs >= 250.0 ? UIColors.Yellow : UIColors.BrightGreen, FallbackFg: dt.RttMs >= 250.0 ? ConsoleColor.Yellow : ConsoleColor.Green)
                    ]);
                }

                string routeSummary = FormatEndpointRoute(dt);
                if (!string.IsNullOrEmpty(routeSummary))
                {
                    row2Groups.Add(
                    [
                        new ColoredSegment(routeSummary, Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                    ]);
                }

                // Retry breakdown: gray if 0, yellow/red if >0
                (string retryValue, Rgb retryFg, ConsoleColor retryFallback) = FormatRetrySummary(dt);
                row2Groups.Add(
                [
                    new ColoredSegment("Retry: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(retryValue, Fg: retryFg, Bold: dt.TotalRetryCount > 0, FallbackFg: retryFallback)
                ]);
            }

            if (sched != null)
            {
                row2Groups.Add(
                [
                    new ColoredSegment("ChanQ: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(sched.QueuedChunkCount.ToString(CultureInfo.InvariantCulture), Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                ]);
            }

            if (!string.IsNullOrWhiteSpace(dt?.IntegrityBadge))
            {
                string badge = dt.IntegrityBadge.Trim();
                (Rgb badgeColor, ConsoleColor badgeFallback) = badge.Contains("Mismatch", StringComparison.OrdinalIgnoreCase)
                    ? (UIColors.Red, ConsoleColor.Red)
                    : badge.Contains("Pending", StringComparison.OrdinalIgnoreCase)
                        ? (UIColors.Yellow, ConsoleColor.Yellow)
                        : (UIColors.BrightGreen, ConsoleColor.Green);

                row2Groups.Add(
                [
                    new ColoredSegment(badge, Fg: badgeColor, Bold: false, FallbackFg: badgeFallback)
                ]);
            }

            var row1Sep = new ColoredSegment("  ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);
            var row2Sep = new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);
            var row4Sep = new ColoredSegment("  │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);
            var leadingSpace = new ColoredSegment(" ", Fg: UIColors.White, FallbackFg: ConsoleColor.White);

            var rows = new List<IReadOnlyList<ColoredSegment>>(6);
            rows.AddRange(WrapGroupsToRows(row1Groups, width, row1Sep));
            if (row2Groups.Count > 0)
            {
                rows.AddRange(WrapGroupsToRows(row2Groups, width, row2Sep));
            }

            List<IReadOnlyList<ColoredSegment>> row3Groups = BuildRightHealthAndHttpGroups(status);
            rows.AddRange(WrapGroupsToRows(row3Groups, width, row2Sep, leadingSpace));

            // Row 4: Dedicated Server Physical Location + Live Strategy line directly under the health/HTTP/TLS row.
            if (dt != null)
            {
                string unknownLabel = _strings.IsZhCn ? "未知(Unknown)" : "Unknown";
                string locText = !string.IsNullOrWhiteSpace(dt.ServerLocation)
                    ? dt.ServerLocation.Trim()
                    : unknownLabel;
                Rgb locFg = !string.IsNullOrWhiteSpace(dt.ServerLocation)
                    ? UIColors.White
                    : UIColors.Gray;
                ConsoleColor locFallback = !string.IsNullOrWhiteSpace(dt.ServerLocation)
                    ? ConsoleColor.White
                    : ConsoleColor.Gray;

                var row4Groups = new List<IReadOnlyList<ColoredSegment>>(3)
                {
                    new ColoredSegment[]
                    {
                        new($"{_strings.StatusLocationLabel}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                        new(locText, Fg: locFg, FallbackFg: locFallback)
                    }
                };

                if (sched != null)
                {
                    string effKey = Configuration.ConsoleAppSettings.StrategyToKey(sched.EffectiveStrategy);
                    string stratLabel = _strings.ConfirmBarStrategy;
                    bool isAuto = sched.RequestedStrategy == Core.Models.DownloadStrategy.Auto;
                    string stratVal = isAuto
                        ? _strings.FormatStrategyDisplay(
                            isAuto: true,
                            effectiveStrategyKey: effKey,
                            elapsed: TimeSpan.FromSeconds(sched.StrategyElapsedSeconds))
                        : _strings.FormatStrategyDisplay(
                            isAuto: false,
                            effectiveStrategyKey: effKey,
                            configuredWorkers: sched.ConfiguredWorkers,
                            maxWorkers: sched.MaxAdaptiveWorkers);

                    var stratGroup = new List<ColoredSegment>(4)
                    {
                        new($"{stratLabel}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                        new(stratVal, Fg: UIColors.Yellow, Bold: false, FallbackFg: ConsoleColor.Yellow)
                    };

                    if (sched.RateLimitCooldownRemainingSeconds > 0.05)
                    {
                        int remainSec = Math.Max(1, (int)Math.Ceiling(sched.RateLimitCooldownRemainingSeconds));
                        stratGroup.Add(new ColoredSegment(
                            _strings.StatusThrottleCooldownTag(remainSec),
                            Fg: UIColors.Red,
                            Bold: true,
                            FallbackFg: ConsoleColor.Red));
                    }
                    else if (sched.AdaptivePhase == AdaptiveScalingPhase.Throttled)
                    {
                        stratGroup.Add(new ColoredSegment(
                            _strings.StatusThrottledTag,
                            Fg: UIColors.Orange,
                            Bold: true,
                            FallbackFg: ConsoleColor.DarkYellow));
                    }
                    else if (sched.StrategyDowngradeCount > 0)
                    {
                        stratGroup.Add(new ColoredSegment(
                            _strings.StatusDowngradedTag(sched.StrategyDowngradeCount),
                            Fg: UIColors.Orange,
                            Bold: false,
                            FallbackFg: ConsoleColor.DarkYellow));
                    }

                    row4Groups.Add(stratGroup);

                    if (sched.TotalMirrors > 1)
                    {
                        (Rgb mirrorFg, ConsoleColor mirrorFallback) = ResolveMirrorHealthColor(sched.AvailableMirrors, sched.TotalMirrors);
                        row4Groups.Add(
                        [
                            new ColoredSegment($"{_strings.StatusMirrorsShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                            new ColoredSegment(
                                _strings.StatusMirrorsSummary(sched.AvailableMirrors, sched.TotalMirrors),
                                Fg: mirrorFg,
                                Bold: false,
                                FallbackFg: mirrorFallback)
                        ]);
                    }
                }

                rows.AddRange(WrapGroupsToRows(row4Groups, width, row4Sep, leadingSpace));
            }

            return rows;
        }

        private static (Rgb Fg, ConsoleColor Fallback) ResolveMirrorHealthColor(int available, int total)
        {
            if (available <= 0)
            {
                return (UIColors.Red, ConsoleColor.Red);
            }

            if (available < total)
            {
                return (UIColors.Yellow, ConsoleColor.Yellow);
            }

            return (UIColors.BrightGreen, ConsoleColor.Green);
        }

        private static List<IReadOnlyList<ColoredSegment>> WrapLogSegments(
            IReadOnlyList<ColoredSegment> segments,
            int maxWidth,
            int maxLinesPerEntry = 3)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>(2);
            if (segments == null || segments.Count == 0 || maxWidth <= 0)
            {
                lines.Add(Array.Empty<ColoredSegment>());
                return lines;
            }

            const string continuationIndent = "  ";
            int indentWidth = TextWidth.Measure(continuationIndent);
            var currentLine = new List<ColoredSegment>(segments.Count);
            int currentWidth = 0;

            void FlushLine()
            {
                lines.Add(currentLine.ToArray());
                currentLine.Clear();
                currentLine.Add(new ColoredSegment(continuationIndent, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
                currentWidth = indentWidth;
            }

            for (int s = 0; s < segments.Count; s++)
            {
                ColoredSegment seg = segments[s];
                string text = seg.Text ?? string.Empty;
                if (text.Length == 0)
                {
                    continue;
                }

                int idx = 0;
                while (idx < text.Length)
                {
                    int remainingWidth = maxWidth - currentWidth;
                    if (remainingWidth <= 0)
                    {
                        if (lines.Count + 1 >= maxLinesPerEntry)
                        {
                            goto DoneWrapping;
                        }

                        FlushLine();
                        remainingWidth = maxWidth - currentWidth;
                    }

                    // Consume as many characters as fit into remainingWidth, preferring a space break when wrapping.
                    int takeWidth = 0;
                    int end = idx;
                    int lastSpaceEnd = -1;

                    while (end < text.Length)
                    {
                        char ch = text[end];
                        if (ch is '\r' or '\n' or '\0')
                        {
                            end++;
                            continue;
                        }

                        int cw = TextWidth.IsWide(ch) ? 2 : 1;
                        if (takeWidth + cw > remainingWidth)
                        {
                            break;
                        }

                        takeWidth += cw;
                        end++;
                        if (ch == ' ')
                        {
                            lastSpaceEnd = end;
                        }
                    }

                    bool wrappedMidSegment = end < text.Length;
                    if (wrappedMidSegment && lastSpaceEnd > idx && lines.Count + 1 < maxLinesPerEntry)
                    {
                        end = lastSpaceEnd;
                    }
                    else if (end == idx)
                    {
                        if (lines.Count + 1 >= maxLinesPerEntry)
                        {
                            goto DoneWrapping;
                        }

                        FlushLine();
                        continue;
                    }

                    string slice = text[idx..end];
                    if (wrappedMidSegment && lines.Count + 1 >= maxLinesPerEntry)
                    {
                        slice = TextWidth.Ellipsize(slice, remainingWidth);
                        currentLine.Add(seg with { Text = slice });
                        goto DoneWrapping;
                    }

                    currentLine.Add(seg with { Text = slice });
                    currentWidth += TextWidth.Measure(slice);
                    idx = end;

                    if (wrappedMidSegment)
                    {
                        if (lines.Count + 1 >= maxLinesPerEntry)
                        {
                            goto DoneWrapping;
                        }

                        FlushLine();
                        while (idx < text.Length && text[idx] == ' ')
                        {
                            idx++;
                        }
                    }
                }
            }

        DoneWrapping:
            if (currentLine.Count > 0)
            {
                lines.Add(currentLine.ToArray());
            }

            return lines;
        }

        private static string FormatEndpointRoute(DownloadTelemetrySnapshot dt)
        {
            string route = string.IsNullOrWhiteSpace(dt.RouteLabel) ? "Direct" : dt.RouteLabel.Trim();
            bool hasIp = !string.IsNullOrWhiteSpace(dt.RemoteIp);
            bool hasCdn = !string.IsNullOrWhiteSpace(dt.ServerOrCdnHint);

            if (hasIp && hasCdn)
            {
                return $"{dt.RemoteIp} ({dt.ServerOrCdnHint}) {route}";
            }

            if (hasIp)
            {
                return $"{dt.RemoteIp} {route}";
            }

            if (hasCdn)
            {
                return $"{dt.ServerOrCdnHint} {route}";
            }

            return route;
        }

        private static (string Text, Rgb Fg, ConsoleColor Fallback) FormatRetrySummary(DownloadTelemetrySnapshot dt)
        {
            if (dt.TotalRetryCount <= 0)
            {
                return ("0", UIColors.Gray, ConsoleColor.Gray);
            }

            var parts = new List<string>(5);
            if (dt.Retry429Count > 0) parts.Add($"429:{dt.Retry429Count}");
            if (dt.Retry503Count > 0) parts.Add($"503:{dt.Retry503Count}");
            if (dt.RetryTimeoutCount > 0) parts.Add($"TO:{dt.RetryTimeoutCount}");
            if (dt.RetryResetCount > 0) parts.Add($"RST:{dt.RetryResetCount}");
            if (dt.RetryOtherCount > 0) parts.Add($"Oth:{dt.RetryOtherCount}");

            string text = parts.Count > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0} ({1})", dt.TotalRetryCount, string.Join(' ', parts))
                : dt.TotalRetryCount.ToString(CultureInfo.InvariantCulture);

            bool isSevere = dt.Retry429Count > 0 || dt.Retry503Count > 0 || dt.TotalRetryCount >= 5;
            return isSevere
                ? (text, UIColors.Red, ConsoleColor.Red)
                : (text, UIColors.Yellow, ConsoleColor.Yellow);
        }

        internal static IReadOnlyList<IReadOnlyList<ColoredSegment>> WrapGroupsToRows(
            IReadOnlyList<IReadOnlyList<ColoredSegment>> groups,
            int width,
            ColoredSegment separator,
            ColoredSegment? leadingSegment = null)
        {
            var rows = new List<IReadOnlyList<ColoredSegment>>(2);
            if (groups == null || groups.Count == 0)
            {
                return rows;
            }

            int sepWidth = TextWidth.Measure(separator.Text);
            int leadWidth = leadingSegment.HasValue ? TextWidth.Measure(leadingSegment.Value.Text) : 0;

            var currentRow = new List<ColoredSegment>(24);
            int currentWidth = 0;

            void StartRow()
            {
                currentRow = new List<ColoredSegment>(24);
                currentWidth = 0;
                if (leadingSegment.HasValue && leadWidth < width)
                {
                    currentRow.Add(leadingSegment.Value);
                    currentWidth = leadWidth;
                }
            }

            StartRow();

            for (int i = 0; i < groups.Count; i++)
            {
                IReadOnlyList<ColoredSegment> group = groups[i];
                int groupWidth = MeasureSegments(group);
                bool hasItems = currentWidth > leadWidth;
                int needed = hasItems ? sepWidth + groupWidth : groupWidth;

                if (hasItems && currentWidth + needed > width)
                {
                    rows.Add(currentRow);
                    StartRow();
                    hasItems = false;
                }

                if (hasItems)
                {
                    currentRow.Add(separator);
                    currentWidth += sepWidth;
                }

                for (int s = 0; s < group.Count; s++)
                {
                    currentRow.Add(group[s]);
                }

                currentWidth += groupWidth;
            }

            if (currentRow.Count > 0)
            {
                rows.Add(currentRow);
            }

            return rows;
        }

        private static IReadOnlyList<ColoredSegment> BuildTransferStatsWithPercentSegments(
            double progressPercent,
            IReadOnlyList<ColoredSegment> transferStats,
            string? stateText,
            int spinnerFrame)
        {
            double clamped = ClampProgressPercent(progressPercent);
            string pctText = string.Format(CultureInfo.InvariantCulture, " {0:F1}%", clamped);
            var segments = new List<ColoredSegment>(transferStats.Count + 3)
            {
                BuildSpinnerSegment(clamped, stateText, spinnerFrame),
                new(pctText, Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White),
                new(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
            };

            for (int i = 0; i < transferStats.Count; i++)
            {
                segments.Add(transferStats[i]);
            }

            return segments;
        }

        private static double ClampProgressPercent(double progressPercent)
        {
            return double.IsNaN(progressPercent) || double.IsInfinity(progressPercent)
                ? 0.0
                : Math.Clamp(progressPercent, 0.0, 100.0);
        }

        private static IReadOnlyList<ColoredSegment> BuildIdmProgressBarSegments(
            double progressPercent,
            byte[]? workerBuckets,
            int width,
            bool includePercent = false)
        {
            double clamped = ClampProgressPercent(progressPercent);

            string? pctText = includePercent
                ? string.Format(CultureInfo.InvariantCulture, "{0,5:F1}%", clamped)
                : null;
            int pctSuffixWidth = pctText != null ? TextWidth.Measure(pctText) + 1 : 0; // ' ' + pctText
            int barCols = Math.Max(4, width - pctSuffixWidth - 2); // '[' + bar + ']' (+ optional ' ' + pctText)

            var segments = new List<ColoredSegment>(16)
            {
                new("[", Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White)
            };

            if (workerBuckets is { Length: > 0 })
            {
                int bucketLen = workerBuckets.Length;
                byte currentBucket = 255;
                int runLength = 0;

                for (int i = 0; i < barCols; i++)
                {
                    int idx = (int)((long)i * bucketLen / barCols);
                    if (idx >= bucketLen)
                    {
                        idx = bucketLen - 1;
                    }

                    byte b = workerBuckets[idx];
                    byte normalized = b == 1 ? (byte)1 : b == 2 ? (byte)2 : (byte)0;
                    if (normalized == currentBucket)
                    {
                        runLength++;
                    }
                    else
                    {
                        if (runLength > 0)
                        {
                            segments.Add(CreateIdmRunSegment(currentBucket, runLength));
                        }

                        currentBucket = normalized;
                        runLength = 1;
                    }
                }

                if (runLength > 0)
                {
                    segments.Add(CreateIdmRunSegment(currentBucket, runLength));
                }
            }
            else
            {
                int filledCols = Math.Clamp((int)Math.Round(clamped / 100.0 * barCols), 0, barCols);
                int emptyCols = Math.Max(0, barCols - filledCols);

                if (filledCols > 0)
                {
                    segments.Add(new ColoredSegment(
                        new string('█', filledCols),
                        Fg: UIColors.BrightGreen,
                        FallbackFg: ConsoleColor.Green));
                }

                if (emptyCols > 0)
                {
                    segments.Add(new ColoredSegment(
                        new string('░', emptyCols),
                        Fg: UIColors.DarkGray,
                        FallbackFg: ConsoleColor.DarkGray));
                }
            }

            segments.Add(new ColoredSegment("]", Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White));
            if (pctText != null)
            {
                segments.Add(new ColoredSegment(" " + pctText, Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White));
            }

            return segments;
        }

        private static ColoredSegment CreateIdmRunSegment(byte bucketState, int count)
        {
            return bucketState switch
            {
                1 => new ColoredSegment(new string('█', count), Fg: IdmDarkGreen, FallbackFg: ConsoleColor.DarkGreen),
                2 => new ColoredSegment(new string('█', count), Fg: IdmLightGreen, FallbackFg: ConsoleColor.Green),
                _ => new ColoredSegment(new string('░', count), Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
            };
        }

        internal static string FormatHttpStatus(int statusCode)
        {
            string? reason = statusCode switch
            {
                200 => "OK",
                206 => "Partial Content",
                301 => "Moved Permanently",
                302 => "Found",
                304 => "Not Modified",
                307 => "Temporary Redirect",
                308 => "Permanent Redirect",
                400 => "Bad Request",
                401 => "Unauthorized",
                403 => "Forbidden",
                404 => "Not Found",
                405 => "Method Not Allowed",
                408 => "Request Timeout",
                412 => "Precondition Failed",
                416 => "Range Not Satisfiable",
                421 => "Misdirected Request",
                425 => "Too Early",
                429 => "Too Many Requests",
                499 => "Client Closed Request",
                500 => "Internal Server Error",
                502 => "Bad Gateway",
                503 => "Service Unavailable",
                504 => "Gateway Timeout",
                520 => "Web Server Error",
                521 => "Web Server Down",
                522 => "Connection Timed Out",
                523 => "Origin Unreachable",
                524 => "Timeout Occurred",
                530 => "Origin DNS Error",
                _ => Enum.IsDefined(typeof(HttpStatusCode), statusCode)
                    ? SplitPascalCase(((HttpStatusCode)statusCode).ToString())
                    : null
            };

            return string.IsNullOrEmpty(reason)
                ? string.Format(CultureInfo.InvariantCulture, "HTTP {0}", statusCode)
                : string.Format(CultureInfo.InvariantCulture, "HTTP {0} {1}", statusCode, reason);
        }

        private static string SplitPascalCase(string enumName)
        {
            if (string.IsNullOrEmpty(enumName))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(enumName.Length + 6);
            for (int i = 0; i < enumName.Length; i++)
            {
                char c = enumName[i];
                if (i > 0 && char.IsUpper(c) &&
                    (char.IsLower(enumName[i - 1]) || (i + 1 < enumName.Length && char.IsLower(enumName[i + 1]))))
                {
                    sb.Append(' ');
                }

                sb.Append(c);
            }

            return sb.ToString();
        }

        internal static (Rgb Fg, ConsoleColor Fallback) ResolveHttpStatusColor(int statusCode)
        {
            if (statusCode >= 200 && statusCode <= 299)
            {
                return (UIColors.Green, ConsoleColor.Green);
            }

            if (statusCode >= 300 && statusCode <= 399)
            {
                return (UIColors.Cyan, ConsoleColor.Cyan);
            }

            if (IsRetryableHttpStatus(statusCode))
            {
                return (UIColors.Orange, ConsoleColor.DarkYellow);
            }

            return (UIColors.Red, ConsoleColor.Red);
        }

        private static bool IsRetryableHttpStatus(int code)
        {
            return code is 408 or 421 or 425 or 429 or 499
                or 500 or 502 or 503 or 504 or 530
                || (code >= 520 && code <= 524);
        }

        private static Rgb ResolveStateColor(string stateText)
        {
            if (string.IsNullOrWhiteSpace(stateText))
            {
                return UIColors.Gray;
            }

            if (stateText.Contains("下载中", StringComparison.Ordinal) ||
                stateText.Contains("Downloading", StringComparison.OrdinalIgnoreCase))
            {
                return UIColors.BrightGreen;
            }

            if (stateText.Contains("暂停", StringComparison.Ordinal) ||
                stateText.Contains("Paus", StringComparison.OrdinalIgnoreCase))
            {
                return UIColors.Yellow;
            }

            if (stateText.Contains("完成", StringComparison.Ordinal) ||
                stateText.Contains("Completed", StringComparison.OrdinalIgnoreCase))
            {
                return UIColors.Green;
            }

            if (stateText.Contains("失败", StringComparison.Ordinal) ||
                stateText.Contains("取消", StringComparison.Ordinal) ||
                stateText.Contains("Fail", StringComparison.OrdinalIgnoreCase) ||
                stateText.Contains("Cancel", StringComparison.OrdinalIgnoreCase))
            {
                return UIColors.Red;
            }

            return UIColors.Cyan;
        }

    }
}
