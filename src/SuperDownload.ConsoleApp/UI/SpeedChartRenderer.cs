using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SuperDownload.ConsoleApp.Localization;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Thread-safe rolling throughput sampler and docked Unicode block-bar chart renderer.
    /// 线程安全的滚动速率采样器与停靠式 Unicode 块状柱形速率图渲染器。
    /// </summary>
    public sealed class SpeedChartRenderer
    {
        private const int DefaultCapacity = 512;
        private static readonly char[] BlockChars = [' ', '▁', '▂', '▃', '▄', '▅', '▆', '▇', '█'];

        private readonly object _lock = new();
        private readonly double[] _ring;
        private int _writeIndex;
        private int _count;
        private double _currentBps;
        private double _sessionPeakBps;
        private double _sessionSumBps;
        private long _sessionSampleCount;

        public SpeedChartRenderer(int capacity = DefaultCapacity)
        {
            _ring = new double[Math.Max(32, capacity)];
        }

        /// <summary>
        /// Records a new throughput sample in bytes per second.
        /// 记录一条新的下载速率采样（字节/秒）。
        /// </summary>
        public void AddSample(double bytesPerSecond)
        {
            double clamped = double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond)
                ? 0.0
                : Math.Max(0.0, bytesPerSecond);

            lock (_lock)
            {
                _ring[_writeIndex] = clamped;
                _writeIndex = (_writeIndex + 1) % _ring.Length;
                if (_count < _ring.Length)
                {
                    _count++;
                }

                _currentBps = clamped;
                if (clamped > _sessionPeakBps)
                {
                    _sessionPeakBps = clamped;
                }

                _sessionSumBps += clamped;
                _sessionSampleCount++;
            }
        }

        /// <summary>
        /// Clears all recorded samples and statistics.
        /// 清空所有采样记录与统计数据。
        /// </summary>
        public void Reset()
        {
            lock (_lock)
            {
                Array.Clear(_ring);
                _writeIndex = 0;
                _count = 0;
                _currentBps = 0.0;
                _sessionPeakBps = 0.0;
                _sessionSumBps = 0.0;
                _sessionSampleCount = 0;
            }
        }

        /// <summary>
        /// Returns current, rolling average, and session peak throughput in bytes per second.
        /// 返回当前速率、平均速率与峰值速率（字节/秒）。
        /// </summary>
        public (double CurrentBps, double AverageBps, double PeakBps, int SampleCount) GetStats()
        {
            lock (_lock)
            {
                double avg = _sessionSampleCount > 0 ? _sessionSumBps / _sessionSampleCount : 0.0;
                return (_currentBps, avg, _sessionPeakBps, _count);
            }
        }

        /// <summary>
        /// Renders a compact single-line Unicode sparkline (e.g. <c>▂▃▅▆█</c>) of the most recent samples.
        /// 渲染最近采样的单行紧凑 Unicode 迷你折线图。
        /// </summary>
        public string RenderSparkline(int width)
        {
            if (width <= 0)
            {
                return string.Empty;
            }

            double[] samples = SnapshotRecent(width, out double windowPeak);
            if (samples.Length == 0)
            {
                return new string('▁', Math.Min(width, 4));
            }

            double scale = Math.Max(windowPeak, 1024.0);
            var sb = new StringBuilder(samples.Length);
            for (int i = 0; i < samples.Length; i++)
            {
                double ratio = Math.Clamp(samples[i] / scale, 0.0, 1.0);
                int level = samples[i] <= 0.0
                    ? 0
                    : Math.Clamp((int)Math.Ceiling(ratio * 8.0), 1, 8);
                sb.Append(BlockChars[level]);
            }

            return sb.ToString();
        }

        /// <summary>
        /// Renders the docked live speed chart with 1 header/scale row and <c>chartRows - 1</c> Unicode block-bar rows.
        /// Returns an empty list if <paramref name="chartRows"/> &lt; 3 or <paramref name="width"/> &lt; 24.
        /// 渲染停靠式实时速率图（1 行标题/统计 + 若干行 Unicode 柱状图）。
        /// </summary>
        public IReadOnlyList<IReadOnlyList<ColoredSegment>> RenderChart(
            int width,
            int chartRows,
            ConsoleStrings strings)
        {
            if (chartRows < 3 || width < 24)
            {
                return Array.Empty<IReadOnlyList<ColoredSegment>>();
            }

            int barRows = chartRows - 1;
            const int yAxisLabelWidth = 10; // e.g. " 512Byte/s" or " 120MB/s "
            const int yAxisTotalWidth = yAxisLabelWidth + 1; // + '│'
            int plotWidth = Math.Max(1, width - yAxisTotalWidth);

            double[] samples = SnapshotRecent(plotWidth, out double windowPeak);
            (double currentBps, double avgBps, double sessionPeakBps, _) = GetStats();

            double yMax = ComputeNiceCeiling(Math.Max(windowPeak, currentBps));

            var rows = new List<IReadOnlyList<ColoredSegment>>(chartRows)
            {
                BuildHeaderRow(currentBps, avgBps, sessionPeakBps, yMax, width, strings)
            };

            int padLeftCols = Math.Max(0, plotWidth - samples.Length);
            int totalSubLevels = barRows * 8;
            int midRowIndex = barRows >= 4 ? barRows / 2 : -1;

            for (int r = 0; r < barRows; r++)
            {
                // r = 0 is top row, r = barRows - 1 is bottom row.
                int rowFromBottom = barRows - 1 - r;
                int rowBaseSubLevel = rowFromBottom * 8;

                string yLabel;
                if (r == 0)
                {
                    yLabel = FormatAxisLabel(yMax, yAxisLabelWidth);
                }
                else if (r == barRows - 1)
                {
                    yLabel = FormatAxisZeroLabel(yAxisLabelWidth);
                }
                else if (r == midRowIndex)
                {
                    yLabel = FormatAxisLabel(yMax * 0.5, yAxisLabelWidth);
                }
                else
                {
                    yLabel = new string(' ', yAxisLabelWidth);
                }

                var rowSegments = new List<ColoredSegment>(8)
                {
                    new(yLabel, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new("│", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
                };

                if (padLeftCols > 0)
                {
                    rowSegments.Add(new ColoredSegment(new string(' ', padLeftCols)));
                }

                // Choose gradient color for this vertical band: bottom = cyan, mid = bright green, top = yellow.
                (Rgb bandFg, ConsoleColor bandFallback) = ResolveBandColor(rowFromBottom, barRows);

                var sb = new StringBuilder(samples.Length);
                for (int c = 0; c < samples.Length; c++)
                {
                    double sample = samples[c];
                    int filledSubLevels = sample <= 0.0
                        ? 0
                        : Math.Clamp((int)Math.Round(sample / yMax * totalSubLevels), 1, totalSubLevels);

                    int cellLevel = Math.Clamp(filledSubLevels - rowBaseSubLevel, 0, 8);
                    sb.Append(BlockChars[cellLevel]);
                }

                if (sb.Length > 0)
                {
                    rowSegments.Add(new ColoredSegment(sb.ToString(), Fg: bandFg, Bold: false, FallbackFg: bandFallback));
                }

                rows.Add(rowSegments);
            }

            return rows;
        }

        private static IReadOnlyList<ColoredSegment> BuildHeaderRow(
            double currentBps,
            double avgBps,
            double peakBps,
            double yMax,
            int width,
            ConsoleStrings strings)
        {
            string title = strings.IsZhCn ? "速度曲线" : "Speed";
            string nowLabel = strings.IsZhCn ? "当前" : "Now";
            string avgLabel = strings.IsZhCn ? "均速" : "Avg";
            string peakLabel = strings.IsZhCn ? "峰值" : "Peak";
            string scaleLabel = strings.IsZhCn ? "刻度" : "Max";

            var segments = new List<ColoredSegment>(14)
            {
                new($" {title} ", Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                new("│ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new($"{nowLabel}: ", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                new(PerformanceMonitor.FormatCompactRate(currentBps), Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow),
                new("  ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new($"{avgLabel}: ", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                new(PerformanceMonitor.FormatCompactRate(avgBps), Fg: UIColors.BrightGreen, FallbackFg: ConsoleColor.Green),
                new("  ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new($"{peakLabel}: ", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                new(PerformanceMonitor.FormatCompactRate(peakBps), Fg: UIColors.HtopCyan, FallbackFg: ConsoleColor.Cyan)
            };

            if (width >= 68)
            {
                segments.Add(new ColoredSegment("  │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
                segments.Add(new ColoredSegment($"{scaleLabel}: ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
                segments.Add(new ColoredSegment(
                    PerformanceMonitor.FormatCompactRate(yMax),
                    Fg: UIColors.Gray,
                    FallbackFg: ConsoleColor.Gray));
            }

            return segments;
        }

        private static (Rgb Fg, ConsoleColor Fallback) ResolveBandColor(int rowFromBottom, int barRows)
        {
            if (barRows <= 1)
            {
                return (UIColors.BrightGreen, ConsoleColor.Green);
            }

            double ratio = (double)rowFromBottom / (barRows - 1);
            if (ratio >= 0.72)
            {
                return (UIColors.Yellow, ConsoleColor.Yellow);
            }

            if (ratio >= 0.34)
            {
                return (UIColors.BrightGreen, ConsoleColor.Green);
            }

            return (UIColors.HtopCyan, ConsoleColor.Cyan);
        }

        private static double ComputeNiceCeiling(double peakBps)
        {
            const double minScale = 1024.0; // 1 KB/s floor
            if (peakBps <= minScale)
            {
                return minScale;
            }

            double target = peakBps * 1.12;

            // Round up to a clean human-readable step in binary units (KB/s, MB/s, GB/s).
            double unit = 1024.0;
            while (target >= unit * 1024.0 && unit < 1024.0 * 1024.0 * 1024.0)
            {
                unit *= 1024.0;
            }

            double scaled = target / unit;
            double niceScaled = scaled switch
            {
                <= 1.0 => 1.0,
                <= 2.0 => 2.0,
                <= 5.0 => 5.0,
                <= 10.0 => 10.0,
                <= 20.0 => 20.0,
                <= 50.0 => 50.0,
                <= 100.0 => 100.0,
                <= 200.0 => 200.0,
                <= 500.0 => 500.0,
                _ => Math.Ceiling(scaled / 100.0) * 100.0
            };

            return niceScaled * unit;
        }

        private static string FormatAxisLabel(double bytesPerSecond, int labelWidth)
        {
            string text = PerformanceMonitor.FormatCompactRate(bytesPerSecond);
            if (text.Length > labelWidth - 1)
            {
                text = text[..(labelWidth - 1)];
            }

            return text.PadLeft(labelWidth - 1) + " ";
        }

        private static string FormatAxisZeroLabel(int labelWidth)
        {
            return "0".PadLeft(labelWidth - 1) + " ";
        }

        private double[] SnapshotRecent(int maxCount, out double windowPeak)
        {
            windowPeak = 0.0;
            lock (_lock)
            {
                if (_count == 0 || maxCount <= 0)
                {
                    return Array.Empty<double>();
                }

                int take = Math.Min(_count, maxCount);
                var result = new double[take];
                int startIdx = (_writeIndex - take + _ring.Length) % _ring.Length;
                for (int i = 0; i < take; i++)
                {
                    double v = _ring[(startIdx + i) % _ring.Length];
                    result[i] = v;
                    if (v > windowPeak)
                    {
                        windowPeak = v;
                    }
                }

                return result;
            }
        }
    }
}
