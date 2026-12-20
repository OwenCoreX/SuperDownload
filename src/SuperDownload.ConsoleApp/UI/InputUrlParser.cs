using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Structured result produced by <see cref="InputUrlParser.Parse"/> from raw user input,
    /// including single URLs, dirty/Markdown links, mirror URL lists, and <c>curl</c> commands.
    /// <see cref="InputUrlParser.Parse"/> 解析用户输入后的结构化结果，支持单链接、脏链接/Markdown 链接、镜像列表与 <c>curl</c> 命令。
    /// </summary>
    public sealed record ParsedInputResult(
        bool IsValid,
        string PrimaryUrl,
        IReadOnlyList<string> MirrorUrls,
        Dictionary<string, string> Headers,
        string? Referer,
        string? Cookie,
        string? UserAgent,
        string? Authorization,
        bool WasCleaned,
        bool IsCurlCommand,
        string? Notice);

    /// <summary>
    /// Parses raw console task input into clean primary/mirror HTTP(S) URLs and optional HTTP headers/credentials
    /// extracted from <c>curl</c> commands or dirty/Markdown-formatted text.
    /// 解析控制台输入的原始任务文本，提取干净的主链接、镜像链接以及 <c>curl</c> 命令中的请求头与认证信息。
    /// </summary>
    public static class InputUrlParser
    {
        private static readonly Regex HttpUrlCandidateRegex = new(
            @"https?://[^\s""'<>`\[\];]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly HashSet<string> CurlValueFlags = new(StringComparer.Ordinal)
        {
            "-X", "--request",
            "-d", "--data", "--data-ascii", "--data-binary", "--data-raw", "--data-urlencode",
            "-o", "--output",
            "-x", "--proxy", "--proxy-user", "-U",
            "-m", "--max-time", "--connect-timeout",
            "-w", "--write-out",
            "-F", "--form", "--form-string",
            "-T", "--upload-file",
            "-c", "--cookie-jar",
            "-D", "--dump-header",
            "-r", "--range",
            "-K", "--config",
            "-E", "--cert", "--key", "--cacert", "--capath", "--ciphers",
            "--resolve", "--connect-to", "--interface", "--limit-rate", "--max-redirs",
            "--retry", "--retry-delay", "--retry-max-time", "--output-dir",
            "--header", "-H",
            "--cookie", "-b",
            "--referer", "-e",
            "--user-agent", "-A",
            "--user", "-u",
            "--url"
        };

        /// <summary>
        /// Parses raw user input into a <see cref="ParsedInputResult"/>.
        /// 将原始用户输入解析为 <see cref="ParsedInputResult"/>。
        /// </summary>
        public static ParsedInputResult Parse(string? rawInput, bool isZhCn = false)
        {
            if (string.IsNullOrWhiteSpace(rawInput))
            {
                return InvalidResult();
            }

            string trimmed = rawInput.Trim();

            if (IsCurlInvocation(trimmed))
            {
                return ParseCurlCommand(trimmed, isZhCn);
            }

            return ParseUrlInput(trimmed, isZhCn);
        }

        private static ParsedInputResult InvalidResult(string? notice = null)
        {
            return new ParsedInputResult(
                IsValid: false,
                PrimaryUrl: string.Empty,
                MirrorUrls: Array.Empty<string>(),
                Headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                Referer: null,
                Cookie: null,
                UserAgent: null,
                Authorization: null,
                WasCleaned: false,
                IsCurlCommand: false,
                Notice: notice);
        }

        private static bool IsCurlInvocation(string trimmed)
        {
            return StartsWithCommand(trimmed, "curl") || StartsWithCommand(trimmed, "curl.exe");
        }

        private static bool StartsWithCommand(string input, string command)
        {
            if (!input.StartsWith(command, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (input.Length == command.Length)
            {
                return false;
            }

            char next = input[command.Length];
            return char.IsWhiteSpace(next);
        }

        private static ParsedInputResult ParseCurlCommand(string trimmed, bool isZhCn)
        {
            bool isCmdStyle = trimmed.Contains("^\r", StringComparison.Ordinal) ||
                              trimmed.Contains("^\n", StringComparison.Ordinal) ||
                              trimmed.StartsWith("curl.exe", StringComparison.OrdinalIgnoreCase);

            string normalized = NormalizeCurlContinuations(trimmed);
            List<string> tokens = TokenizeCurl(normalized, isCmdStyle);

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? referer = null;
            string? cookie = null;
            string? userAgent = null;
            string? authorization = null;

            var urls = new List<string>();
            var seenUrls = new HashSet<string>(StringComparer.Ordinal);

            // Start at index 1 to skip "curl" / "curl.exe"
            for (int i = 1; i < tokens.Count; i++)
            {
                string token = tokens[i];
                if (string.IsNullOrEmpty(token))
                {
                    continue;
                }

                // Handle --option=value forms
                if (TrySplitLongOption(token, out string optName, out string optValue))
                {
                    ApplyCurlOption(optName, optValue, headers, ref referer, ref cookie, ref userAgent, ref authorization, urls, seenUrls);
                    continue;
                }

                // Handle known flags that take a following argument
                if (token is "-H" or "--header" or "-b" or "--cookie" or "-e" or "--referer"
                    or "-A" or "--user-agent" or "-u" or "--user" or "--url")
                {
                    if (i + 1 < tokens.Count)
                    {
                        string val = tokens[++i];
                        ApplyCurlOption(token, val, headers, ref referer, ref cookie, ref userAgent, ref authorization, urls, seenUrls);
                    }

                    continue;
                }

                // Handle compact short flags like -H"Key: Val" or -u"user:pass"
                if (token.Length > 2 && token[0] == '-' && token[1] != '-')
                {
                    string shortFlag = token[..2];
                    if (shortFlag is "-H" or "-b" or "-e" or "-A" or "-u")
                    {
                        ApplyCurlOption(shortFlag, token[2..], headers, ref referer, ref cookie, ref userAgent, ref authorization, urls, seenUrls);
                        continue;
                    }
                }

                // Skip other curl flags and their arguments so non-URL flag values aren't misread
                if (token.StartsWith('-'))
                {
                    if (CurlValueFlags.Contains(token) && i + 1 < tokens.Count)
                    {
                        i++;
                    }

                    continue;
                }

                // Positional argument: attempt to extract clean http/https URL(s)
                ExtractCleanUrlsFromFragment(token, urls, seenUrls, out _);
            }

            if (urls.Count == 0)
            {
                string notice = isZhCn
                    ? "检测到 curl 命令，但未找到有效的 HTTP/HTTPS 下载链接。"
                    : "Detected curl command, but no valid HTTP/HTTPS URL was found.";
                return new ParsedInputResult(
                    IsValid: false,
                    PrimaryUrl: string.Empty,
                    MirrorUrls: Array.Empty<string>(),
                    Headers: headers,
                    Referer: referer,
                    Cookie: cookie,
                    UserAgent: userAgent,
                    Authorization: authorization,
                    WasCleaned: false,
                    IsCurlCommand: true,
                    Notice: notice);
            }

            string primaryUrl = urls[0];
            List<string> mirrors = urls.Count > 1 ? urls.GetRange(1, urls.Count - 1) : [];

            int extraCount = headers.Count
                + (referer != null && !headers.ContainsKey("Referer") ? 1 : 0)
                + (cookie != null && !headers.ContainsKey("Cookie") ? 1 : 0)
                + (userAgent != null && !headers.ContainsKey("User-Agent") ? 1 : 0)
                + (authorization != null && !headers.ContainsKey("Authorization") ? 1 : 0);

            string curlNotice = BuildCurlNotice(primaryUrl, mirrors.Count, extraCount, isZhCn);

            return new ParsedInputResult(
                IsValid: true,
                PrimaryUrl: primaryUrl,
                MirrorUrls: mirrors,
                Headers: headers,
                Referer: referer,
                Cookie: cookie,
                UserAgent: userAgent,
                Authorization: authorization,
                WasCleaned: true,
                IsCurlCommand: true,
                Notice: curlNotice);
        }

        private static void ApplyCurlOption(
            string option,
            string value,
            Dictionary<string, string> headers,
            ref string? referer,
            ref string? cookie,
            ref string? userAgent,
            ref string? authorization,
            List<string> urls,
            HashSet<string> seenUrls)
        {
            switch (option)
            {
                case "-H":
                case "--header":
                    {
                        int colonIdx = value.IndexOf(':');
                        if (colonIdx > 0)
                        {
                            string key = value[..colonIdx].Trim();
                            string val = value[(colonIdx + 1)..].Trim();
                            if (!string.IsNullOrEmpty(key))
                            {
                                headers[key] = val;

                                if (key.Equals("Referer", StringComparison.OrdinalIgnoreCase))
                                {
                                    referer = val;
                                }
                                else if (key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
                                {
                                    cookie = val;
                                }
                                else if (key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                                {
                                    userAgent = val;
                                }
                                else if (key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                                {
                                    authorization = val;
                                }
                            }
                        }

                        break;
                    }

                case "-b":
                case "--cookie":
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        cookie = value.Trim();
                    }

                    break;

                case "-e":
                case "--referer":
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        string cleanedRef = value.Trim();
                        if (cleanedRef.EndsWith(";auto", StringComparison.OrdinalIgnoreCase))
                        {
                            cleanedRef = cleanedRef[..^5].Trim();
                        }

                        if (!string.IsNullOrEmpty(cleanedRef))
                        {
                            referer = cleanedRef;
                        }
                    }

                    break;

                case "-A":
                case "--user-agent":
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        userAgent = value.Trim();
                    }

                    break;

                case "-u":
                case "--user":
                    if (!string.IsNullOrEmpty(value))
                    {
                        string credentials = value.Contains(':') ? value : $"{value}:";
                        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials));
                        authorization = $"Basic {encoded}";
                    }

                    break;

                case "--url":
                    ExtractCleanUrlsFromFragment(value, urls, seenUrls, out _);
                    break;
            }
        }

        private static bool TrySplitLongOption(string token, out string optionName, out string optionValue)
        {
            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                int eq = token.IndexOf('=');
                if (eq > 2)
                {
                    optionName = token[..eq];
                    optionValue = token[(eq + 1)..];
                    return true;
                }
            }

            optionName = string.Empty;
            optionValue = string.Empty;
            return false;
        }

        private static string NormalizeCurlContinuations(string input)
        {
            // Join Unix backslash line continuations (\[optional spaces]\r?\n) and Windows cmd caret continuations (^[optional spaces]\r?\n)
            string result = Regex.Replace(input, @"[\\^][ \t]*\r?\n", " ");
            return result;
        }

        private static List<string> TokenizeCurl(string input, bool isCmdStyle)
        {
            var tokens = new List<string>();
            var current = new StringBuilder();
            bool inSingleQuote = false;
            bool inDoubleQuote = false;
            bool hasToken = false;

            for (int i = 0; i < input.Length; i++)
            {
                char ch = input[i];

                if (inSingleQuote)
                {
                    if (ch == '\'')
                    {
                        inSingleQuote = false;
                    }
                    else
                    {
                        current.Append(ch);
                    }

                    continue;
                }

                if (inDoubleQuote)
                {
                    if (ch == '\\' && i + 1 < input.Length)
                    {
                        char next = input[i + 1];
                        if (next is '"' or '\\' or '$' or '`')
                        {
                            current.Append(next);
                            i++;
                            continue;
                        }
                    }

                    if (isCmdStyle && ch == '^' && i + 1 < input.Length)
                    {
                        char next = input[i + 1];
                        if (next is '"' or '^' or '&' or '|' or '<' or '>' or '%')
                        {
                            current.Append(next);
                            i++;
                            continue;
                        }
                    }

                    if (ch == '"')
                    {
                        inDoubleQuote = false;
                    }
                    else
                    {
                        current.Append(ch);
                    }

                    continue;
                }

                // Outside quotes
                if (char.IsWhiteSpace(ch))
                {
                    if (hasToken)
                    {
                        tokens.Add(current.ToString());
                        current.Clear();
                        hasToken = false;
                    }

                    continue;
                }

                if (ch == '\'')
                {
                    inSingleQuote = true;
                    hasToken = true;
                    continue;
                }

                if (ch == '"')
                {
                    inDoubleQuote = true;
                    hasToken = true;
                    continue;
                }

                if (ch == '\\' && i + 1 < input.Length)
                {
                    current.Append(input[++i]);
                    hasToken = true;
                    continue;
                }

                if (isCmdStyle && ch == '^' && i + 1 < input.Length)
                {
                    char next = input[i + 1];
                    if (next is '^' or '&' or '|' or '<' or '>' or '%' or '"' or ' ')
                    {
                        current.Append(next);
                        i++;
                        hasToken = true;
                        continue;
                    }
                }

                current.Append(ch);
                hasToken = true;
            }

            if (hasToken)
            {
                tokens.Add(current.ToString());
            }

            return tokens;
        }

        private static ParsedInputResult ParseUrlInput(string trimmed, bool isZhCn)
        {
            var urls = new List<string>();
            var seenUrls = new HashSet<string>(StringComparer.Ordinal);
            int totalMatches = 0;

            ExtractCleanUrlsFromFragment(trimmed, urls, seenUrls, out totalMatches);

            if (urls.Count == 0)
            {
                return InvalidResult();
            }

            string primaryUrl = urls[0];
            List<string> mirrors = urls.Count > 1 ? urls.GetRange(1, urls.Count - 1) : [];

            bool hadDuplicates = totalMatches > urls.Count;
            bool wasCleaned;
            if (urls.Count == 1)
            {
                wasCleaned = !string.Equals(trimmed, primaryUrl, StringComparison.Ordinal) || hadDuplicates;
            }
            else
            {
                // Check if any token needed cleaning beyond simple whitespace/semicolon separation
                string[] rawParts = trimmed.Split(
                    [' ', '\t', '\r', '\n', ';'],
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                wasCleaned = hadDuplicates || rawParts.Length != urls.Count;
                if (!wasCleaned)
                {
                    for (int i = 0; i < urls.Count; i++)
                    {
                        if (!string.Equals(rawParts[i], urls[i], StringComparison.Ordinal))
                        {
                            wasCleaned = true;
                            break;
                        }
                    }
                }
            }

            string? notice = BuildUrlNotice(primaryUrl, mirrors.Count, wasCleaned, isZhCn);

            return new ParsedInputResult(
                IsValid: true,
                PrimaryUrl: primaryUrl,
                MirrorUrls: mirrors,
                Headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                Referer: null,
                Cookie: null,
                UserAgent: null,
                Authorization: null,
                WasCleaned: wasCleaned,
                IsCurlCommand: false,
                Notice: notice);
        }

        private static void ExtractCleanUrlsFromFragment(
            string fragment,
            List<string> urls,
            HashSet<string> seenUrls,
            out int totalValidMatches)
        {
            totalValidMatches = 0;
            if (string.IsNullOrWhiteSpace(fragment))
            {
                return;
            }

            MatchCollection matches = HttpUrlCandidateRegex.Matches(fragment);
            foreach (Match match in matches)
            {
                if (!match.Success)
                {
                    continue;
                }

                string cleaned = CleanUrlCandidate(match.Value);
                if (!IsValidHttpUrl(cleaned))
                {
                    continue;
                }

                totalValidMatches++;
                if (seenUrls.Add(cleaned))
                {
                    urls.Add(cleaned);
                }
            }
        }

        private static string CleanUrlCandidate(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return string.Empty;
            }

            string s = candidate.Trim();

            // Strip any leading wrapper characters just in case
            s = s.TrimStart('<', '"', '\'', '`', '(', '[');

            // Iteratively strip trailing junk punctuation while preserving balanced parentheses
            while (s.Length > 0)
            {
                char last = s[^1];
                if (last is '>' or '"' or '\'' or '`' or ']' or '[' or '.' or ',' or ';')
                {
                    s = s[..^1];
                    continue;
                }

                if (last == ')')
                {
                    int openCount = 0;
                    int closeCount = 0;
                    foreach (char c in s)
                    {
                        if (c == '(') openCount++;
                        else if (c == ')') closeCount++;
                    }

                    if (closeCount > openCount)
                    {
                        s = s[..^1];
                        continue;
                    }
                }

                break;
            }

            return s;
        }

        private static bool IsValidHttpUrl(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return false;
            }

            return Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri)
                   && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                   && !string.IsNullOrWhiteSpace(uri.Host);
        }

        private static string BuildCurlNotice(string primaryUrl, int mirrorCount, int headerCount, bool isZhCn)
        {
            if (isZhCn)
            {
                string mirrorPart = mirrorCount > 0 ? $"，附加 {mirrorCount} 个镜像源" : string.Empty;
                string headerPart = headerCount > 0 ? $"，提取了 {headerCount} 项请求头/认证信息" : string.Empty;
                return $"[cURL] 已解析命令：{primaryUrl}{mirrorPart}{headerPart}";
            }

            string enMirror = mirrorCount > 0 ? $", {mirrorCount} mirror(s)" : string.Empty;
            string enHeader = headerCount > 0 ? $", {headerCount} header/auth item(s)" : string.Empty;
            return $"[cURL] Parsed command: {primaryUrl}{enMirror}{enHeader}";
        }

        private static string? BuildUrlNotice(string primaryUrl, int mirrorCount, bool wasCleaned, bool isZhCn)
        {
            if (!wasCleaned && mirrorCount == 0)
            {
                return null;
            }

            if (isZhCn)
            {
                if (wasCleaned && mirrorCount > 0)
                {
                    return $"[链接清洗] 已自动清理并提取主链接与 {mirrorCount} 个镜像链接。";
                }

                if (wasCleaned)
                {
                    return $"[链接清洗] 已自动清理链接: {primaryUrl}";
                }

                return $"[多镜像] 已识别主链接与 {mirrorCount} 个备用镜像链接。";
            }

            if (wasCleaned && mirrorCount > 0)
            {
                return $"[URL Cleaned] Cleaned input and extracted primary URL + {mirrorCount} mirror(s).";
            }

            if (wasCleaned)
            {
                return $"[URL Cleaned] Cleaned URL: {primaryUrl}";
            }

            return $"[Mirrors] Detected primary URL + {mirrorCount} mirror URL(s).";
        }
    }
}
