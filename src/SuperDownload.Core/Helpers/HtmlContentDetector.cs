using System.Buffers;
using System.Net.Http;
using System.Text;

namespace SuperDownload.Core.Helpers;

/// <summary>
/// Detects HTML webpages from HTTP Content-Type headers or leading payload bytes
/// so anti-crawl verification, login, or error pages are surfaced with clear warnings.
/// 通过 HTTP Content-Type 响应头或文件头部字节特征识别 HTML 网页，
/// 防止将反爬验证页、登录页或错误页静默当作目标二进制文件下载。
/// </summary>
public static class HtmlContentDetector
{
    private const int DefaultSampleSize = 4096;

    private static readonly string[] SecondaryHtmlStartTags =
    [
        "<head",
        "<title",
        "<meta",
        "<body",
        "<noscript"
    ];

    private static readonly string[] HtmlStructuralMarkers =
    [
        "</html>",
        "</head>",
        "</title>",
        "</script>",
        "</body>",
        "</div>",
        "</noscript>",
        "<!doctype",
        "<html",
        "<head",
        "<body",
        "<meta",
        "<title"
    ];

    /// <summary>
    /// Extracts the normalized media type (without parameters such as <c>; charset=utf-8</c>) from a Content-Type string.
    /// 从原始 Content-Type 字符串中提取规范化的媒体类型（去除 <c>; charset=utf-8</c> 等参数）。
    /// </summary>
    public static string? NormalizeMediaType(string? rawContentType)
    {
        if (string.IsNullOrWhiteSpace(rawContentType))
        {
            return null;
        }

        int semicolonIndex = rawContentType.IndexOf(';');
        string mediaType = (semicolonIndex >= 0 ? rawContentType[..semicolonIndex] : rawContentType).Trim();
        return string.IsNullOrWhiteSpace(mediaType) ? null : mediaType;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="contentType"/> represents an HTML or XHTML document.
    /// 判断 <paramref name="contentType"/> 是否为 HTML 或 XHTML 网页类型。
    /// </summary>
    public static bool IsHtmlMimeType(string? contentType)
    {
        string? mediaType = NormalizeMediaType(contentType);
        if (string.IsNullOrWhiteSpace(mediaType))
        {
            return false;
        }

        return string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Extracts the media type from an <see cref="HttpResponseMessage"/> using typed headers with raw-header fallback.
    /// 从 <see cref="HttpResponseMessage"/> 提取媒体类型（强类型标头优先，失败时回退至原始标头）。
    /// </summary>
    public static string? GetMediaType(HttpResponseMessage? response)
    {
        if (response == null)
        {
            return null;
        }

        string? mediaType = response.Content?.Headers?.ContentType?.MediaType;
        if (!string.IsNullOrWhiteSpace(mediaType))
        {
            return mediaType.Trim();
        }

        if (response.Content?.Headers?.NonValidated.TryGetValues("Content-Type", out var contentValues) == true)
        {
            string? normalized = NormalizeMediaType(string.Join(", ", contentValues));
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                return normalized;
            }
        }

        if (response.Headers.NonValidated.TryGetValues("Content-Type", out var responseValues))
        {
            string? normalized = NormalizeMediaType(string.Join(", ", responseValues));
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                return normalized;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns <see langword="true"/> if the HTTP response declares an HTML/XHTML Content-Type.
    /// 判断 HTTP 响应的 Content-Type 是否声明为 HTML/XHTML 网页。
    /// </summary>
    public static bool IsHtmlResponse(HttpResponseMessage? response)
    {
        return IsHtmlMimeType(GetMediaType(response));
    }

    /// <summary>
    /// Inspects leading bytes of a downloaded payload to determine whether it appears to be an HTML webpage.
    /// 检查已下载数据流或文件的头部字节，判断内容是否为 HTML 网页。
    /// </summary>
    public static bool LooksLikeHtmlPayload(ReadOnlySpan<byte> sample)
    {
        if (sample.Length < 5)
        {
            return false;
        }

        string? text = DecodeTextSample(sample);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        ReadOnlySpan<char> span = SkipLeadingWhitespaceCommentsAndXmlDecl(text.AsSpan());
        if (span.IsEmpty || span[0] != '<')
        {
            return false;
        }

        // 1. <!DOCTYPE html ...>
        if (StartsWithDocTypeHtml(span))
        {
            return true;
        }

        // 2. <html ...> or <html>
        if (StartsWithTagName(span, "<html"))
        {
            return true;
        }

        // 3. Structural HTML head/body/meta/title/noscript tags paired with another HTML structural marker
        foreach (string tag in SecondaryHtmlStartTags)
        {
            if (StartsWithTagName(span, tag) && ContainsAnyHtmlMarker(span))
            {
                return true;
            }
        }

        // 4. Bare <script> anti-crawl redirect/challenge pages (e.g. <script>window.location=...</script>)
        if (StartsWithTagName(span, "<script") &&
            span.IndexOf("</script>", StringComparison.OrdinalIgnoreCase) >= 0 &&
            (span.IndexOf("document.", StringComparison.OrdinalIgnoreCase) >= 0 ||
             span.IndexOf("window.", StringComparison.OrdinalIgnoreCase) >= 0 ||
             span.IndexOf("location", StringComparison.OrdinalIgnoreCase) >= 0 ||
             span.IndexOf("<html", StringComparison.OrdinalIgnoreCase) >= 0 ||
             span.IndexOf("<body", StringComparison.OrdinalIgnoreCase) >= 0))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Reads the leading bytes of <paramref name="filePath"/> and returns <see langword="true"/> if it appears to be HTML.
    /// 读取指定文件头部字节并判断其内容是否为 HTML 网页。
    /// </summary>
    public static bool IsHtmlFile(string? filePath, int maxSampleBytes = DefaultSampleSize)
    {
        if (string.IsNullOrWhiteSpace(filePath) || maxSampleBytes <= 0)
        {
            return false;
        }

        try
        {
            if (!File.Exists(filePath))
            {
                return false;
            }

            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: Math.Min(maxSampleBytes, 4096),
                FileOptions.SequentialScan);

            byte[] buffer = ArrayPool<byte>.Shared.Rent(maxSampleBytes);
            try
            {
                int totalRead = 0;
                while (totalRead < maxSampleBytes)
                {
                    int read = stream.Read(buffer, totalRead, maxSampleBytes - totalRead);
                    if (read <= 0)
                    {
                        break;
                    }

                    totalRead += read;
                }

                return LooksLikeHtmlPayload(buffer.AsSpan(0, totalRead));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch
        {
            return false;
        }
    }

    private static string? DecodeTextSample(ReadOnlySpan<byte> sample)
    {
        if (sample.Length >= 3 && sample[0] == 0xEF && sample[1] == 0xBB && sample[2] == 0xBF)
        {
            ReadOnlySpan<byte> utf8Body = sample[3..];
            return utf8Body.Contains((byte)0) ? null : Encoding.UTF8.GetString(utf8Body);
        }

        if (sample.Length >= 2 && sample[0] == 0xFF && sample[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(sample[2..]);
        }

        if (sample.Length >= 2 && sample[0] == 0xFE && sample[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(sample[2..]);
        }

        if (sample.Contains((byte)0))
        {
            return null;
        }

        return Encoding.UTF8.GetString(sample);
    }

    private static ReadOnlySpan<char> SkipLeadingWhitespaceCommentsAndXmlDecl(ReadOnlySpan<char> span)
    {
        for (int pass = 0; pass < 8; pass++)
        {
            span = span.TrimStart();
            if (span.StartsWith("<!--", StringComparison.Ordinal))
            {
                int endComment = span[4..].IndexOf("-->", StringComparison.Ordinal);
                if (endComment < 0)
                {
                    return ReadOnlySpan<char>.Empty;
                }

                span = span[(4 + endComment + 3)..];
                continue;
            }

            if (span.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            {
                int endDecl = span[5..].IndexOf("?>", StringComparison.Ordinal);
                if (endDecl < 0)
                {
                    return ReadOnlySpan<char>.Empty;
                }

                span = span[(5 + endDecl + 2)..];
                continue;
            }

            break;
        }

        return span.TrimStart();
    }

    private static bool StartsWithDocTypeHtml(ReadOnlySpan<char> span)
    {
        const string prefix = "<!doctype";
        if (!span.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ReadOnlySpan<char> rest = span[prefix.Length..];
        if (rest.IsEmpty || !char.IsWhiteSpace(rest[0]))
        {
            return false;
        }

        rest = rest.TrimStart();
        if (!rest.StartsWith("html", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return rest.Length == 4 || char.IsWhiteSpace(rest[4]) || rest[4] == '>';
    }

    private static bool StartsWithTagName(ReadOnlySpan<char> span, string tagWithOpenBracket)
    {
        if (!span.StartsWith(tagWithOpenBracket, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (span.Length == tagWithOpenBracket.Length)
        {
            return false;
        }

        char next = span[tagWithOpenBracket.Length];
        return char.IsWhiteSpace(next) || next is '>' or '/';
    }

    private static bool ContainsAnyHtmlMarker(ReadOnlySpan<char> span)
    {
        foreach (string marker in HtmlStructuralMarkers)
        {
            if (span.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }
}
