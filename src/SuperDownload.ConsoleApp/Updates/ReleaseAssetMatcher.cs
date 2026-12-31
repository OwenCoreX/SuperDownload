using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace SuperDownload.ConsoleApp.Updates
{
    /// <summary>
    /// Matches GitHub Release assets to the current OS/architecture RID and extracts SHA256 fingerprints.
    /// 根据当前系统与架构 RID 匹配 GitHub Release 产物并提取 SHA256 指纹。
    /// </summary>
    public static class ReleaseAssetMatcher
    {
        public const string ChecksumsFileName = "SHA256SUMS.txt";

        private static readonly IReadOnlyDictionary<string, string> RidToAssetFileName =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["win-x64"] = "SuperDownload-ConsoleApp-win-x64.zip",
                ["osx-arm64"] = "SuperDownload-ConsoleApp-osx-arm64.tar.gz",
                ["osx-x64"] = "SuperDownload-ConsoleApp-osx-x64.tar.gz",
                ["linux-x64"] = "SuperDownload-ConsoleApp-linux-x64.tar.gz",
                ["linux-arm64"] = "SuperDownload-ConsoleApp-linux-arm64.tar.gz"
            };

        private static readonly Regex Hex64Regex = new("^[0-9a-fA-F]{64}$", RegexOptions.Compiled);

        /// <summary>
        /// Resolves the canonical RID used by release artifacts (e.g. <c>win-x64</c>, <c>osx-arm64</c>, <c>linux-x64</c>).
        /// </summary>
        public static string GetCurrentRuntimeIdentifier()
        {
            string arch = RuntimeInformation.OSArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                Architecture.X86 => "x86",
                Architecture.Arm => "arm",
                _ => RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()
            };

            if (OperatingSystem.IsWindows())
            {
                return $"win-{arch}";
            }

            if (OperatingSystem.IsMacOS())
            {
                return $"osx-{arch}";
            }

            if (OperatingSystem.IsLinux())
            {
                return $"linux-{arch}";
            }

            return RuntimeInformation.RuntimeIdentifier;
        }

        public static string GetExpectedAssetFileName(string runtimeIdentifier)
        {
            if (!string.IsNullOrWhiteSpace(runtimeIdentifier) &&
                RidToAssetFileName.TryGetValue(runtimeIdentifier.Trim(), out string? fileName))
            {
                return fileName;
            }

            string ext = !string.IsNullOrWhiteSpace(runtimeIdentifier) &&
                         runtimeIdentifier.StartsWith("win", StringComparison.OrdinalIgnoreCase)
                ? ".zip"
                : ".tar.gz";
            return $"SuperDownload-ConsoleApp-{runtimeIdentifier}{ext}";
        }

        /// <summary>
        /// Matches the asset for <paramref name="runtimeIdentifier"/> (defaults to current OS/arch) and extracts SHA256
        /// from asset <c>digest</c> first, then from <paramref name="releaseBody"/> Markdown checksum table.
        /// </summary>
        public static MatchedReleaseAsset Match(
            IReadOnlyList<ReleaseAssetInfo>? assets,
            string? releaseBody,
            string? runtimeIdentifier = null)
        {
            string rid = string.IsNullOrWhiteSpace(runtimeIdentifier)
                ? GetCurrentRuntimeIdentifier()
                : runtimeIdentifier.Trim();
            string expectedFileName = GetExpectedAssetFileName(rid);

            if (assets == null || assets.Count == 0)
            {
                return new MatchedReleaseAsset(rid, expectedFileName, null, null, null, null);
            }

            ReleaseAssetInfo? asset = assets.FirstOrDefault(a =>
                string.Equals(a.Name, expectedFileName, StringComparison.OrdinalIgnoreCase));

            if (asset == null)
            {
                return new MatchedReleaseAsset(rid, expectedFileName, null, null, null, null);
            }

            string? sha256 = ExtractSha256FromDigest(asset.Digest)
                          ?? ExtractSha256FromReleaseBody(releaseBody, asset.Name);

            return new MatchedReleaseAsset(
                rid,
                expectedFileName,
                asset.Name,
                asset.DownloadUrl,
                asset.SizeBytes > 0 ? asset.SizeBytes : null,
                sha256);
        }

        public static string? ExtractSha256FromDigest(string? digest)
        {
            if (string.IsNullOrWhiteSpace(digest))
            {
                return null;
            }

            string trimmed = digest.Trim();
            const string prefix = "sha256:";
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[prefix.Length..].Trim();
            }

            return IsValidSha256Hex(trimmed) ? trimmed.ToLowerInvariant() : null;
        }

        /// <summary>
        /// Parses Markdown table rows such as <c>| SuperDownload-ConsoleApp-win-x64.zip | &lt;64-hex&gt; |</c>.
        /// </summary>
        public static string? ExtractSha256FromReleaseBody(string? releaseBody, string assetFileName)
        {
            if (string.IsNullOrWhiteSpace(releaseBody) || string.IsNullOrWhiteSpace(assetFileName))
            {
                return null;
            }

            string[] lines = releaseBody.Replace("\r\n", "\n").Split('\n');
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (!line.StartsWith('|') || !line.Contains(assetFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string[] cells = line.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (cells.Length < 2)
                {
                    continue;
                }

                bool nameMatched = false;
                string? foundHash = null;
                foreach (string cell in cells)
                {
                    string cleanCell = cell.Trim().Trim('`');
                    if (string.Equals(cleanCell, assetFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        nameMatched = true;
                    }
                    else if (IsValidSha256Hex(cleanCell))
                    {
                        foundHash = cleanCell.ToLowerInvariant();
                    }
                }

                if (nameMatched && foundHash != null)
                {
                    return foundHash;
                }
            }

            return null;
        }

        /// <summary>
        /// Parses <c>SHA256SUMS.txt</c> lines (<c>&lt;hex&gt;  filename</c> or <c>&lt;hex&gt; *filename</c>).
        /// </summary>
        public static string? ParseSha256SumsText(string? content, string assetFileName)
        {
            if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(assetFileName))
            {
                return null;
            }

            string[] lines = content.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length < 66 || line.StartsWith('#'))
                {
                    continue;
                }

                int spaceIdx = line.IndexOfAny([' ', '\t']);
                if (spaceIdx <= 0)
                {
                    continue;
                }

                string hashPart = line[..spaceIdx].Trim();
                if (!IsValidSha256Hex(hashPart))
                {
                    continue;
                }

                string filePart = line[(spaceIdx + 1)..].Trim().TrimStart('*');
                if (filePart.StartsWith("./", StringComparison.Ordinal))
                {
                    filePart = filePart[2..];
                }

                if (string.Equals(filePart, assetFileName, StringComparison.OrdinalIgnoreCase))
                {
                    return hashPart.ToLowerInvariant();
                }
            }

            return null;
        }

        private static bool IsValidSha256Hex(string value) =>
            !string.IsNullOrWhiteSpace(value) && Hex64Regex.IsMatch(value);
    }
}
