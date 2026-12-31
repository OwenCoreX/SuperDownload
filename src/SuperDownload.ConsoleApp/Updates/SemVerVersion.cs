using System;
using System.Globalization;

namespace SuperDownload.ConsoleApp.Updates
{
    /// <summary>
    /// Lightweight SemVer 2.0 version representation and comparator with zero external dependencies.
    /// 轻量级 SemVer 2.0 版本解析与比较器（无外部 NuGet 依赖）。
    /// </summary>
    public readonly struct SemVerVersion : IComparable<SemVerVersion>, IEquatable<SemVerVersion>
    {
        public SemVerVersion(
            int major,
            int minor,
            int patch,
            string? preRelease = null,
            string? buildMetadata = null)
        {
            if (major < 0) throw new ArgumentOutOfRangeException(nameof(major));
            if (minor < 0) throw new ArgumentOutOfRangeException(nameof(minor));
            if (patch < 0) throw new ArgumentOutOfRangeException(nameof(patch));

            Major = major;
            Minor = minor;
            Patch = patch;
            PreRelease = string.IsNullOrWhiteSpace(preRelease) ? null : preRelease;
            BuildMetadata = string.IsNullOrWhiteSpace(buildMetadata) ? null : buildMetadata;
        }

        public int Major { get; }
        public int Minor { get; }
        public int Patch { get; }
        public string? PreRelease { get; }
        public string? BuildMetadata { get; }
        public bool IsPreRelease => !string.IsNullOrEmpty(PreRelease);

        /// <summary>
        /// Parses a SemVer 2.0 string (supports optional <c>v</c>/<c>V</c> prefix, <c>-prerelease</c>, and <c>+build</c>).
        /// </summary>
        public static bool TryParse(string? input, out SemVerVersion version)
        {
            version = default;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            ReadOnlySpan<char> span = input.AsSpan().Trim();
            if (span.Length > 0 && (span[0] == 'v' || span[0] == 'V'))
            {
                span = span[1..];
            }

            if (span.IsEmpty)
            {
                return false;
            }

            string? buildMetadata = null;
            int plusIdx = span.IndexOf('+');
            if (plusIdx >= 0)
            {
                ReadOnlySpan<char> buildSpan = span[(plusIdx + 1)..];
                if (buildSpan.IsEmpty)
                {
                    return false;
                }

                buildMetadata = buildSpan.ToString();
                span = span[..plusIdx];
            }

            string? preRelease = null;
            int dashIdx = span.IndexOf('-');
            if (dashIdx >= 0)
            {
                ReadOnlySpan<char> preSpan = span[(dashIdx + 1)..];
                if (!ValidatePreRelease(preSpan))
                {
                    return false;
                }

                preRelease = preSpan.ToString();
                span = span[..dashIdx];
            }

            int dot1 = span.IndexOf('.');
            if (dot1 <= 0)
            {
                return false;
            }

            ReadOnlySpan<char> majorSpan = span[..dot1];
            ReadOnlySpan<char> rest = span[(dot1 + 1)..];
            int dot2 = rest.IndexOf('.');
            if (dot2 <= 0)
            {
                return false;
            }

            ReadOnlySpan<char> minorSpan = rest[..dot2];
            ReadOnlySpan<char> patchSpan = rest[(dot2 + 1)..];
            if (patchSpan.IsEmpty || patchSpan.IndexOf('.') >= 0)
            {
                return false;
            }

            if (!TryParseNonNegativeInt(majorSpan, out int major) ||
                !TryParseNonNegativeInt(minorSpan, out int minor) ||
                !TryParseNonNegativeInt(patchSpan, out int patch))
            {
                return false;
            }

            version = new SemVerVersion(major, minor, patch, preRelease, buildMetadata);
            return true;
        }

        public static SemVerVersion Parse(string input)
        {
            if (!TryParse(input, out SemVerVersion version))
            {
                throw new FormatException($"Invalid SemVer 2.0 string: '{input}'.");
            }

            return version;
        }

        public int CompareTo(SemVerVersion other)
        {
            int c = Major.CompareTo(other.Major);
            if (c != 0) return c;

            c = Minor.CompareTo(other.Minor);
            if (c != 0) return c;

            c = Patch.CompareTo(other.Patch);
            if (c != 0) return c;

            bool thisHasPre = !string.IsNullOrEmpty(PreRelease);
            bool otherHasPre = !string.IsNullOrEmpty(other.PreRelease);

            if (!thisHasPre && !otherHasPre) return 0;
            if (!thisHasPre) return 1;  // Normal release > pre-release
            if (!otherHasPre) return -1; // Pre-release < normal release

            string[] aParts = PreRelease!.Split('.');
            string[] bParts = other.PreRelease!.Split('.');
            int minLen = Math.Min(aParts.Length, bParts.Length);

            for (int i = 0; i < minLen; i++)
            {
                int partCmp = ComparePreReleaseIdentifier(aParts[i], bParts[i]);
                if (partCmp != 0)
                {
                    return partCmp;
                }
            }

            return aParts.Length.CompareTo(bParts.Length);
        }

        public bool Equals(SemVerVersion other) => CompareTo(other) == 0;

        public override bool Equals(object? obj) => obj is SemVerVersion other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(Major);
            hash.Add(Minor);
            hash.Add(Patch);
            hash.Add(PreRelease, StringComparer.Ordinal);
            return hash.ToHashCode();
        }

