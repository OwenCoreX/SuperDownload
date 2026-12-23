using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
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
        double GcPausePercent,
        int GcGen0 = 0,
        int GcGen1 = 0,
        int GcGen2 = 0,
        double AllocBytesPerSecond = 0.0,
        long? FreeDiskBytes = null,
        long SystemUsedMemoryBytes = 0);

    /// <summary>
    /// Cross-platform process performance sampler and dual-style renderer (<c>htop</c> meters and purple <c>text</c> bar).
    /// 跨平台进程性能采样器与双风格渲染器（原生 <c>htop</c> 仪表条与紫色 <c>text</c> 摘要栏）。
    /// </summary>
    public sealed partial class PerformanceMonitor
    {
        private static readonly TimeSpan FreeDiskSampleInterval = TimeSpan.FromSeconds(5);

        private readonly object _sampleLock = new();
        private readonly Process _currentProcess = Process.GetCurrentProcess();

        private bool _hasBaseline;
        private long _lastTimestamp;
        private TimeSpan _lastCpuTime;
        private long _lastDiskWriteBytes;
        private TimeSpan _lastGcPauseDuration;
        private long _lastAllocatedBytes;

        private long _lastFreeDiskTimestamp;
        private string? _lastFreeDiskRoot;
        private long? _cachedFreeDiskBytes;

        /// <summary>
        /// Samples current CPU, memory, threads, handles, disk write throughput, GC metrics, allocation rate, and free disk space.
        /// 采样当前 CPU、内存、线程数、句柄数、磁盘写入吞吐、GC 指标、分配速率与磁盘剩余空间。
        /// </summary>
        public PerformanceSnapshot Sample(long engineWrittenBytesFallback = 0, string? destinationPath = null)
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

                (long totalMemory, long systemUsedMemory) = ReadSystemMemory();

                double memoryPercent = totalMemory > 0
                    ? Math.Clamp((double)(systemUsedMemory > 0 ? systemUsedMemory : workingSet) / totalMemory * 100.0, 0.0, 100.0)
                    : 0.0;

                int threadCount = 0;
                try { threadCount = _currentProcess.Threads.Count; } catch { }

                int handleCount = 0;
                try { handleCount = _currentProcess.HandleCount; } catch { }

                long diskWriteBytes = ReadDiskWriteBytes(engineWrittenBytesFallback);
                TimeSpan gcPause = ReadGcPauseDuration();
                int gcGen0 = GC.CollectionCount(0);
                int gcGen1 = GC.CollectionCount(1);
                int gcGen2 = GC.CollectionCount(2);
                long totalAllocatedBytes = ReadTotalAllocatedBytes();
                long? freeDiskBytes = ReadFreeDiskBytesThrottled(destinationPath, now);

                double cpuPercent = 0.0;
                double diskWriteBytesPerSecond = 0.0;
                double gcPausePercent = 0.0;
                double allocBytesPerSecond = 0.0;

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

                        long allocDelta = Math.Max(0L, totalAllocatedBytes - _lastAllocatedBytes);
                        allocBytesPerSecond = allocDelta / elapsedSeconds;
                    }
                }

                _hasBaseline = true;
                _lastTimestamp = now;
                _lastCpuTime = cpuTime;
                _lastDiskWriteBytes = diskWriteBytes;
                _lastGcPauseDuration = gcPause;
                _lastAllocatedBytes = totalAllocatedBytes;

                return new PerformanceSnapshot(
                    CpuPercent: cpuPercent,
                    WorkingSetBytes: workingSet,
                    TotalMemoryBytes: totalMemory,
                    MemoryPercent: memoryPercent,
                    ThreadCount: threadCount,
                    HandleCount: handleCount,
                    DiskWriteBytes: diskWriteBytes,
                    DiskWriteBytesPerSecond: diskWriteBytesPerSecond,
                    GcPausePercent: gcPausePercent,
                    GcGen0: gcGen0,
                    GcGen1: gcGen1,
                    GcGen2: gcGen2,
                    AllocBytesPerSecond: allocBytesPerSecond,
                    FreeDiskBytes: freeDiskBytes,
                    SystemUsedMemoryBytes: systemUsedMemory);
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

        /// <summary>
        /// Renders the 2-row Geek telemetry performance bar (Process/GC/Alloc on Row 1; Disk/IO-Lat/Free + Net sparkline on Row 2),
        /// gracefully dropping lower-priority items on narrow terminals.
        /// 渲染 2 行极客遥测性能栏（第 1 行 CPU/内存/线程/句柄/GC/分配；第 2 行磁盘写入/IO延迟/剩余空间/网络迷你图）。
        /// </summary>
        public static IReadOnlyList<IReadOnlyList<ColoredSegment>> RenderGeek(
            PerformanceSnapshot snap,
            string style,
            int width,
            ConsoleStrings strings,
            double? diskIoLatencyMs = null,
            string? netSparkline = null,
            double netAvgBps = 0.0,
            double netPeakBps = 0.0)
        {
            if (width <= 0)
            {
                return Array.Empty<IReadOnlyList<ColoredSegment>>();
            }

            bool isText = string.Equals(style, "text", StringComparison.OrdinalIgnoreCase);
            Rgb? padBg = isText ? UIColors.PerfPurpleBg : null;
            ConsoleColor? fallbackBg = isText ? ConsoleColor.DarkMagenta : null;

            // Row 1: CPU[...] Mem[...] Thr Hnd GC: g0/g1/g2 (p%) Alloc: X/s
            var row1Groups = new List<IReadOnlyList<ColoredSegment>>(6);
            if (isText)
            {
                string memValue = snap.TotalMemoryBytes > 0
                    ? string.Format(
                        CultureInfo.InvariantCulture,
                        "{0}/{1}/{2}",
                        FormatCompactBytes(snap.WorkingSetBytes),
                        FormatCompactBytes(snap.SystemUsedMemoryBytes),
                        FormatCompactBytes(snap.TotalMemoryBytes))
                    : FormatCompactBytes(snap.WorkingSetBytes);

                row1Groups.Add(BuildPurpleMetric(strings.PerfCpuLabel, string.Format(CultureInfo.InvariantCulture, "{0:F1}%", snap.CpuPercent), UIColors.PerfPurpleBg));
                row1Groups.Add(BuildPurpleMetric(strings.PerfMemLabel, memValue, UIColors.PerfPurpleBg));
                row1Groups.Add(BuildPurpleMetric(strings.PerfThreadsLabel, snap.ThreadCount.ToString(CultureInfo.InvariantCulture), UIColors.PerfPurpleBg));
                row1Groups.Add(BuildPurpleMetric(strings.PerfHandlesLabel, snap.HandleCount.ToString(CultureInfo.InvariantCulture), UIColors.PerfPurpleBg));
                row1Groups.Add(BuildPurpleMetric(
                    strings.PerfGcLabel,
                    string.Format(CultureInfo.InvariantCulture, "{0}/{1}/{2} ({3:F1}%)", snap.GcGen0, snap.GcGen1, snap.GcGen2, snap.GcPausePercent),
                    UIColors.PerfPurpleBg));
                row1Groups.Add(BuildPurpleMetric("Alloc", FormatCompactRate(snap.AllocBytesPerSecond), UIColors.PerfPurpleBg));
            }
            else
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
                        "{0}/{1}/{2}",
                        FormatCompactBytes(snap.WorkingSetBytes),
                        FormatCompactBytes(snap.SystemUsedMemoryBytes),
                        FormatCompactBytes(snap.TotalMemoryBytes))
                    : FormatCompactBytes(snap.WorkingSetBytes);

                int cpuBarWidth = Math.Clamp(width >= 120 ? 12 : 8, Math.Max(6, cpuRight.Length + 1), 16);
                int memBarWidth = Math.Clamp(width >= 120 ? 24 : 20, Math.Max(10, memRight.Length + 1), 30);

                row1Groups.Add(HtopBar.Meter(strings.PerfCpuLabel, snap.CpuPercent, cpuRight, cpuBarWidth, cpuFill));
                row1Groups.Add(HtopBar.Meter(strings.PerfMemLabel, snap.MemoryPercent, memRight, memBarWidth, memFill));
                row1Groups.Add(BuildHtopMetric(strings.PerfThreadsLabel, snap.ThreadCount.ToString(CultureInfo.InvariantCulture)));
                row1Groups.Add(BuildHtopMetric(strings.PerfHandlesLabel, snap.HandleCount.ToString(CultureInfo.InvariantCulture)));
                row1Groups.Add(BuildHtopMetric(
                    strings.PerfGcLabel,
                    string.Format(CultureInfo.InvariantCulture, "{0}/{1}/{2} ({3:F1}%)", snap.GcGen0, snap.GcGen1, snap.GcGen2, snap.GcPausePercent)));
                row1Groups.Add(BuildHtopMetric("Alloc", FormatCompactRate(snap.AllocBytesPerSecond)));
            }

            // Row 2: DiskW: X @ Y/s (IO-Lat) Free: Z │ Net: <sparkline> (Avg: A Peak: P)
            string diskValue = $"{FormatCompactBytes(snap.DiskWriteBytes)} @ {FormatCompactRate(snap.DiskWriteBytesPerSecond)}";
            if (diskIoLatencyMs.HasValue && diskIoLatencyMs.Value > 0.0)
            {
                diskValue += string.Format(CultureInfo.InvariantCulture, " ({0:F1}ms)", diskIoLatencyMs.Value);
            }

            var row2Groups = new List<IReadOnlyList<ColoredSegment>>(4)
            {
                isText
                    ? BuildPurpleMetric(strings.PerfDiskWriteLabel, diskValue, UIColors.PerfPurpleBg)
                    : BuildHtopMetric(strings.PerfDiskWriteLabel, diskValue)
            };

            if (snap.FreeDiskBytes.HasValue)
            {
                string freeLabel = strings.IsZhCn ? "剩余" : "Free";
                string freeVal = FormatCompactBytes(snap.FreeDiskBytes.Value);
                row2Groups.Add(isText
                    ? BuildPurpleMetric(freeLabel, freeVal, UIColors.PerfPurpleBg)
                    : BuildHtopMetric(freeLabel, freeVal));
            }

            var netGroup = new List<ColoredSegment>(6)
            {
                new("Net: ", Fg: isText ? UIColors.Cyan : UIColors.HtopCyan, Bg: padBg, Bold: true, FallbackFg: ConsoleColor.Cyan, FallbackBg: fallbackBg)
            };
            if (!string.IsNullOrEmpty(netSparkline))
            {
                netGroup.Add(new ColoredSegment(netSparkline, Fg: UIColors.BrightGreen, Bg: padBg, Bold: false, FallbackFg: ConsoleColor.Green, FallbackBg: fallbackBg));
                netGroup.Add(new ColoredSegment(" ", Fg: UIColors.Gray, Bg: padBg, Bold: false, FallbackFg: ConsoleColor.Gray, FallbackBg: fallbackBg));
            }

            string avgPeakText = $"(Avg: {FormatCompactRate(netAvgBps)} Peak: {FormatCompactRate(netPeakBps)})";
            netGroup.Add(new ColoredSegment(avgPeakText, Fg: UIColors.White, Bg: padBg, Bold: false, FallbackFg: ConsoleColor.White, FallbackBg: fallbackBg));
            row2Groups.Add(netGroup);

            ColoredSegment row1Sep = isText
                ? new ColoredSegment(" | ", Fg: UIColors.Gray, Bg: padBg, Bold: false, FallbackFg: ConsoleColor.Gray, FallbackBg: fallbackBg)
                : new ColoredSegment("  ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);
            ColoredSegment row2Sep = isText
                ? new ColoredSegment(" │ ", Fg: UIColors.Gray, Bg: padBg, Bold: false, FallbackFg: ConsoleColor.Gray, FallbackBg: fallbackBg)
                : new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);
            ColoredSegment? leading = isText
                ? new ColoredSegment(" ", Fg: UIColors.White, Bg: padBg, Bold: false, FallbackFg: ConsoleColor.White, FallbackBg: fallbackBg)
                : null;

            var result = new List<IReadOnlyList<ColoredSegment>>(2)
            {
                BuildSingleFittedRow(row1Groups, width, row1Sep, padBg, leading),
                BuildSingleFittedRow(row2Groups, width, row2Sep, padBg, leading)
            };
            return result;
        }

        private static IReadOnlyList<ColoredSegment> BuildSingleFittedRow(
            IReadOnlyList<IReadOnlyList<ColoredSegment>> groups,
            int width,
            ColoredSegment separator,
            Rgb? padBg,
            ColoredSegment? leadingSegment)
        {
            var row = new List<ColoredSegment>(24);
            int currentWidth = 0;
            int sepWidth = TextWidth.Measure(separator.Text);

            if (leadingSegment.HasValue)
            {
                int leadWidth = TextWidth.Measure(leadingSegment.Value.Text);
                if (leadWidth < width)
                {
                    row.Add(leadingSegment.Value);
                    currentWidth = leadWidth;
                }
            }

            bool hasItems = false;
            for (int i = 0; i < groups.Count; i++)
            {
                IReadOnlyList<ColoredSegment> group = groups[i];
                int groupWidth = MeasureSegments(group);
                int needed = hasItems ? sepWidth + groupWidth : groupWidth;

                // Gracefully drop lower-priority trailing groups when terminal width is narrow.
                if (hasItems && currentWidth + needed > width)
                {
                    break;
                }

                if (hasItems)
                {
                    row.Add(separator);
                    currentWidth += sepWidth;
                }

                for (int s = 0; s < group.Count; s++)
                {
                    row.Add(group[s]);
                }

                currentWidth += groupWidth;
                hasItems = true;
            }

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

            return row;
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
                    "{0}/{1}/{2}",
                    FormatCompactBytes(snap.WorkingSetBytes),
                    FormatCompactBytes(snap.SystemUsedMemoryBytes),
                    FormatCompactBytes(snap.TotalMemoryBytes))
                : FormatCompactBytes(snap.WorkingSetBytes);

            // Size meter bars adaptively so they stay compact on narrow widths and roomy on wide terminals.
            int cpuBarWidth = Math.Clamp(width >= 110 ? 14 : 10, Math.Max(6, cpuRight.Length + 2), 18);
            int memBarWidth = Math.Clamp(width >= 110 ? 24 : 20, Math.Max(10, memRight.Length + 2), 30);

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
                return FormatCompactNumber(value, "KB");
            }

            value /= 1024.0;
            if (value < 1024.0)
            {
                return FormatCompactNumber(value, "MB");
            }

            value /= 1024.0;
            if (value < 1024.0)
            {
                return FormatCompactNumber(value, "GB");
            }

            value /= 1024.0;
            return FormatCompactNumber(value, "TB");
        }

        internal static string FormatCompactRate(double bytesPerSecond)
        {
            double value = double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond)
                ? 0.0
                : Math.Max(0.0, bytesPerSecond);

            if (value < 1024.0)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:F0}Byte/s", value);
            }

            value /= 1024.0;
            if (value < 1024.0)
            {
                return FormatCompactNumber(value, "KB/s");
            }

            value /= 1024.0;
            if (value < 1024.0)
            {
                return FormatCompactNumber(value, "MB/s");
            }

            value /= 1024.0;
            return FormatCompactNumber(value, "GB/s");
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

        private static long ReadTotalAllocatedBytes()
        {
            try
            {
                return Math.Max(0L, GC.GetTotalAllocatedBytes(precise: false));
            }
            catch
            {
                return 0L;
            }
        }

        private long? ReadFreeDiskBytesThrottled(string? destinationPath, long nowTimestamp)
        {
            if (string.IsNullOrWhiteSpace(destinationPath))
            {
                return _cachedFreeDiskBytes;
            }

            try
            {
                string fullPath = Path.GetFullPath(destinationPath);
                string? root = Path.GetPathRoot(fullPath);
                if (string.IsNullOrWhiteSpace(root))
                {
                    return _cachedFreeDiskBytes;
                }

                bool rootChanged = !string.Equals(root, _lastFreeDiskRoot, StringComparison.OrdinalIgnoreCase);
                bool intervalElapsed = _lastFreeDiskTimestamp == 0 ||
                    Stopwatch.GetElapsedTime(_lastFreeDiskTimestamp, nowTimestamp) >= FreeDiskSampleInterval;

                if (rootChanged || intervalElapsed)
                {
                    var driveInfo = new DriveInfo(root);
                    _cachedFreeDiskBytes = driveInfo.IsReady ? Math.Max(0L, driveInfo.AvailableFreeSpace) : null;
                    _lastFreeDiskRoot = root;
                    _lastFreeDiskTimestamp = nowTimestamp;
                }

                return _cachedFreeDiskBytes;
            }
            catch
            {
                return _cachedFreeDiskBytes;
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

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll")]
        private static partial IntPtr GetCurrentProcess();

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetProcessIoCounters(IntPtr hProcess, out IoCounters lpIoCounters);

        private static (long TotalBytes, long UsedBytes) ReadSystemMemory()
        {
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    var memStatus = new MemoryStatusEx { DwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                    if (GlobalMemoryStatusEx(ref memStatus) && memStatus.UllTotalPhys > 0)
                    {
                        long total = (long)Math.Min(memStatus.UllTotalPhys, (ulong)long.MaxValue);
                        long avail = (long)Math.Min(memStatus.UllAvailPhys, (ulong)long.MaxValue);
                        return (total, Math.Max(0L, total - avail));
                    }
                }
                catch
                {
                    // Fall through to GC memory info.
                }
            }

            try
            {
                GCMemoryInfo gcInfo = GC.GetGCMemoryInfo();
                long total = Math.Max(0L, gcInfo.TotalAvailableMemoryBytes);
                long used = Math.Max(0L, gcInfo.MemoryLoadBytes);
                return (total, used);
            }
            catch
            {
                return (0L, 0L);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint DwLength;
            public uint DwMemoryLoad;
            public ulong UllTotalPhys;
            public ulong UllAvailPhys;
            public ulong UllTotalPageFile;
            public ulong UllAvailPageFile;
            public ulong UllTotalVirtual;
            public ulong UllAvailVirtual;
            public ulong UllAvailExtendedVirtual;
        }

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);
    }
}
