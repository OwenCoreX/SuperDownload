using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Helpers;

/// <summary>
/// Discovers alternative HTTP/HTTPS mirrors and optional embedded checksums using pure open standards:
/// RFC 6249 Metalink/HTTP response headers (<c>Link: &lt;url&gt;; rel="duplicate"</c>) and
/// RFC 5854 / Metalink v3 companion files (<c>.meta4</c> / <c>.metalink</c>).
/// 基于开放标准自动发现等价 HTTP/HTTPS 镜像源与内嵌哈希校验值：
/// 支持 RFC 6249 响应头（Link: rel="duplicate"）与 RFC 5854 / Metalink v3 伴随元数据文件（.meta4 / .metalink）。
/// </summary>
public static partial class MetalinkMirrorExtractor
{
    private static readonly TimeSpan CompanionProbeTimeout = TimeSpan.FromSeconds(3);
    private const int MaxMetalinkBytes = 1024 * 1024; // 1 MiB safety cap
    private const int MaxDiscoveredMirrors = 12;

    public sealed record MetalinkDiscoveryResult(
        IReadOnlyList<string> MirrorUrls,
        ExpectedHashInfo? ExpectedHash);

    /// <summary>
    /// Extracts RFC 6249 duplicate mirror URIs from HTTP <c>Link</c> response headers, ordered by <c>pri</c> ascending.
    /// </summary>
    public static IReadOnlyList<string> ExtractFromHeaders(HttpHeadRequestItem probe)
    {
        if (probe is null)
        {
            return [];
        }

        var rawLinkValues = new List<string>();
        if (probe.HttpRawResponseMessage?.Headers.TryGetValues("Link", out var headerValues) == true)
        {
            rawLinkValues.AddRange(headerValues);
        }
        else if (!string.IsNullOrWhiteSpace(probe.HttpHeadersString))
        {
            foreach (string line in probe.HttpHeadersString.Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("Link:", StringComparison.OrdinalIgnoreCase))
                {
                    rawLinkValues.Add(trimmed[5..].Trim());
                }
            }
        }

        if (rawLinkValues.Count == 0)
        {
            return [];
        }

        var candidates = new List<(string Url, int Priority, int Order)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int order = 0;

        foreach (string rawValue in rawLinkValues)
        {
            foreach (Match match in LinkHeaderRegex().Matches(rawValue))
            {
                string rawUrl = match.Groups["url"].Value.Trim();
                string paramsText = match.Groups["params"].Value;

                if (!IsDuplicateRel(paramsText) || !IsAllowedHttpUrl(rawUrl))
                {
                    continue;
                }

                if (!seen.Add(rawUrl))
                {
                    continue;
                }

                int priority = TryParsePriority(paramsText);
                candidates.Add((rawUrl, priority, order++));
            }
        }

        if (candidates.Count == 0)
        {
            return [];
        }

        candidates.Sort(static (a, b) =>
        {
            int priCmp = a.Priority.CompareTo(b.Priority);
            return priCmp != 0 ? priCmp : a.Order.CompareTo(b.Order);
        });

