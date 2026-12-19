using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Helpers;

/// <summary>
/// Extracts expected file checksums from URLs, HTTP response headers, companion checksum files,
/// and user-supplied hash strings, and verifies computed hashes against them.
/// 从 URL 参数、HTTP 响应头、同目录校验文件或用户输入中提取期望哈希值，并与实际计算结果比对验证。
/// </summary>
public static partial class ExpectedHashExtractor
{
    private static readonly TimeSpan CompanionProbeTimeout = TimeSpan.FromSeconds(3);
    private const int MaxCompanionFileBytes = 512 * 1024; // 512 KiB safety cap

    private static readonly HashSet<string> GenericHashQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "hash",
        "checksum",
        "digest",
        "filehash",
        "file_hash",
        "file-hash",
        "integrity"
    };

    /// <summary>
    /// Inspects URL query parameters (e.g. sha256, sha512, sha1, md5, hash, checksum) and extracts
    /// a recognized hexadecimal hash if present.
    /// </summary>
    public static ExpectedHashInfo? TryExtractFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) ||
            string.IsNullOrEmpty(uri.Query))
        {
            return null;
        }

        ExpectedHashInfo? best = null;
        int bestRank = -1;

        ReadOnlySpan<char> query = uri.Query.AsSpan();
        if (query.Length > 0 && query[0] == '?')
        {
            query = query[1..];
        }

        while (!query.IsEmpty)
        {
            int ampIndex = query.IndexOf('&');
            ReadOnlySpan<char> pair = ampIndex >= 0 ? query[..ampIndex] : query;
            query = ampIndex >= 0 ? query[(ampIndex + 1)..] : ReadOnlySpan<char>.Empty;

            if (pair.IsEmpty)
            {
                continue;
            }

            int eqIndex = pair.IndexOf('=');
            if (eqIndex <= 0 || eqIndex == pair.Length - 1)
            {
                continue;
            }

            string key = Uri.UnescapeDataString(pair[..eqIndex].ToString()).Trim();
            string rawValue = Uri.UnescapeDataString(pair[(eqIndex + 1)..].ToString()).Trim();

            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(rawValue))
            {
                continue;
            }

            ExpectedHashInfo? candidate = TryParseQueryHashPair(key, rawValue);
            if (candidate is null)
            {
                continue;
            }

            int rank = GetAlgorithmStrengthRank(candidate.Algorithm);
            if (rank > bestRank)
            {
                best = candidate;
                bestRank = rank;
            }
        }

        return best;
    }

    /// <summary>
    /// Extracts an expected hash from HTTP response headers captured in <paramref name="probe"/>:
    /// Repr-Digest, Digest, Content-MD5, x-cos-meta-md5, x-oss-meta-md5, and strong non-multipart 32-hex ETag.
    /// </summary>
    public static ExpectedHashInfo? TryExtractFromHeaders(HttpHeadRequestItem probe)
    {
        if (probe is null)
        {
            return null;
        }

        // 1. Repr-Digest (RFC 9530)
        ExpectedHashInfo? fromReprDigest = TryParseDigestHeader(probe.ReprDigestHeader, "Repr-Digest");
        if (fromReprDigest is not null)
        {
            return fromReprDigest;
        }

        // 2. Digest (RFC 3230)
        ExpectedHashInfo? fromDigest = TryParseDigestHeader(probe.DigestHeader, "Digest");
        if (fromDigest is not null)
        {
            return fromDigest;
        }

        // 3. Content-MD5 (Base64 -> lowercase hex)
        ExpectedHashInfo? fromContentMd5 = TryParseMd5Value(probe.ContentMd5, "Content-MD5");
        if (fromContentMd5 is not null)
        {
            return fromContentMd5;
        }

        // 4. Tencent COS metadata MD5
        ExpectedHashInfo? fromCosMd5 = TryParseMd5Value(probe.CosMetaMd5, "x-cos-meta-md5");
        if (fromCosMd5 is not null)
        {
            return fromCosMd5;
        }

        // 5. Alibaba OSS metadata MD5
        ExpectedHashInfo? fromOssMd5 = TryParseMd5Value(probe.OssMetaMd5, "x-oss-meta-md5");
        if (fromOssMd5 is not null)
        {
            return fromOssMd5;
        }

        // 6. Strong non-multipart 32-hex ETag
        return TryParseStrongMd5ETag(probe.ETag);
    }

    /// <summary>
    /// Probes common companion checksum files (&lt;url&gt;.sha256, &lt;url&gt;.sha256sum, &lt;url&gt;.md5,
    /// and sibling SHA256SUMS / MD5SUMS) with a short 3-second timeout per probe.
    /// Never throws on 404, timeout, or network errors.
    /// </summary>
    public static async Task<ExpectedHashInfo?> TryProbeCompanionHashAsync(
        HttpClient httpClient,
        string fileUrl,
        string? fileName,
        CancellationToken cancellationToken = default)
    {
        if (httpClient is null ||
            string.IsNullOrWhiteSpace(fileUrl) ||
            !Uri.TryCreate(fileUrl.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        string basePathUrl = uri.GetLeftPart(UriPartial.Path);
        if (string.IsNullOrEmpty(basePathUrl) || basePathUrl.EndsWith('/'))
        {
            return null;
        }

        int lastSlash = basePathUrl.LastIndexOf('/');
        string directoryUrl = lastSlash >= 0 ? basePathUrl[..(lastSlash + 1)] : basePathUrl + "/";

        string? targetFileName = !string.IsNullOrWhiteSpace(fileName)
            ? Path.GetFileName(fileName.Trim())
            : Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));

        (string ProbeUrl, string DefaultAlgorithm, string Source, bool IsMultiFileList)[][] probeBatches =
        [
            // Batch 1: SHA256 (most common on Linux/OSS mirrors, including case-sensitive uppercase & singular variants).
            [
                ($"{basePathUrl}.sha256", "SHA256", "Companion (.sha256)", false),
                ($"{basePathUrl}.SHA256SUM", "SHA256", "Companion (.SHA256SUM)", false),
                ($"{basePathUrl}.sha256sum", "SHA256", "Companion (.sha256sum)", false),
                ($"{basePathUrl}.SHA256", "SHA256", "Companion (.SHA256)", false),
                ($"{directoryUrl}SHA256SUMS", "SHA256", "Companion (SHA256SUMS)", true),
                ($"{directoryUrl}SHA256SUM", "SHA256", "Companion (SHA256SUM)", true)
            ],
            // Batch 2: SHA512
            [
                ($"{basePathUrl}.sha512", "SHA512", "Companion (.sha512)", false),
                ($"{basePathUrl}.SHA512SUM", "SHA512", "Companion (.SHA512SUM)", false),
                ($"{basePathUrl}.sha512sum", "SHA512", "Companion (.sha512sum)", false),
                ($"{basePathUrl}.SHA512", "SHA512", "Companion (.SHA512)", false),
                ($"{directoryUrl}SHA512SUMS", "SHA512", "Companion (SHA512SUMS)", true),
                ($"{directoryUrl}SHA512SUM", "SHA512", "Companion (SHA512SUM)", true)
            ],
            // Batch 3: SHA1
            [
                ($"{basePathUrl}.sha1", "SHA1", "Companion (.sha1)", false),
                ($"{basePathUrl}.SHA1SUM", "SHA1", "Companion (.SHA1SUM)", false),
                ($"{basePathUrl}.sha1sum", "SHA1", "Companion (.sha1sum)", false),
                ($"{basePathUrl}.SHA1", "SHA1", "Companion (.SHA1)", false),
                ($"{directoryUrl}SHA1SUMS", "SHA1", "Companion (SHA1SUMS)", true),
                ($"{directoryUrl}SHA1SUM", "SHA1", "Companion (SHA1SUM)", true)
            ],
            // Batch 4: MD5
            [
                ($"{basePathUrl}.md5", "MD5", "Companion (.md5)", false),
                ($"{basePathUrl}.MD5SUM", "MD5", "Companion (.MD5SUM)", false),
                ($"{basePathUrl}.md5sum", "MD5", "Companion (.md5sum)", false),
                ($"{basePathUrl}.MD5", "MD5", "Companion (.MD5)", false),
                ($"{directoryUrl}MD5SUMS", "MD5", "Companion (MD5SUMS)", true),
                ($"{directoryUrl}MD5SUM", "MD5", "Companion (MD5SUM)", true)
            ]
        ];

        foreach (var batch in probeBatches)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            Task<ExpectedHashInfo?>[] tasks = new Task<ExpectedHashInfo?>[batch.Length];
            for (int i = 0; i < batch.Length; i++)
            {
                var probe = batch[i];
                tasks[i] = TryFetchAndParseCompanionAsync(
                    httpClient,
                    probe.ProbeUrl,
                    probe.DefaultAlgorithm,
                    probe.Source,
                    targetFileName,
                    probe.IsMultiFileList,
                    cancellationToken);
            }

            ExpectedHashInfo?[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            foreach (ExpectedHashInfo? result in results)
            {
                if (result is not null)
                {
                    return result;
                }
            }
        }

        return null;
    }

    private static async Task<ExpectedHashInfo?> TryFetchAndParseCompanionAsync(
        HttpClient httpClient,
        string probeUrl,
        string defaultAlgorithm,
        string source,
        string? targetFileName,
        bool isMultiFileList,
        CancellationToken cancellationToken)
    {
        string? content = await TryFetchCompanionTextAsync(httpClient, probeUrl, cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        return TryParseChecksumFileContent(
            content,
            defaultAlgorithm,
            source,
            targetFileName,
            isMultiFileList);
    }

    /// <summary>
    /// Parses a user-supplied expected hash string in <c>algo:hex</c>, <c>algo=hex</c>, or bare hex format.
    /// </summary>
    public static ExpectedHashInfo? TryParseUserInput(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        string trimmed = input.Trim();

        // Check for prefixed format: sha256:<hex> or md5=<hex>
        int sepIndex = trimmed.IndexOfAny([':', '=']);
        if (sepIndex > 0 && sepIndex < trimmed.Length - 1)
        {
            string algoPart = trimmed[..sepIndex].Trim();
            string hexPart = trimmed[(sepIndex + 1)..].Trim();

            string? canonicalAlgo = TryNormalizeSupportedAlgorithm(algoPart);
            if (canonicalAlgo is not null && IsValidHexForAlgorithm(hexPart, canonicalAlgo))
            {
                return new ExpectedHashInfo(canonicalAlgo, hexPart.ToLowerInvariant(), "User");
            }

            return null;
        }

        // Bare hex string: infer algorithm by length (CRC32/MD5/SHA1/SHA256/SHA384/SHA512)
        if (!IsAsciiHex(trimmed))
        {
            return null;
        }

        string? inferred = InferAlgorithmFromHexLength(trimmed.Length, allowCrc32: true);
        return inferred is not null
            ? new ExpectedHashInfo(inferred, trimmed.ToLowerInvariant(), "User")
            : null;
    }

    /// <summary>
    /// Verifies computed hashes against an optional expected hash using case-insensitive algorithm and hex comparison.
    /// </summary>
    public static HashVerificationResult Verify(
        ExpectedHashInfo? expected,
        IReadOnlyList<HashResult> computedHashes)
    {
        if (expected is null)
        {
            return new HashVerificationResult(
                HasExpected: false,
                IsMatch: false,
                Expected: null,
                Actual: null);
        }

        if (computedHashes is null || computedHashes.Count == 0)
        {
            return new HashVerificationResult(
                HasExpected: true,
                IsMatch: false,
                Expected: expected,
                Actual: null);
        }

        string normalizedExpectedAlgo = NormalizeAlgorithmKey(expected.Algorithm);
        HashResult? matchedActual = null;

        for (int i = 0; i < computedHashes.Count; i++)
        {
            HashResult candidate = computedHashes[i];
            if (string.Equals(NormalizeAlgorithmKey(candidate.Algorithm), normalizedExpectedAlgo, StringComparison.Ordinal))
            {
                matchedActual = candidate;
                break;
            }
        }

        if (matchedActual is null || !matchedActual.Supported || string.IsNullOrWhiteSpace(matchedActual.Hex))
        {
            return new HashVerificationResult(
                HasExpected: true,
                IsMatch: false,
                Expected: expected,
                Actual: matchedActual);
        }

        bool isMatch = string.Equals(
            expected.HexValue.Trim(),
            matchedActual.Hex.Trim(),
            StringComparison.OrdinalIgnoreCase);

        return new HashVerificationResult(
            HasExpected: true,
            IsMatch: isMatch,
            Expected: expected,
            Actual: matchedActual);
    }

    private static ExpectedHashInfo? TryParseQueryHashPair(string key, string value)
    {
        string? explicitAlgo = TryNormalizeSupportedAlgorithm(key);
        if (explicitAlgo is not null)
        {
            if (IsValidHexForAlgorithm(value, explicitAlgo))
            {
                return new ExpectedHashInfo(explicitAlgo, value.ToLowerInvariant(), "URL");
            }

            return null;
        }

        if (!GenericHashQueryKeys.Contains(key))
        {
            return null;
        }

        // Support ?checksum=sha256:<hex> or ?hash=md5=<hex>
        int sepIndex = value.IndexOfAny([':', '=']);
        if (sepIndex > 0 && sepIndex < value.Length - 1)
        {
            string? prefixAlgo = TryNormalizeSupportedAlgorithm(value[..sepIndex].Trim());
            string hexPart = value[(sepIndex + 1)..].Trim();
            if (prefixAlgo is not null && IsValidHexForAlgorithm(hexPart, prefixAlgo))
            {
                return new ExpectedHashInfo(prefixAlgo, hexPart.ToLowerInvariant(), "URL");
            }

            return null;
        }

        if (!IsAsciiHex(value))
        {
            return null;
        }

        // For generic query params, only infer cryptographic hash lengths (32/40/64/96/128) to avoid false positives.
        string? inferred = InferAlgorithmFromHexLength(value.Length, allowCrc32: false);
        return inferred is not null
            ? new ExpectedHashInfo(inferred, value.ToLowerInvariant(), "URL")
            : null;
    }

    private static ExpectedHashInfo? TryParseDigestHeader(string? headerValue, string source)
    {
        if (string.IsNullOrWhiteSpace(headerValue))
        {
            return null;
        }

        ExpectedHashInfo? best = null;
        int bestRank = -1;

        foreach (string rawPart in headerValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // Drop any structured-field parameters after ';'
            int semiIndex = rawPart.IndexOf(';');
            string entry = semiIndex >= 0 ? rawPart[..semiIndex].Trim() : rawPart;

            int eqIndex = entry.IndexOf('=');
            if (eqIndex <= 0 || eqIndex == entry.Length - 1)
            {
                continue;
            }

            string algoRaw = entry[..eqIndex].Trim();
            string valueRaw = entry[(eqIndex + 1)..].Trim();

            string? canonicalAlgo = TryNormalizeDigestAlgorithm(algoRaw);
            if (canonicalAlgo is null)
            {
                continue;
            }

            int expectedByteLen = GetExpectedByteLength(canonicalAlgo);
            if (expectedByteLen <= 0)
            {
                continue;
            }

            // RFC 9530 wraps byte sequences in colons: sha-256=:base64:
            if (valueRaw.Length >= 2 && valueRaw[0] == ':' && valueRaw[^1] == ':')
            {
                valueRaw = valueRaw[1..^1].Trim();
            }

            string? hex = TryDecodeBase64ToHex(valueRaw, expectedByteLen);
            if (hex is null && IsValidHexForAlgorithm(valueRaw, canonicalAlgo))
            {
                hex = valueRaw.ToLowerInvariant();
            }

            if (hex is null)
            {
                continue;
            }

            int rank = GetAlgorithmStrengthRank(canonicalAlgo);
            if (rank > bestRank)
            {
                best = new ExpectedHashInfo(canonicalAlgo, hex, source);
                bestRank = rank;
            }
        }

        return best;
    }

    private static ExpectedHashInfo? TryParseMd5Value(string? rawValue, string source)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return null;
        }

        string trimmed = rawValue.Trim().Trim('"');
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        // Standard Content-MD5 is Base64-encoded 16-byte digest.
        string? hexFromBase64 = TryDecodeBase64ToHex(trimmed, expectedByteLength: 16);
        if (hexFromBase64 is not null)
        {
            return new ExpectedHashInfo("MD5", hexFromBase64, source);
        }

        // Cloud metadata headers (COS/OSS) frequently provide 32-char hex directly.
        if (trimmed.Length == 32 && IsAsciiHex(trimmed))
        {
            return new ExpectedHashInfo("MD5", trimmed.ToLowerInvariant(), source);
        }

        return null;
    }

    private static ExpectedHashInfo? TryParseStrongMd5ETag(string? etag)
    {
        if (string.IsNullOrWhiteSpace(etag))
        {
            return null;
        }

        string trimmed = etag.Trim();

        // Reject weak ETags (W/"...")
        if (trimmed.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string unquoted = trimmed.Trim('"').Trim();

        // Reject S3/OSS multipart ETags (e.g. "<md5>-<partCount>")
        if (unquoted.Contains('-'))
        {
            return null;
        }

        if (unquoted.Length == 32 && IsAsciiHex(unquoted))
        {
            return new ExpectedHashInfo("MD5", unquoted.ToLowerInvariant(), "ETag");
        }

        return null;
    }

    private static async Task<string?> TryFetchCompanionTextAsync(
        HttpClient httpClient,
        string probeUrl,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(CompanionProbeTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, probeUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));

            using HttpResponseMessage response = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrEmpty(mediaType) &&
                mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength.HasValue && contentLength.Value > MaxCompanionFileBytes)
            {
                return null;
            }

            await using Stream stream = await response.Content
                .ReadAsStreamAsync(timeoutCts.Token)
                .ConfigureAwait(false);

            using var ms = new MemoryStream();
            byte[] buffer = new byte[8192];
            int totalRead = 0;

            while (true)
            {
                int read = await stream.ReadAsync(buffer, timeoutCts.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                totalRead += read;
                if (totalRead > MaxCompanionFileBytes)
                {
                    return null;
                }

                ms.Write(buffer, 0, read);
            }

            string text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length).TrimStart('\uFEFF');
            if (text.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return text;
        }
        catch
        {
            // Never throw on 404, timeout, or network errors during optional companion hash probing.
            return null;
        }
    }

    private static ExpectedHashInfo? TryParseChecksumFileContent(
        string content,
        string defaultAlgorithm,
        string source,
        string? targetFileName,
        bool isMultiFileList)
    {
        var entries = new List<(string Algorithm, string Hex, string? FileName)>();

        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
            {
                continue;
            }

            // Format 1: BSD style — e.g. "SHA256 (filename.tar.gz) = <hex>"
            Match bsdMatch = BsdChecksumLineRegex().Match(line);
            if (bsdMatch.Success)
            {
                string? bsdAlgo = TryNormalizeSupportedAlgorithm(bsdMatch.Groups["algo"].Value);
                string bsdFile = bsdMatch.Groups["file"].Value.Trim();
                string bsdHex = bsdMatch.Groups["hex"].Value.Trim();
                if (bsdAlgo is not null && IsValidHexForAlgorithm(bsdHex, bsdAlgo))
                {
                    entries.Add((bsdAlgo, bsdHex.ToLowerInvariant(), bsdFile));
                }

                continue;
            }

            // Format 2: GNU coreutils style — "<hex>  <filename>" or "<hex> *<filename>" or "<hex> <filename>"
            Match gnuMatch = GnuChecksumLineRegex().Match(line);
            if (gnuMatch.Success)
            {
                string hex = gnuMatch.Groups["hex"].Value.Trim();
                string file = gnuMatch.Groups["file"].Value.Trim();
                string? algo = ResolveAlgorithmForHex(hex, defaultAlgorithm);
                if (algo is not null)
                {
                    entries.Add((algo, hex.ToLowerInvariant(), file));
                }

                continue;
            }

            // Format 3: Bare single-hash line (only valid for dedicated per-file companion like <url>.sha256)
            if (!isMultiFileList && IsAsciiHex(line))
            {
                string? algo = ResolveAlgorithmForHex(line, defaultAlgorithm);
                if (algo is not null)
                {
                    entries.Add((algo, line.ToLowerInvariant(), null));
                }
            }
        }

        if (entries.Count == 0)
        {
            return null;
        }

        // First, try to match the exact target filename when available.
        if (!string.IsNullOrWhiteSpace(targetFileName))
        {
            foreach (var entry in entries)
            {
                if (IsMatchingChecksumFileName(entry.FileName, targetFileName))
                {
                    return new ExpectedHashInfo(entry.Algorithm, entry.Hex, source);
                }
            }
        }

        // For dedicated per-file companions (<url>.sha256 / .sha256sum / .md5) with a single entry,
        // accept it even if the filename was omitted or renamed during redirect.
        if (!isMultiFileList && entries.Count == 1)
        {
            var single = entries[0];
            return new ExpectedHashInfo(single.Algorithm, single.Hex, source);
        }

        return null;
    }

    private static bool IsMatchingChecksumFileName(string? entryFileName, string targetFileName)
    {
        if (string.IsNullOrWhiteSpace(entryFileName))
        {
            return false;
        }

        string cleaned = entryFileName.Trim().TrimStart('*');
        if (cleaned.StartsWith("./", StringComparison.Ordinal) ||
            cleaned.StartsWith(".\\", StringComparison.Ordinal))
        {
            cleaned = cleaned[2..];
        }

        if (string.Equals(cleaned, targetFileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string leafName = Path.GetFileName(cleaned.Replace('\\', '/'));
        return string.Equals(leafName, targetFileName, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveAlgorithmForHex(string hex, string preferredAlgorithm)
    {
        if (IsValidHexForAlgorithm(hex, preferredAlgorithm))
        {
            return preferredAlgorithm;
        }

        return InferAlgorithmFromHexLength(hex.Length, allowCrc32: false);
    }

    private static string? TryDecodeBase64ToHex(string base64, int expectedByteLength)
    {
        try
        {
            byte[] bytes = Convert.FromBase64String(base64);
            return bytes.Length == expectedByteLength
                ? Convert.ToHexStringLower(bytes)
                : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string? TryNormalizeDigestAlgorithm(string rawAlgorithm)
    {
        string normalized = NormalizeAlgorithmKey(rawAlgorithm);
        return normalized switch
        {
            "SHA512" => "SHA512",
            "SHA384" => "SHA384",
            "SHA256" => "SHA256",
            "SHA1" or "SHA" => "SHA1",
            "MD5" => "MD5",
            _ => null
        };
    }

    private static string? TryNormalizeSupportedAlgorithm(string rawAlgorithm)
    {
        string normalized = NormalizeAlgorithmKey(rawAlgorithm);
        return normalized switch
        {
            "MD5" => "MD5",
            "SHA1" => "SHA1",
            "SHA256" => "SHA256",
            "SHA384" => "SHA384",
            "SHA512" => "SHA512",
            "SHA3256" => "SHA3-256",
            "SHA3384" => "SHA3-384",
            "SHA3512" => "SHA3-512",
            "CRC32" => "CRC32",
            "XXHASH64" => "XXHASH64",
            _ => null
        };
    }

    private static string NormalizeAlgorithmKey(string? algorithm)
    {
        if (string.IsNullOrWhiteSpace(algorithm))
        {
            return string.Empty;
        }

        Span<char> buffer = algorithm.Length <= 64
            ? stackalloc char[algorithm.Length]
            : new char[algorithm.Length];

        int length = 0;
        foreach (char c in algorithm)
        {
            if (c is '-' or '_' || char.IsWhiteSpace(c))
            {
                continue;
            }

            buffer[length++] = char.ToUpperInvariant(c);
        }

        return new string(buffer[..length]);
    }

    private static string? InferAlgorithmFromHexLength(int hexLength, bool allowCrc32) => hexLength switch
    {
        8 when allowCrc32 => "CRC32",
        32 => "MD5",
        40 => "SHA1",
        64 => "SHA256",
        96 => "SHA384",
        128 => "SHA512",
        _ => null
    };

    private static int GetExpectedByteLength(string canonicalAlgorithm) => canonicalAlgorithm switch
    {
        "CRC32" => 4,
        "XXHASH64" => 8,
        "MD5" => 16,
        "SHA1" => 20,
        "SHA256" or "SHA3-256" => 32,
        "SHA384" or "SHA3-384" => 48,
        "SHA512" or "SHA3-512" => 64,
        _ => -1
    };

    private static int GetAlgorithmStrengthRank(string canonicalAlgorithm) => canonicalAlgorithm switch
    {
        "SHA512" or "SHA3-512" => 6,
        "SHA384" or "SHA3-384" => 5,
        "SHA256" or "SHA3-256" => 4,
        "SHA1" => 3,
        "MD5" => 2,
        "XXHASH64" => 1,
        "CRC32" => 0,
        _ => -1
    };

    private static bool IsValidHexForAlgorithm(string value, string canonicalAlgorithm)
    {
        int expectedBytes = GetExpectedByteLength(canonicalAlgorithm);
        return expectedBytes > 0 &&
               value.Length == expectedBytes * 2 &&
               IsAsciiHex(value);
    }

    private static bool IsAsciiHex(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty)
        {
            return false;
        }

        for (int i = 0; i < value.Length; i++)
        {
            if (!char.IsAsciiHexDigit(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    [GeneratedRegex(@"^(?<algo>[A-Za-z0-9\-]+)\s*\((?<file>.+)\)\s*=\s*(?<hex>[0-9a-fA-F]{8,128})$", RegexOptions.CultureInvariant)]
    private static partial Regex BsdChecksumLineRegex();

    [GeneratedRegex(@"^(?<hex>[0-9a-fA-F]{32,128})\s+\*?(?<file>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex GnuChecksumLineRegex();
}
