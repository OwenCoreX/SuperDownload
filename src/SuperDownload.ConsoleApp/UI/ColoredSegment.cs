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
        ConsoleColor? FallbackBg = null,
        bool Italic = false,
        bool Underline = false,
        bool Strikethrough = false);

    /// <summary>
    /// Shared TrueColor palette constants for SuperDownload ConsoleApp UI.
    /// SuperDownload 控制台应用界面的共享真彩色调色板常量。
    /// </summary>
    public static class UIColors
    {
        public const string DefaultTaskbarColorHex = "#00AFD7";

        public static readonly Rgb HtopCyan = new(0, 175, 215);
        public static readonly Rgb HtopKeyFg = new(210, 210, 210);
        public static readonly Rgb HtopBlack = new(0, 0, 0);
        public static Rgb TaskbarBg { get; private set; } = HtopCyan;
        public static Rgb TaskbarFg { get; private set; } = HtopBlack;
        public static ConsoleColor TaskbarFallbackBg { get; private set; } = ConsoleColor.Cyan;
        public static ConsoleColor TaskbarFallbackFg { get; private set; } = ConsoleColor.Black;
        public static Rgb TaskbarHoverBg { get; private set; } = ComputeTaskbarHoverBg(HtopCyan);
        public static Rgb TaskbarHoverFg { get; private set; } = HtopBlack;
        public static ConsoleColor TaskbarHoverFallbackBg { get; private set; } = ConsoleColor.White;
        public static ConsoleColor TaskbarHoverFallbackFg { get; private set; } = ConsoleColor.Black;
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
        public static readonly Rgb DarkSlateBlueBg = new(31, 41, 55);

        public static bool TryParseHexRgb(string? hex, out Rgb rgb)
        {
            rgb = default;
            if (string.IsNullOrWhiteSpace(hex))
            {
                return false;
            }

            ReadOnlySpan<char> span = hex.AsSpan().Trim();
            if (span.StartsWith("#", StringComparison.Ordinal))
            {
                span = span[1..];
            }

            if (span.Length != 6)
            {
                return false;
            }

            if (!byte.TryParse(span[..2], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out byte r) ||
                !byte.TryParse(span[2..4], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out byte g) ||
                !byte.TryParse(span[4..6], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out byte b))
            {
                return false;
            }

            rgb = new Rgb(r, g, b);
            return true;
        }

        public static string NormalizeHexRgb(string? hex)
        {
            return TryParseHexRgb(hex, out Rgb rgb)
                ? $"#{rgb.R:X2}{rgb.G:X2}{rgb.B:X2}"
                : DefaultTaskbarColorHex;
        }

        public static void ApplyTaskbarColor(string? hex)
        {
            Rgb bg = TryParseHexRgb(hex, out Rgb parsed) ? parsed : HtopCyan;
            TaskbarBg = bg;
            TaskbarFallbackBg = AnsiWriter.ApproximateConsoleColor(bg);
            bool useBlackFg = ComputeLuminance(bg) > 0.42;
            TaskbarFg = useBlackFg ? HtopBlack : White;
            TaskbarFallbackFg = useBlackFg ? ConsoleColor.Black : ConsoleColor.White;

            Rgb hoverBg = ComputeTaskbarHoverBg(bg);
            TaskbarHoverBg = hoverBg;
            bool useBlackHoverFg = ComputeLuminance(hoverBg) > 0.42;
            TaskbarHoverFg = useBlackHoverFg ? HtopBlack : White;
            TaskbarHoverFallbackBg = TaskbarFallbackBg == ConsoleColor.White
                ? ConsoleColor.Yellow
                : ConsoleColor.White;
            TaskbarHoverFallbackFg = ConsoleColor.Black;
        }

        private static double ComputeLuminance(Rgb color)
        {
            return (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255.0;
        }

        private static Rgb ComputeTaskbarHoverBg(Rgb baseBg)
        {
            double luminance = ComputeLuminance(baseBg);
            if (luminance < 0.72)
            {
                // Lighten toward white for a crisp, high-contrast hover highlight.
                const double blend = 0.42;
                byte r = (byte)Math.Clamp((int)Math.Round(baseBg.R + (255 - baseBg.R) * blend), 0, 255);
                byte g = (byte)Math.Clamp((int)Math.Round(baseBg.G + (255 - baseBg.G) * blend), 0, 255);
                byte b = (byte)Math.Clamp((int)Math.Round(baseBg.B + (255 - baseBg.B) * blend), 0, 255);
                return new Rgb(r, g, b);
            }
            else
            {
                // Darken very light custom taskbar colors so hover contrast remains unmistakable.
                const double factor = 0.72;
                byte r = (byte)Math.Clamp((int)Math.Round(baseBg.R * factor), 0, 255);
                byte g = (byte)Math.Clamp((int)Math.Round(baseBg.G * factor), 0, 255);
                byte b = (byte)Math.Clamp((int)Math.Round(baseBg.B * factor), 0, 255);
                return new Rgb(r, g, b);
            }
        }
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
        private static int _altScreenDepth;

        /// <summary>
        /// Gets whether ANSI Virtual Terminal processing is active on stdout.
        /// 获取标准输出是否已启用 ANSI 虚拟终端处理。
        /// </summary>
        public static bool VtEnabled => VtEnabledLazy.Value;

        /// <summary>
        /// Gets whether the writer is currently inside the terminal alternate screen buffer.
        /// 获取当前是否处于终端备用屏幕缓冲区中。
        /// </summary>
        public static bool IsInAlternateScreen
        {
            get
            {
                lock (WriteLock)
                {
                    return _altScreenDepth > 0;
                }
            }
        }

        /// <summary>
        /// Enters the terminal alternate screen buffer (ref-counted) with line wrapping disabled
        /// so full-screen UIs never trigger a shell scrollbar or leave scrollback artifacts on resize.
        /// 进入引用计数的终端备用屏幕缓冲区并禁用自动换行，避免全屏界面触发宿主滚动条或在缩放时产生错版残影。
        /// </summary>
        public static IDisposable EnterAlternateScreen()
        {
            if (Console.IsOutputRedirected || !VtEnabled)
            {
                return NoopDisposable.Instance;
            }

            lock (WriteLock)
            {
                _altScreenDepth++;
                if (_altScreenDepth == 1)
                {
                    try
                    {
                        Console.Write("\x1b[?1049h\x1b[?7l\x1b[2J\x1b[3J\x1b[H");
                    }
                    catch
                    {
                        // Ignore terminal capability errors.
                    }
                }
            }

            return new AlternateScreenScope();
        }

        /// <summary>
        /// Clears the visible viewport cleanly using ANSI VT sequences when enabled,
        /// avoiding legacy <see cref="Console.Clear"/> scrollback/ConPTY resize desync.
        /// 在支持 VT 时使用 ANSI 序列清空当前可视视口，避免传统 Console.Clear 在缩放时导致滚动条与错版。
        /// </summary>
        public static void ClearViewport()
        {
            if (Console.IsOutputRedirected)
            {
                return;
            }

            lock (WriteLock)
            {
                try
                {
                    if (VtEnabled)
                    {
                        Console.Write(_altScreenDepth > 0
                            ? "\x1b[0m\x1b[2J\x1b[3J\x1b[H"
                            : "\x1b[0m\x1b[2J\x1b[H");
                    }
                    else
                    {
                        Console.ResetColor();
                        Console.Clear();
                    }
                }
                catch
                {
                    // Ignore clear failures.
                }
            }
        }

        private sealed class NoopDisposable : IDisposable
        {
            public static readonly NoopDisposable Instance = new();
            public void Dispose() { }
        }

        private sealed class AlternateScreenScope : IDisposable
        {
            private int _disposed;

            public void Dispose()
            {
                if (System.Threading.Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                lock (WriteLock)
                {
                    if (_altScreenDepth <= 0)
                    {
                        return;
                    }

                    _altScreenDepth--;
                    if (_altScreenDepth == 0)
                    {
                        try
                        {
                            Console.Write("\x1b[0m\x1b[?7h\x1b[?1049l");
                        }
                        catch
                        {
                            // Ignore terminal restore errors.
                        }
                    }
                }
            }
        }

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

                    AppendAnsiStyle(sb, seg.Fg, seg.Bg, seg.Bold, seg.Italic, seg.Underline, seg.Strikethrough);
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
                    AppendAnsiStyle(sb, s.Fg, s.Bg, s.Bold, s.Italic, s.Underline, s.Strikethrough);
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
                    if (VtEnabled)
                    {
                        int winWidth = Console.WindowWidth;
                        int winHeight = Console.WindowHeight;
                        if (winWidth <= 0 || winHeight <= 0 || row < 0 || row >= winHeight)
                        {
                            return;
                        }

                        int safeCol = Math.Clamp(col, 0, winWidth - 1);
                        int clampedMaxCols = Math.Min(maxColumns, winWidth - safeCol);
                        if (clampedMaxCols <= 0)
                        {
                            return;
                        }

                        string rendered = RenderLine(segments, clampedMaxCols, padRight, padBg, ellipsize);
                        Console.Write($"\x1b[{row + 1};{safeCol + 1}H{rendered}");
                    }
                    else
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
                    if (VtEnabled)
                    {
                        int winHeight = Console.WindowHeight;
                        if (winHeight <= 0 || row < 0 || row >= winHeight)
                        {
                            return;
                        }

                        Console.Write($"\x1b[{row + 1};1H\x1b[0m\x1b[2K");
                    }
                    else
                    {
                        int bufferWidth = Console.BufferWidth;
                        int bufferHeight = Console.BufferHeight;
                        if (bufferWidth <= 0 || bufferHeight <= 0 || row < 0 || row >= bufferHeight)
                        {
                            return;
                        }

                        int clampedWidth = Math.Min(width, bufferWidth);
                        Console.SetCursorPosition(0, row);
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

        private static void AppendAnsiStyle(
            StringBuilder sb,
            Rgb? fg,
            Rgb? bg,
            bool bold,
            bool italic = false,
            bool underline = false,
            bool strikethrough = false)
        {
            sb.Append("\x1b[0");
            if (bold)
            {
                sb.Append(";1");
            }

            if (italic)
            {
                sb.Append(";3");
            }

            if (underline)
            {
                sb.Append(";4");
            }

            if (strikethrough)
            {
                sb.Append(";9");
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
