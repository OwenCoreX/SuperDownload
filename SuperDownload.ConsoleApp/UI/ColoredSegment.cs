using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// 24-bit TrueColor RGB value for ANSI terminal rendering.
    /// 用于 ANSI 真彩色终端渲染的 24 位 RGB 颜色值。
    /// </summary>
    public readonly record struct Rgb(byte R, byte G, byte B);

    /// <summary>
    /// A single styled text span with TrueColor RGB and legacy ConsoleColor fallbacks.
    /// 带有真彩色 RGB 与传统 ConsoleColor 回退方案的样式文本片段。
    /// </summary>
    public readonly record struct ColoredSegment(
        string Text,
        Rgb? Fg = null,
        Rgb? Bg = null,
        bool Bold = false,
        ConsoleColor? FallbackFg = null,
        ConsoleColor? FallbackBg = null);

    /// <summary>
    /// Shared TrueColor palette constants for SuperDownload ConsoleApp UI.
    /// SuperDownload 控制台应用界面的共享真彩色调色板常量。
    /// </summary>
    public static class UIColors
    {
        public static readonly Rgb HtopCyan = new(0, 175, 215);
        public static readonly Rgb HtopKeyFg = new(210, 210, 210);
        public static readonly Rgb HtopBlack = new(0, 0, 0);
        public static readonly Rgb PerfPurpleBg = new(88, 28, 135);
        public static readonly Rgb Green = new(34, 197, 94);
        public static readonly Rgb DarkGreen = new(21, 128, 61);
        public static readonly Rgb BrightGreen = new(0, 230, 118);
        public static readonly Rgb Cyan = new(6, 182, 212);
        public static readonly Rgb Blue = new(59, 130, 246);
        public static readonly Rgb Orange = new(249, 115, 22);
        public static readonly Rgb Yellow = new(250, 204, 21);
        public static readonly Rgb Red = new(239, 68, 68);
        public static readonly Rgb White = new(243, 244, 246);
        public static readonly Rgb Gray = new(156, 163, 175);
        public static readonly Rgb DarkGray = new(107, 114, 128);
        public static readonly Rgb StatusBarBg = new(22, 163, 74);
    }

    /// <summary>
    /// Thread-safe ANSI TrueColor line renderer and console writer with automatic Windows VT enablement
    /// and legacy <see cref="ConsoleColor"/> fallback.
    /// 线程安全的 ANSI 真彩色行渲染与控制台写入器，自动启用 Windows VT 处理并提供传统 ConsoleColor 回退。
    /// </summary>
    public static partial class AnsiWriter
    {
        private const int StdOutputHandle = -11;
        private const uint EnableVirtualTerminalProcessing = 0x0004;

        private static readonly object WriteLock = new();
        private static readonly Lazy<bool> VtEnabledLazy = new(TryEnableVirtualTerminalOutputOnce);

        /// <summary>
        /// Gets whether ANSI Virtual Terminal processing is active on stdout.
        /// 获取标准输出是否已启用 ANSI 虚拟终端处理。
        /// </summary>
        public static bool VtEnabled => VtEnabledLazy.Value;

        /// <summary>
        /// Renders a sequence of styled segments into a single ANSI-formatted string whose visible display width
        /// never exceeds <paramref name="maxColumns"/> (or equals <paramref name="maxColumns"/> when <paramref name="padRight"/> is true),
        /// always ending with <c>\x1b[0m</c>.
        /// 将样式片段序列渲染为单条 ANSI 字符串，保证可见列宽不超过 <paramref name="maxColumns"/>，并始终以 <c>\x1b[0m</c> 结尾。
        /// </summary>
        public static string RenderLine(
            IReadOnlyList<ColoredSegment> segments,
            int maxColumns,
            bool padRight = false,
            Rgb? padBg = null,
            bool ellipsize = false)
        {
            if (maxColumns <= 0)
            {
                return "\x1b[0m";
            }

            int totalWidth = 0;
            if (ellipsize && segments != null)
            {
                for (int i = 0; i < segments.Count; i++)
                {
                    totalWidth += TextWidth.Measure(segments[i].Text);
                }
            }

            bool needsEllipsis = ellipsize && totalWidth > maxColumns;
            int contentBudget = needsEllipsis ? Math.Max(0, maxColumns - 1) : maxColumns;

            var sb = new StringBuilder(maxColumns * 2);
            int usedWidth = 0;
            ColoredSegment? lastStyleSegment = null;

            if (segments != null)
            {
                for (int i = 0; i < segments.Count && usedWidth < contentBudget; i++)
                {
                    ColoredSegment seg = segments[i];
                    if (string.IsNullOrEmpty(seg.Text))
                    {
                        continue;
                    }

                    int remaining = contentBudget - usedWidth;
                    string fitted = TextWidth.Fit(seg.Text, remaining, padRight: false);
                    if (fitted.Length == 0)
                    {
                        break;
                    }

                    AppendAnsiStyle(sb, seg.Fg, seg.Bg, seg.Bold);
                    sb.Append(fitted);
                    usedWidth += TextWidth.Measure(fitted);
                    lastStyleSegment = seg;
                }
            }

            if (needsEllipsis && usedWidth < maxColumns)
            {
                if (lastStyleSegment.HasValue)
                {
                    ColoredSegment s = lastStyleSegment.Value;
                    AppendAnsiStyle(sb, s.Fg, s.Bg, s.Bold);
                }
                else
                {
                    sb.Append("\x1b[0m");
                }

                sb.Append('…');
                usedWidth += 1;
            }

            if (padRight && usedWidth < maxColumns)
            {
                int padCount = maxColumns - usedWidth;
                if (padBg.HasValue)
                {
                    Rgb bg = padBg.Value;
                    sb.Append($"\x1b[0;48;2;{bg.R};{bg.G};{bg.B}m");
                }
                else
                {
                    sb.Append("\x1b[0m");
                }

                sb.Append(' ', padCount);
            }

            sb.Append("\x1b[0m");
            return sb.ToString();
        }

        /// <summary>
        /// Thread-safely positions the cursor at (<paramref name="col"/>, <paramref name="row"/>) and writes
        /// the styled segments, using ANSI TrueColor when available or falling back to <see cref="ConsoleColor"/>.
        /// 线程安全地将光标定位到指定行列并输出样式片段；若不支持 VT 则自动回退为 ConsoleColor 分段渲染。
        /// </summary>
        public static void WriteAt(
            int col,
            int row,
            IReadOnlyList<ColoredSegment> segments,
            int maxColumns,
            bool padRight = false,
            Rgb? padBg = null,
            bool ellipsize = false)
        {
            if (maxColumns <= 0 || Console.IsOutputRedirected)
            {
                return;
            }

            lock (WriteLock)
            {
                try
                {
                    int bufferWidth = Console.BufferWidth;
                    int bufferHeight = Console.BufferHeight;
                    if (bufferWidth <= 0 || bufferHeight <= 0 || row < 0 || row >= bufferHeight)
                    {
                        return;
                    }

                    int safeCol = Math.Clamp(col, 0, bufferWidth - 1);
                    int clampedMaxCols = Math.Min(maxColumns, bufferWidth - safeCol);
                    if (clampedMaxCols <= 0)
                    {
                        return;
                    }

                    Console.SetCursorPosition(safeCol, row);

                    if (VtEnabled)
                    {
                        string rendered = RenderLine(segments, clampedMaxCols, padRight, padBg, ellipsize);
                        Console.Write(rendered);
                    }
                    else
                    {
                        WriteFallbackSegments(segments, clampedMaxCols, padRight, padBg, ellipsize);
                    }
                }
                catch
                {
                    try { Console.ResetColor(); } catch { }
                }
            }
        }

        /// <summary>
        /// Thread-safely clears a single console row with spaces.
        /// 线程安全地使用空格清空控制台指定行。
        /// </summary>
        public static void ClearRow(int row, int width)
        {
            if (width <= 0 || Console.IsOutputRedirected)
            {
                return;
            }

            lock (WriteLock)
            {
                try
                {
                    int bufferWidth = Console.BufferWidth;
                    int bufferHeight = Console.BufferHeight;
                    if (bufferWidth <= 0 || bufferHeight <= 0 || row < 0 || row >= bufferHeight)
                    {
                        return;
                    }

                    int clampedWidth = Math.Min(width, bufferWidth);
                    Console.SetCursorPosition(0, row);
                    if (VtEnabled)
                    {
                        Console.Write($"\x1b[0m{new string(' ', clampedWidth)}");
                    }
                    else
                    {
                        Console.ResetColor();
                        Console.Write(new string(' ', clampedWidth));
                    }
                }
                catch
                {
                    // Ignore transient resize bounds errors.
                }
            }
        }

        private static void WriteFallbackSegments(
            IReadOnlyList<ColoredSegment> segments,
            int maxColumns,
            bool padRight,
            Rgb? padBg,
            bool ellipsize)
        {
            int totalWidth = 0;
            if (ellipsize && segments != null)
            {
                for (int i = 0; i < segments.Count; i++)
                {
                    totalWidth += TextWidth.Measure(segments[i].Text);
                }
            }

            bool needsEllipsis = ellipsize && totalWidth > maxColumns;
            int contentBudget = needsEllipsis ? Math.Max(0, maxColumns - 1) : maxColumns;

            int usedWidth = 0;
            ColoredSegment? lastStyleSegment = null;

            if (segments != null)
            {
                for (int i = 0; i < segments.Count && usedWidth < contentBudget; i++)
                {
                    ColoredSegment seg = segments[i];
                    if (string.IsNullOrEmpty(seg.Text))
                    {
                        continue;
                    }

                    string fitted = TextWidth.Fit(seg.Text, contentBudget - usedWidth, padRight: false);
                    if (fitted.Length == 0)
                    {
                        break;
                    }

                    ApplyFallbackColors(seg);
                    Console.Write(fitted);
                    usedWidth += TextWidth.Measure(fitted);
                    lastStyleSegment = seg;
                }
            }

            if (needsEllipsis && usedWidth < maxColumns)
            {
                if (lastStyleSegment.HasValue)
                {
                    ApplyFallbackColors(lastStyleSegment.Value);
                }
                else
                {
                    Console.ResetColor();
                }

                Console.Write('…');
                usedWidth += 1;
            }

            if (padRight && usedWidth < maxColumns)
            {
                Console.ResetColor();
                if (padBg.HasValue)
                {
                    Console.BackgroundColor = ApproximateConsoleColor(padBg.Value);
                }

                Console.Write(new string(' ', maxColumns - usedWidth));
            }

            Console.ResetColor();
        }

        private static void ApplyFallbackColors(ColoredSegment seg)
        {
            Console.ResetColor();

            if (seg.FallbackFg.HasValue)
            {
                Console.ForegroundColor = seg.FallbackFg.Value;
            }
            else if (seg.Fg.HasValue)
            {
                Console.ForegroundColor = ApproximateConsoleColor(seg.Fg.Value);
            }

            if (seg.FallbackBg.HasValue)
            {
                Console.BackgroundColor = seg.FallbackBg.Value;
            }
            else if (seg.Bg.HasValue)
            {
                Console.BackgroundColor = ApproximateConsoleColor(seg.Bg.Value);
            }
        }

        private static void AppendAnsiStyle(StringBuilder sb, Rgb? fg, Rgb? bg, bool bold)
        {
            sb.Append("\x1b[0");
            if (bold)
            {
                sb.Append(";1");
            }

            if (fg.HasValue)
            {
                Rgb f = fg.Value;
                sb.Append($";38;2;{f.R};{f.G};{f.B}");
            }

            if (bg.HasValue)
            {
                Rgb b = bg.Value;
                sb.Append($";48;2;{b.R};{b.G};{b.B}");
            }

            sb.Append('m');
        }

        internal static ConsoleColor ApproximateConsoleColor(Rgb rgb)
        {
            int r = rgb.R;
            int g = rgb.G;
            int b = rgb.B;

            if (r < 40 && g < 40 && b < 40) return ConsoleColor.Black;
            if (r > 200 && g > 200 && b > 200) return ConsoleColor.White;
            if (Math.Abs(r - g) < 25 && Math.Abs(g - b) < 25)
            {
                return r > 135 ? ConsoleColor.Gray : ConsoleColor.DarkGray;
            }

            if (r > 180 && g < 100 && b < 100) return ConsoleColor.Red;
            if (r > 180 && g > 140 && b < 100) return ConsoleColor.Yellow;
            if (r < 100 && g > 160 && b < 120) return ConsoleColor.Green;
            if (r < 100 && g > 140 && b > 160) return ConsoleColor.Cyan;
            if (r < 100 && g < 150 && b > 160) return ConsoleColor.Blue;
            if (r > 70 && g < 80 && b > 100) return ConsoleColor.DarkMagenta;

            return ConsoleColor.Gray;
        }

        internal static bool TryEnableVirtualTerminalOutputOnce()
        {
            if (Console.IsOutputRedirected)
            {
                return false;
            }

            if (!OperatingSystem.IsWindows())
            {
                return true;
            }

            try
            {
                IntPtr handle = GetStdHandle(StdOutputHandle);
                if (handle == IntPtr.Zero || handle == new IntPtr(-1))
                {
                    return false;
                }

                if (!GetConsoleMode(handle, out uint mode))
                {
                    return false;
                }

                if ((mode & EnableVirtualTerminalProcessing) != 0)
                {
                    return true;
                }

                return SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
            }
            catch
            {
                return false;
            }
        }

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial IntPtr GetStdHandle(int nStdHandle);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);
    }
}