        return candidates.Take(MaxDiscoveredMirrors).Select(c => c.Url).ToList();
    }

    /// <summary>
    /// Probes companion <c>.meta4</c> (RFC 5854) and <c>.metalink</c> (v3) metadata files next to <paramref name="effectiveUrl"/>.
    /// </summary>
    public static async Task<MetalinkDiscoveryResult> TryProbeCompanionMetalinkAsync(
        HttpClient httpClient,
        string effectiveUrl,
        string? expectedFileName,
        CancellationToken cancellationToken = default)
    {
        if (httpClient is null ||
            string.IsNullOrWhiteSpace(effectiveUrl) ||
            !Uri.TryCreate(effectiveUrl.Trim(), UriKind.Absolute, out Uri? uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            return new MetalinkDiscoveryResult([], null);
        }

        string baseWithoutQuery = uri.GetLeftPart(UriPartial.Path);
        if (baseWithoutQuery.EndsWith('/'))
        {
            return new MetalinkDiscoveryResult([], null);
        }

        // Skip redundant probes if the URL itself is already a metalink document.
        if (baseWithoutQuery.EndsWith(".meta4", StringComparison.OrdinalIgnoreCase) ||
            baseWithoutQuery.EndsWith(".metalink", StringComparison.OrdinalIgnoreCase))
        {
            return new MetalinkDiscoveryResult([], null);
        }

        string[] suffixes = [".meta4", ".metalink"];
        foreach (string suffix in suffixes)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            string candidateUrl = baseWithoutQuery + suffix;
            string? xml = await TryFetchTextAsync(httpClient, candidateUrl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(xml))
            {
                continue;
            }

            MetalinkDiscoveryResult parsed = ParseMetalinkXml(xml, expectedFileName, candidateUrl);
            if (parsed.MirrorUrls.Count > 0 || parsed.ExpectedHash != null)
            {
                return parsed;
            }
        }

        return new MetalinkDiscoveryResult([], null);
    }

    /// <summary>
    /// Safely parses Metalink v4 (RFC 5854) or Metalink v3 XML with DTD processing prohibited.
    /// </summary>
    public static MetalinkDiscoveryResult ParseMetalinkXml(string xml, string? expectedFileName, string sourceLabel = "Metalink")
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return new MetalinkDiscoveryResult([], null);
        }

        var mirrors = new List<(string Url, int Priority, int Order)>();
        var seenUrls = new HashSet<string>(StringComparer.Ordinal);
        ExpectedHashInfo? bestHash = null;
        int bestHashRank = -1;
        int order = 0;

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = true,
                MaxCharactersFromEntities = 1024,
                MaxCharactersInDocument = MaxMetalinkBytes
            };

            using var stringReader = new StringReader(xml);
            using var reader = XmlReader.Create(stringReader, settings);

            bool insideMatchingFile = string.IsNullOrWhiteSpace(expectedFileName);
            int fileDepth = -1;
            int currentFileCount = 0;
            bool matchedAnyFileByName = false;

            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    string localName = reader.LocalName;
                    if (localName.Equals("file", StringComparison.OrdinalIgnoreCase))
                    {
                        currentFileCount++;
                        fileDepth = reader.Depth;
                        string? fileNameAttr = reader.GetAttribute("name");
                        if (!string.IsNullOrWhiteSpace(expectedFileName))
                        {
                            insideMatchingFile = !string.IsNullOrWhiteSpace(fileNameAttr) &&
                                                 string.Equals(fileNameAttr.Trim(), expectedFileName.Trim(), StringComparison.OrdinalIgnoreCase);
                            if (insideMatchingFile)
                            {
                                matchedAnyFileByName = true;
                            }
                        }
                        else
                        {
                            insideMatchingFile = currentFileCount == 1;
                        }
                        continue;
                    }

                    if (!insideMatchingFile)
                    {
                        continue;
                    }

                    if (localName.Equals("url", StringComparison.OrdinalIgnoreCase))
                    {
                        int priority = ParseIntAttribute(reader.GetAttribute("priority") ?? reader.GetAttribute("preference"), defaultValue: 999);
                        // In Metalink v3, "preference" is higher-is-better (1..100); normalize to lower-is-better.
                        if (reader.GetAttribute("priority") == null && reader.GetAttribute("preference") != null)
                        {
                            priority = Math.Max(0, 100 - priority);
                        }

                        string text = reader.ReadElementContentAsString().Trim();
                        if (IsAllowedHttpUrl(text) && seenUrls.Add(text))
                        {
                            mirrors.Add((text, priority, order++));
                        }
                    }
                    else if (localName.Equals("hash", StringComparison.OrdinalIgnoreCase))
                    {
                        string? typeAttr = reader.GetAttribute("type");
                        string value = reader.ReadElementContentAsString().Trim();
                        ExpectedHashInfo? candidateHash = TryBuildHashFromMetalink(typeAttr, value, sourceLabel);
                        if (candidateHash != null)
                        {
                            int rank = GetHashStrengthRank(candidateHash.Algorithm);
                            if (rank > bestHashRank)
                            {
                                bestHash = candidateHash;
                                bestHashRank = rank;
                            }
                        }
                    }
                }
                else if (reader.NodeType == XmlNodeType.EndElement &&
                         reader.LocalName.Equals("file", StringComparison.OrdinalIgnoreCase) &&
                         reader.Depth == fileDepth)
                {
                    insideMatchingFile = false;
                    fileDepth = -1;
                }
            }

            // If a filename was specified but no <file name="..."> matched and there was only 1 file, keep empty to avoid mixing wrong files.
            _ = matchedAnyFileByName;
        }
        catch
        {
            return new MetalinkDiscoveryResult([], null);
        }

        mirrors.Sort(static (a, b) =>
        {
            int priCmp = a.Priority.CompareTo(b.Priority);
            return priCmp != 0 ? priCmp : a.Order.CompareTo(b.Order);
        });

        IReadOnlyList<string> orderedUrls = mirrors.Take(MaxDiscoveredMirrors).Select(m => m.Url).ToList();
        return new MetalinkDiscoveryResult(orderedUrls, bestHash);
    }

    private static async Task<string?> TryFetchTextAsync(
        HttpClient httpClient,
        string url,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(CompanionProbeTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrWhiteSpace(mediaType) &&
                mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxMetalinkBytes)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
            using var ms = new MemoryStream();
            byte[] buffer = new byte[8192];
            int total = 0;
            while (true)
            {
                int read = await stream.ReadAsync(buffer, timeoutCts.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > MaxMetalinkBytes)
                {
                    return null;
                }

                ms.Write(buffer, 0, read);
            }

            return Encoding.UTF8.GetString(ms.ToArray());
        }
        catch
        {
            return null;
        }
    }

    private static bool IsDuplicateRel(string paramsText)
    {
        if (string.IsNullOrWhiteSpace(paramsText))
        {
            return false;
        }

        Match relMatch = RelParamRegex().Match(paramsText);
        if (!relMatch.Success)
        {
            return false;
        }

        string relValue = relMatch.Groups["val"].Value.Trim();
        foreach (string token in relValue.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Equals("duplicate", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int TryParsePriority(string paramsText)
    {
        Match priMatch = PriParamRegex().Match(paramsText);
        if (priMatch.Success && int.TryParse(priMatch.Groups["val"].Value, out int pri) && pri >= 0)
        {
            return pri;
        }

        return 999;
    }

    private static int ParseIntAttribute(string? raw, int defaultValue)
    {
        return int.TryParse(raw?.Trim(), out int val) && val >= 0 ? val : defaultValue;
    }

    private static bool IsAllowedHttpUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
               uri.Scheme is "http" or "https";
    }

    private static ExpectedHashInfo? TryBuildHashFromMetalink(string? rawType, string value, string source)
    {
        if (string.IsNullOrWhiteSpace(rawType) || string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string normalized = rawType.Trim().ToLowerInvariant();
        string? alg = normalized switch
        {
            "sha-256" or "sha256" when value.Length == 64 => "SHA256",
            "sha-512" or "sha512" when value.Length == 128 => "SHA512",
            "sha-384" or "sha384" when value.Length == 96 => "SHA384",
            "sha-1" or "sha1" when value.Length == 40 => "SHA1",
            "md5" when value.Length == 32 => "MD5",
            _ => null
        };

        if (alg == null)
        {
            return null;
        }

        foreach (char c in value)
        {
            if (!Uri.IsHexDigit(c))
            {
                return null;
            }
        }

        return new ExpectedHashInfo(alg, value.ToLowerInvariant(), source);
    }

    private static int GetHashStrengthRank(string algorithm) => algorithm.ToUpperInvariant() switch
    {
        "SHA512" => 50,
        "SHA384" => 40,
        "SHA256" => 30,
        "SHA1" => 20,
        "MD5" => 10,
        _ => 0
    };

    [GeneratedRegex(@"<(?<url>[^>]+)>\s*(?<params>(?:;[^,]*)*)", RegexOptions.Compiled)]
    private static partial Regex LinkHeaderRegex();

    [GeneratedRegex(@";\s*rel\s*=\s*(?:""(?<val>[^""]+)""|(?<val>[^;\s,]+))", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex RelParamRegex();

    [GeneratedRegex(@";\s*pri\s*=\s*(?:""(?<val>\d+)""|(?<val>\d+))", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PriParamRegex();
}