        /// <summary>
        /// Returns normalized <c>Major.Minor.Patch</c> (with <c>-prerelease</c> if present), omitting build metadata.
        /// </summary>
        public override string ToString()
        {
            return string.IsNullOrEmpty(PreRelease)
                ? $"{Major}.{Minor}.{Patch}"
                : $"{Major}.{Minor}.{Patch}-{PreRelease}";
        }

        /// <summary>
        /// Returns normalized string with <c>v</c> prefix (e.g. <c>v1.2.0-rc.1</c>).
        /// </summary>
        public string ToDisplayString() => $"v{ToString()}";

        public static bool operator ==(SemVerVersion left, SemVerVersion right) => left.Equals(right);
        public static bool operator !=(SemVerVersion left, SemVerVersion right) => !left.Equals(right);
        public static bool operator <(SemVerVersion left, SemVerVersion right) => left.CompareTo(right) < 0;
        public static bool operator <=(SemVerVersion left, SemVerVersion right) => left.CompareTo(right) <= 0;
        public static bool operator >(SemVerVersion left, SemVerVersion right) => left.CompareTo(right) > 0;
        public static bool operator >=(SemVerVersion left, SemVerVersion right) => left.CompareTo(right) >= 0;

        private static bool TryParseNonNegativeInt(ReadOnlySpan<char> span, out int value)
        {
            value = 0;
            if (span.IsEmpty)
            {
                return false;
            }

            if (span.Length > 1 && span[0] == '0')
            {
                return false;
            }

            foreach (char ch in span)
            {
                if (ch < '0' || ch > '9')
                {
                    return false;
                }
            }

            return int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        private static bool ValidatePreRelease(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty)
            {
                return false;
            }

            int start = 0;
            while (start <= span.Length)
            {
                int dot = span[start..].IndexOf('.');
                ReadOnlySpan<char> segment = dot >= 0 ? span.Slice(start, dot) : span[start..];
                if (segment.IsEmpty)
                {
                    return false;
                }

                foreach (char ch in segment)
                {
                    bool valid = (ch >= '0' && ch <= '9')
                        || (ch >= 'a' && ch <= 'z')
                        || (ch >= 'A' && ch <= 'Z')
                        || ch == '-';
                    if (!valid)
                    {
                        return false;
                    }
                }

                if (dot < 0)
                {
                    break;
                }

                start += dot + 1;
            }

            return true;
        }

        private static int ComparePreReleaseIdentifier(string a, string b)
        {
            bool aNumeric = IsAllAsciiDigits(a);
            bool bNumeric = IsAllAsciiDigits(b);

            if (aNumeric && bNumeric)
            {
                if (ulong.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out ulong aVal) &&
                    ulong.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out ulong bVal))
                {
                    return aVal.CompareTo(bVal);
                }

                // Fallback for arbitrarily large numeric identifiers: strip leading zeros, compare length then ordinal.
                string aTrim = a.TrimStart('0');
                string bTrim = b.TrimStart('0');
                int lenCmp = aTrim.Length.CompareTo(bTrim.Length);
                return lenCmp != 0 ? lenCmp : string.CompareOrdinal(aTrim, bTrim);
            }

            // SemVer 2.0: Numeric identifiers always have lower precedence than non-numeric identifiers.
            if (aNumeric) return -1;
            if (bNumeric) return 1;

            return string.CompareOrdinal(a, b);
        }

        private static bool IsAllAsciiDigits(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            foreach (char ch in value)
            {
                if (ch < '0' || ch > '9')
                {
                    return false;
                }
            }

            return true;
        }
    }
}
