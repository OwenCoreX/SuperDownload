using System;
using System.Globalization;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Parses user-entered speed limit expressions into bytes per second.
    /// Supports empty or <c>0</c> (unlimited), bare numbers (default MB/s),
    /// byte-rate units (<c>B</c>, <c>K</c>/<c>KB</c>/<c>KB/s</c>, <c>M</c>/<c>MB</c>/<c>MB/s</c>, <c>G</c>/<c>GB</c>/<c>GB/s</c>),
    /// and bit-rate units (<c>Kbps</c>/<c>Kb</c>, <c>Mbps</c>/<c>Mb</c>, <c>Gbps</c>/<c>Gb</c>).
    /// 将用户输入的限速表达式解析为字节每秒。
    /// </summary>
    public static class SpeedLimitParser
    {
        private const double MaxAllowedBytesPerSecond = 1024.0 * 1024.0 * 1024.0 * 1024.0; // 1 TiB/s sanity cap

        /// <summary>
        /// Attempts to parse a speed limit expression into <paramref name="bytesPerSecond"/>.
        /// Empty input or <c>0</c> yields <c>0</c> (unlimited).
        /// </summary>
        public static bool TryParse(string? input, out long bytesPerSecond, out string? error)
        {
            bytesPerSecond = 0;
            error = null;

            if (string.IsNullOrWhiteSpace(input))
            {
                return true;
            }

            string trimmed = input.Trim();
            if (trimmed.Equals("0", StringComparison.Ordinal) ||
                trimmed.Equals("unlimited", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Split leading numeric token from trailing unit suffix.
            int unitIndex = 0;
            bool seenDecimal = false;
            while (unitIndex < trimmed.Length)
            {
                char ch = trimmed[unitIndex];
                if (char.IsDigit(ch))
                {
                    unitIndex++;
                    continue;
                }

                if (ch == '.' && !seenDecimal)
                {
                    seenDecimal = true;
                    unitIndex++;
                    continue;
                }

                break;
            }

            if (unitIndex == 0)
            {
                error = "Invalid speed format (e.g. 10, 500K, 10M, 100Mbps, 0)";
                return false;
            }

            string numberPart = trimmed[..unitIndex];
            string unitPart = trimmed[unitIndex..].Trim();

            if (!double.TryParse(numberPart, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double numericValue) ||
                double.IsNaN(numericValue) ||
                double.IsInfinity(numericValue) ||
                numericValue < 0.0)
            {
                error = "Invalid numeric value";
                return false;
            }

            if (!TryResolveUnitMultiplier(unitPart, out double multiplier))
            {
                error = $"Unknown unit '{unitPart}' (use K/M/G, KB/MB/GB, Kbps/Mbps/Gbps)";
                return false;
            }

            if (numericValue == 0.0)
            {
                bytesPerSecond = 0;
                return true;
            }

            double rawBytesPerSecond = numericValue * multiplier;
            if (double.IsNaN(rawBytesPerSecond) ||
                double.IsInfinity(rawBytesPerSecond) ||
                rawBytesPerSecond > MaxAllowedBytesPerSecond)
            {
                error = "Speed limit exceeds maximum allowed value";
                return false;
            }

            long rounded = (long)Math.Round(rawBytesPerSecond, MidpointRounding.AwayFromZero);
            bytesPerSecond = Math.Max(1L, rounded);
            return true;
        }

        private static bool TryResolveUnitMultiplier(string unit, out double bytesPerUnit)
        {
            // Bare number defaults to MB/s (MiB/s).
            if (string.IsNullOrEmpty(unit))
            {
                bytesPerUnit = 1024.0 * 1024.0;
                return true;
            }

            // Distinguish exact-case bit shorthand ("Kb", "Mb", "Gb") from byte units ("KB", "MB", "GB").
            switch (unit)
            {
                case "Kb":
                case "Kb/s":
                    bytesPerUnit = 1_000.0 / 8.0;
                    return true;
                case "Mb":
                case "Mb/s":
                    bytesPerUnit = 1_000_000.0 / 8.0;
                    return true;
                case "Gb":
                case "Gb/s":
                    bytesPerUnit = 1_000_000_000.0 / 8.0;
                    return true;
            }

            string lower = unit.ToLowerInvariant();
            switch (lower)
            {
                case "b":
                case "b/s":
                case "bytes":
                case "bytes/s":
                    bytesPerUnit = 1.0;
                    return true;

                case "k":
                case "k/s":
                case "kb":
                case "kb/s":
                case "kib":
                case "kib/s":
                    bytesPerUnit = 1024.0;
                    return true;

                case "m":
                case "m/s":
                case "mb":
                case "mb/s":
                case "mib":
                case "mib/s":
                    bytesPerUnit = 1024.0 * 1024.0;
                    return true;

                case "g":
                case "g/s":
                case "gb":
                case "gb/s":
                case "gib":
                case "gib/s":
                    bytesPerUnit = 1024.0 * 1024.0 * 1024.0;
                    return true;

                case "bps":
                    bytesPerUnit = 1.0 / 8.0;
                    return true;

                case "kbps":
                    bytesPerUnit = 1_000.0 / 8.0;
                    return true;

                case "mbps":
                    bytesPerUnit = 1_000_000.0 / 8.0;
                    return true;

                case "gbps":
                    bytesPerUnit = 1_000_000_000.0 / 8.0;
                    return true;

                default:
                    bytesPerUnit = 0.0;
                    return false;
            }
        }
    }
}
