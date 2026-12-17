using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SuperDownload.ConsoleApp.Localization;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Point-in-time process resource utilization metrics for the download session screen.
    /// 下载会话屏幕使用的进程资源占用快照。
    /// </summary>
    public readonly record struct PerformanceSnapshot(
        double CpuPercent,
        long WorkingSetBytes,
        long TotalMemoryBytes,
        double MemoryPercent,
        int ThreadCount,
        int HandleCount,
        long DiskWriteBytes,
        double DiskWriteBytesPerSecond,
        double GcPausePercent);

    /// <summary>
    /// Cross-platform process performance sampler and dual-style renderer (<c>htop</c> meters and purple <c>text</c> bar).
    /// 跨平台进程性能采样器与双风格渲染器（原生 <c>htop</c> 仪表条与紫色 <c>text</c> 摘要栏）。
    /// </summary>
    public sealed class PerformanceMonitor
    {
        private readonly object _sampleLock = new();
        private readonly Process _currentProcess = Process.GetCurrentProcess();

        private bool _hasBaseline;
        private long _lastTimestamp;
        private TimeSpan _lastCpuTime;
        private long _lastDiskWriteBytes;
        private TimeSpan _lastGcPauseDuration;

        /// <summary>
        /// Samples current CPU, memory, threads, handles, disk write throughput, and GC pause percentage.
        /// 采样当前 CPU、内存、线程数、句柄数、磁盘写入吞吐与 GC 暂停占比。
        /// </summary>
        public PerformanceSnapshot Sample(long engineWrittenBytesFallback = 0)
        {
            lock (_sampleLock)
            {
                try
                {
                    _currentProcess.Refresh();
                }
                catch
                {
                    // Ignore transient refresh failures.
                }

                long now = Stopwatch.GetTimestamp();

                TimeSpan cpuTime = TimeSpan.Zero;
                try { cpuTime = _currentProcess.TotalProcessorTime; } catch { }

                long workingSet = 0;
                try { workingSet = Math.Max(0L, _currentProcess.WorkingSet64); } catch { }

                long totalMemory = 0;
                try { totalMemory = Math.Max(0L, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes); } catch { }

                double memoryPercent = totalMemory > 0
                    ? Math.Clamp((double)workingSet / totalMemory * 100.0, 0.0, 100.0)
                    : 0.0;

                int threadCount = 0;
                try { threadCount = _currentProcess.Threads.Count; } catch { }

                int handleCount = 0;
                try { handleCount = _currentProcess.HandleCount; } catch { }

                long diskWriteBytes = ReadDiskWriteBytes(engineWrittenBytesFallback);
                TimeSpan gcPause = ReadGcPauseDuration();

                double cpuPercent = 0.0;
                double diskWriteBytesPerSecond = 0.0;
                double gcPausePercent = 0.0;

                if (_hasBaseline)
                {
                    double elapsedSeconds = Stopwatch.GetElapsedTime(_lastTimestamp, now).TotalSeconds;
                    if (elapsedSeconds > 0.001)
                    {
                        double cpuDeltaSeconds = Math.Max(0.0, (cpuTime - _lastCpuTime).TotalSeconds);
                        int coreCount = Math.Max(1, Environment.ProcessorCount);
                        cpuPercent = Math.Clamp(cpuDeltaSeconds / (elapsedSeconds * coreCount) * 100.0, 0.0, 100.0);

                        long diskDelta = Math.Max(0L, diskWriteBytes - _lastDiskWriteBytes);
                        diskWriteBytesPerSecond = diskDelta / elapsedSeconds;

                        double gcDeltaSeconds = Math.Max(0.0, (gcPause - _lastGcPauseDuration).TotalSeconds);
                        gcPausePercent = Math.Clamp(gcDeltaSeconds / elapsedSeconds * 100.0, 0.0, 100.0);
                    }
                }

                _hasBaseline = true;
                _lastTimestamp = now;
                _lastCpuTime = cpuTime;
                _lastDiskWriteBytes = diskWriteBytes;
                _lastGcPauseDuration = gcPause;

                return new PerformanceSnapshot(
                    CpuPercent: cpuPercent,
                    WorkingSetBytes: workingSet,
                    TotalMemoryBytes: totalMemory,
                    MemoryPercent: memoryPercent,
                    ThreadCount: threadCount,
                    HandleCount: handleCount,
                    DiskWriteBytes: diskWriteBytes,
                    DiskWriteBytesPerSecond: diskWriteBytesPerSecond,
                    GcPausePercent: gcPausePercent);
            }
        }

        /// <summary>
        /// Renders the performance bar in either <c>"htop"</c> (default, native meters without purple background)
        /// or <c>"text"</c> (purple background summary), wrapping cleanly onto 2 rows on narrow terminals.
        /// 按 <c>"htop"</c>（默认无紫底原生仪表条）或 <c>"text"</c>（紫底紧凑文本）渲染性能栏，并在窄终端下自动折行。
        /// </summary>
        public static IReadOnlyList<IReadOnlyList<ColoredSegment>> Render(
            PerformanceSnapshot snap,
            string style,
            int width,
            ConsoleStrings strings)
        {
            if (width <= 0)
            {
                return Array.Empty<IReadOnlyList<ColoredSegment>>();
            }

            if (string.Equals(style, "text", StringComparison.OrdinalIgnoreCase))
            {
                return RenderTextStyle(snap, width, strings);
            }

            return RenderHtopStyle(snap, width, strings);
        }

        private static IReadOnlyList<IReadOnlyList<ColoredSegment>> RenderHtopStyle(
            PerformanceSnapshot snap,
            int width,
            ConsoleStrings strings)
        {
            Rgb cpuFill = snap.CpuPercent >= 80.0
                ? UIColors.Red
                : snap.CpuPercent >= 50.0
                    ? UIColors.Yellow
                    : UIColors.Green;

            Rgb memFill = snap.MemoryPercent >= 85.0
                ? UIColors.Red
                : snap.MemoryPercent >= 60.0
                    ? UIColors.Cyan
                    : UIColors.Green;

            string cpuRight = string.Format(CultureInfo.InvariantCulture, "{0:F1}%", snap.CpuPercent);
            string memRight = snap.TotalMemoryBytes > 0
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}/{1} {2:F1}%",
                    FormatCompactBytes(snap.WorkingSetBytes),
                    FormatCompactBytes(snap.TotalMemoryBytes),
                    snap.MemoryPercent)
                : FormatCompactBytes(snap.WorkingSetBytes);

            // Size meter bars adaptively so they stay compact on narrow widths and roomy on wide terminals.
            int cpuBarWidth = Math.Clamp(width >= 110 ? 14 : 10, Math.Max(6, cpuRight.Length + 2), 18);
            int memBarWidth = Math.Clamp(width >= 110 ? 22 : 18, Math.Max(10, memRight.Length + 2), 26);

            var groups = new List<IReadOnlyList<ColoredSegment>>(6)
            {
                HtopBar.Meter(strings.PerfCpuLabel, snap.CpuPercent, cpuRight, cpuBarWidth, cpuFill),
                HtopBar.Meter(strings.PerfMemLabel, snap.MemoryPercent, memRight, memBarWidth, memFill),
                BuildHtopMetric(strings.PerfThreadsLabel, snap.ThreadCount.ToString(CultureInfo.InvariantCulture)),
                BuildHtopMetric(strings.PerfHandlesLabel, snap.HandleCount.ToString(CultureInfo.InvariantCulture)),
                BuildHtopMetric(
                    strings.PerfDiskWriteLabel,
                    $"{FormatCompactBytes(snap.DiskWriteBytes)} @ {FormatCompactRate(snap.DiskWriteBytesPerSecond)}"),
                BuildHtopMetric(
                    strings.PerfGcLabel,
                    string.Format(CultureInfo.InvariantCulture, "{0:F1}%", snap.GcPausePercent))
            };

            return WrapSegmentGroups(
                groups,
                width,
                separator: new ColoredSegment("  ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                padBg: null);
        }

        private static IReadOnlyList<IReadOnlyList<ColoredSegment>> RenderTextStyle(
            PerformanceSnapshot snap,
            int width,
            ConsoleStrings strings)
        {
            Rgb bg = UIColors.PerfPurpleBg;

            string memValue = snap.TotalMemoryBytes > 0
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} ({1:F1}%)",
                    FormatCompactBytes(snap.WorkingSetBytes),
                    snap.MemoryPercent)
                : FormatCompactBytes(snap.WorkingSetBytes);

            var groups = new List<IReadOnlyList<ColoredSegment>>(6)
            {
                BuildPurpleMetric(strings.PerfMemLabel, memValue, bg),
                BuildPurpleMetric(strings.PerfCpuLabel, string.Format(CultureInfo.InvariantCulture, "{0:F1}%", snap.CpuPercent), bg),
                BuildPurpleMetric(strings.PerfThreadsLabel, snap.ThreadCount.ToString(CultureInfo.InvariantCulture), bg),
                BuildPurpleMetric(strings.PerfHandlesLabel, snap.HandleCount.ToString(CultureInfo.InvariantCulture), bg),
                BuildPurpleMetric(
                    strings.PerfDiskWriteLabel,
                    $"{FormatCompactBytes(snap.DiskWriteBytes)} ({FormatCompactRate(snap.DiskWriteBytesPerSecond)})",
                    bg),
                BuildPurpleMetric(
                    strings.PerfGcLabel,
                    string.Format(CultureInfo.InvariantCulture, "{0:F1}%", snap.GcPausePercent),
                    bg)
            };

            var separator = new ColoredSegment(
                " | ",
                Fg: UIColors.Gray,
                Bg: bg,
                Bold: false,
                FallbackFg: ConsoleColor.Gray,
                FallbackBg: ConsoleColor.DarkMagenta);

            var leadingPad = new ColoredSegment(
                " ",
                Fg: UIColors.White,
                Bg: bg,
                Bold: false,
                FallbackFg: ConsoleColor.White,
                FallbackBg: ConsoleColor.DarkMagenta);

            return WrapSegmentGroups(groups, width, separator, padBg: bg, leadingSegment: leadingPad);
        }

        private static IReadOnlyList<ColoredSegment> BuildHtopMetric(string label, string value)
        {
            return
            [
                new ColoredSegment($"{label}: ", Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                new ColoredSegment(value, Fg: UIColors.White, Bold: false, FallbackFg: ConsoleColor.White)
            ];
        }

        private static IReadOnlyList<ColoredSegment> BuildPurpleMetric(string label, string value, Rgb bg)
        {
            return
            [
                new ColoredSegment(
                    $"{label}: ",
                    Fg: UIColors.Cyan,
                    Bg: bg,
                    Bold: true,
                    FallbackFg: ConsoleColor.Cyan,
                    FallbackBg: ConsoleColor.DarkMagenta),
                new ColoredSegment(
                    value,
                    Fg: UIColors.White,
                    Bg: bg,
                    Bold: false,
                    FallbackFg: ConsoleColor.White,
                    FallbackBg: ConsoleColor.DarkMagenta)
            ];
        }

        private static IReadOnlyList<IReadOnlyList<ColoredSegment>> WrapSegmentGroups(
            IReadOnlyList<IReadOnlyList<ColoredSegment>> groups,
            int width,
            ColoredSegment separator,
            Rgb? padBg,
            ColoredSegment? leadingSegment = null)
        {
            var rows = new List<IReadOnlyList<ColoredSegment>>(2);
            var currentRow = new List<ColoredSegment>();
            int currentWidth = 0;

            int sepWidth = TextWidth.Measure(separator.Text);
            int leadWidth = leadingSegment.HasValue ? TextWidth.Measure(leadingSegment.Value.Text) : 0;

            void StartRow()
            {
                currentRow = new List<ColoredSegment>();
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

                bool rowHasItems = currentWidth > leadWidth;
                int needed = rowHasItems ? sepWidth + groupWidth : groupWidth;

                if (rowHasItems && currentWidth + needed > width && rows.Count == 0)
                {
                    FinalizeRow(rows, currentRow, currentWidth, width, padBg);
                    StartRow();
                    rowHasItems = false;
                }

                if (rowHasItems)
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
                FinalizeRow(rows, currentRow, currentWidth, width, padBg);
            }

            return rows;
        }

        private static void FinalizeRow(
            List<IReadOnlyList<ColoredSegment>> rows,
            List<ColoredSegment> row,
            int currentWidth,
            int width,
            Rgb? padBg)
        {
            if (padBg.HasValue && currentWidth < width)
            {
                row.Add(new ColoredSegment(
                    new string(' ', width - currentWidth),
                    Fg: UIColors.White,
                    Bg: padBg.Value,
                    Bold: false,
                    FallbackFg: ConsoleColor.White,
                    FallbackBg: ConsoleColor.DarkMagenta));
            }

            rows.Add(row);
        }

        private static int MeasureSegments(IReadOnlyList<ColoredSegment> segments)
        {
            int total = 0;
            for (int i = 0; i < segments.Count; i++)
            {
                total += TextWidth.Measure(segments[i].Text);
            }

            return total;
        }

        internal static string FormatCompactBytes(long bytes)
        {
            double value = Math.Max(0L, bytes);
            if (value < 1024.0)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:F0}B", value);
            }

            value /= 1024.0;
            if (value < 1024.0)
            {
                return FormatCompactNumber(value, "K");
            }

            value /= 1024.0;
            if (value < 1024.0)
            {
                return FormatCompactNumber(value, "M");
            }

            value /= 1024.0;
            if (value < 1024.0)
            {
                return FormatCompactNumber(value, "G");
            }

            value /= 1024.0;
            return FormatCompactNumber(value, "T");
        }

        internal static string FormatCompactRate(double bytesPerSecond)
        {
            double value = double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond)
                ? 0.0
                : Math.Max(0.0, bytesPerSecond);

            if (value < 1024.0)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:F0}B/s", value);
            }

            value /= 1024.0;
            if (value < 1024.0)
            {
                return FormatCompactNumber(value, "K/s");
            }

            value /= 1024.0;
            if (value < 1024.0)
            {
                return FormatCompactNumber(value, "M/s");
            }

            value /= 1024.0;
            return FormatCompactNumber(value, "G/s");
        }

        private static string FormatCompactNumber(double value, string suffix)
        {
            if (value >= 100.0)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:F0}{1}", value, suffix);
            }

            if (value >= 10.0)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:F1}{1}", value, suffix);
            }

            return string.Format(CultureInfo.InvariantCulture, "{0:F2}{1}", value, suffix);
        }

        private static long ReadDiskWriteBytes(long fallback)
        {
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    if (GetProcessIoCounters(GetCurrentProcess(), out IoCounters counters))
                    {
                        return (long)Math.Min(counters.WriteTransferCount, (ulong)long.MaxValue);
                    }
                }
                catch
                {
                    // Fall through to engine fallback.
                }
            }

            return Math.Max(0L, fallback);
        }

        private static TimeSpan ReadGcPauseDuration()
        {
            try
            {
                return GC.GetTotalPauseDuration();
            }
            catch
            {
                return TimeSpan.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessIoCounters(IntPtr hProcess, out IoCounters lpIoCounters);
    }
}
