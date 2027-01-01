using System;
using System.Collections.Generic;
using System.CommandLine;
using System.IO;
using System.Linq;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.Cli
{
    /// <summary>
    /// Normalized, validated CLI download options extracted from a <see cref="ParseResult"/>.
    /// 从 <see cref="ParseResult"/> 提取并校验后的规范化 CLI 下载选项。
    /// </summary>
    internal sealed record CliDownloadOptionValues(
        string? SaveDirectory,
        string? OutputFileName,
        bool? OverwriteExisting,
        string? ConflictMode,
        long? MaxBytesPerSecond,
        IReadOnlyList<string> Mirrors,
        ExpectedHashInfo? ExpectedHash,
        Dictionary<string, string> Headers,
        string? ProxySetting,
        string? UserAgent,
        string? Referer,
        string? Cookie,
        bool? AllowInsecureTls,
        bool Quiet);

    /// <summary>
    /// Holds the <see cref="System.CommandLine"/> option definitions attached to a download command.
    /// 保存挂载在下载命令上的 <see cref="System.CommandLine"/> 选项定义集合。
    /// </summary>
    internal sealed class CliDownloadOptionSet
    {
        public Argument<string?> InputArgument { get; }
        public Option<string?> DirOption { get; }
        public Option<string?> OutputOption { get; }
        public Option<bool> OverwriteOption { get; }
        public Option<string?> ConflictOption { get; }
        public Option<string?> LimitRateOption { get; }
        public Option<string[]> MirrorOption { get; }
        public Option<string?> HashOption { get; }
        public Option<string[]> HeaderOption { get; }
        public Option<string?> ProxyOption { get; }
        public Option<string?> UserAgentOption { get; }
        public Option<string?> RefererOption { get; }
        public Option<string?> CookieOption { get; }
        public Option<bool> InsecureOption { get; }
        public Option<bool> QuietOption { get; }

        public CliDownloadOptionSet(ConsoleStrings strings, bool inputRequired)
        {
            InputArgument = new Argument<string?>("input")
            {
                Description = strings.CliInputArgumentDescription,
                Arity = inputRequired ? ArgumentArity.ExactlyOne : ArgumentArity.ZeroOrOne
            };

            DirOption = new Option<string?>("--dir", "-d")
            {
                Description = strings.CliDirOptionDescription
            };

            OutputOption = new Option<string?>("--output", "-o")
            {
                Description = strings.CliOutputOptionDescription
            };

            OverwriteOption = new Option<bool>("--overwrite")
            {
                Description = strings.CliOverwriteOptionDescription
            };

            ConflictOption = new Option<string?>("--conflict")
            {
                Description = strings.CliConflictOptionDescription
            };
            ConflictOption.CompletionSources.Add("ask", "keep", "overwrite");

            LimitRateOption = new Option<string?>("--limit-rate")
            {
                Description = strings.CliLimitRateOptionDescription
            };
            LimitRateOption.CompletionSources.Add("500K", "1M", "10M", "50M", "100M", "0");

            MirrorOption = new Option<string[]>("--mirror", "-m")
            {
                Description = strings.CliMirrorOptionDescription,
                AllowMultipleArgumentsPerToken = false
            };

            HashOption = new Option<string?>("--hash")
            {
                Description = strings.CliHashOptionDescription
            };
            HashOption.CompletionSources.Add("sha256:", "sha512:", "md5:", "sha1:", "crc32:", "xxhash64:");

            HeaderOption = new Option<string[]>("--header", "-H")
            {
                Description = strings.CliHeaderOptionDescription,
                AllowMultipleArgumentsPerToken = false
            };

            ProxyOption = new Option<string?>("--proxy", "-x")
            {
                Description = strings.CliProxyOptionDescription
            };
            ProxyOption.CompletionSources.Add("system", "direct", "http://127.0.0.1:7890", "socks5://127.0.0.1:7890");

            UserAgentOption = new Option<string?>("--user-agent", "-A")
            {
                Description = strings.CliUserAgentOptionDescription
            };

            RefererOption = new Option<string?>("--referer", "-e")
            {
                Description = strings.CliRefererOptionDescription
            };

            CookieOption = new Option<string?>("--cookie", "-b")
            {
                Description = strings.CliCookieOptionDescription
            };

            InsecureOption = new Option<bool>("--insecure", "-k")
            {
                Description = strings.CliInsecureOptionDescription
            };

            QuietOption = new Option<bool>("--quiet", "-q")
            {
                Description = strings.CliQuietOptionDescription
            };
        }

        public void AttachTo(Command command)
        {
            command.Arguments.Add(InputArgument);
            command.Options.Add(DirOption);
            command.Options.Add(OutputOption);
            command.Options.Add(OverwriteOption);
            command.Options.Add(ConflictOption);
            command.Options.Add(LimitRateOption);
            command.Options.Add(MirrorOption);
            command.Options.Add(HashOption);
            command.Options.Add(HeaderOption);
            command.Options.Add(ProxyOption);
            command.Options.Add(UserAgentOption);
            command.Options.Add(RefererOption);
            command.Options.Add(CookieOption);
            command.Options.Add(InsecureOption);
            command.Options.Add(QuietOption);
        }

        /// <summary>
        /// Extracts and validates all download option values from <paramref name="parseResult"/>.
        /// Returns false with a localized error message when semantic validation fails.
        /// 从 <paramref name="parseResult"/> 提取并校验所有下载选项；若语义校验失败则返回 false 与本地化错误信息。
        /// </summary>
        public bool TryExtractValues(
            ParseResult parseResult,
            ConsoleStrings strings,
            out CliDownloadOptionValues? values,
            out string? errorMessage)
        {
            values = null;
            errorMessage = null;

            string? dir = parseResult.GetValue(DirOption);
            string? output = parseResult.GetValue(OutputOption);
            if (!string.IsNullOrWhiteSpace(output))
            {
                string trimmedOutput = output.Trim();
                if (trimmedOutput.Contains('/') || trimmedOutput.Contains('\\') || trimmedOutput is "." or "..")
                {
                    errorMessage = strings.CliInvalidOutputFileNameError(output);
                    return false;
                }

                output = trimmedOutput;
            }
            else
            {
                output = null;
            }

            bool overwriteFlag = parseResult.GetValue(OverwriteOption);
            string? conflictRaw = parseResult.GetValue(ConflictOption);
            string? normalizedConflict = null;
            bool? overwriteEffective = null;

            if (!string.IsNullOrWhiteSpace(conflictRaw))
            {
                string lower = conflictRaw.Trim().ToLowerInvariant();
                if (lower is not ("ask" or "keep" or "overwrite"))
                {
                    errorMessage = strings.CliInvalidConflictError(conflictRaw);
                    return false;
                }

                normalizedConflict = lower;
            }

            if (overwriteFlag)
            {
                if (normalizedConflict != null && !normalizedConflict.Equals("overwrite", StringComparison.Ordinal))
                {
                    errorMessage = strings.CliOverwriteConflictMismatchError(conflictRaw!);
                    return false;
                }

                normalizedConflict = "overwrite";
                overwriteEffective = true;
            }
            else if (normalizedConflict != null)
            {
                overwriteEffective = normalizedConflict.Equals("overwrite", StringComparison.Ordinal);
            }

            long? limitRateBps = null;
            string? limitRateRaw = parseResult.GetValue(LimitRateOption);
            if (!string.IsNullOrWhiteSpace(limitRateRaw))
            {
                if (!SpeedLimitParser.TryParse(limitRateRaw, out long parsedBps, out string? rateErr))
                {
                    errorMessage = strings.CliInvalidLimitRateError(limitRateRaw, rateErr ?? "invalid format");
                    return false;
                }

                limitRateBps = parsedBps;
            }

            ExpectedHashInfo? expectedHash = null;
            string? hashRaw = parseResult.GetValue(HashOption);
            if (!string.IsNullOrWhiteSpace(hashRaw))
            {
                expectedHash = ExpectedHashExtractor.TryParseUserInput(hashRaw);
                if (expectedHash == null)
                {
                    errorMessage = strings.CliInvalidHashError(hashRaw);
                    return false;
                }
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[]? rawHeaders = parseResult.GetValue(HeaderOption);
            if (rawHeaders != null)
            {
                foreach (string rawHeader in rawHeaders)
                {
                    int colonIndex = rawHeader.IndexOf(':');
                    if (colonIndex <= 0)
                    {
                        errorMessage = strings.CliInvalidHeaderError(rawHeader);
                        return false;
                    }

                    string name = rawHeader[..colonIndex].Trim();
                    string val = rawHeader[(colonIndex + 1)..].Trim();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        errorMessage = strings.CliInvalidHeaderError(rawHeader);
                        return false;
                    }

                    headers[name] = val;
                }
            }

            string? proxyRaw = parseResult.GetValue(ProxyOption);
            string? normalizedProxy = null;
            if (!string.IsNullOrWhiteSpace(proxyRaw))
            {
                string trimmedProxy = proxyRaw.Trim();
                if (trimmedProxy.Equals("system", StringComparison.OrdinalIgnoreCase) ||
                    trimmedProxy.Equals("direct", StringComparison.OrdinalIgnoreCase))
                {
                    normalizedProxy = trimmedProxy.ToLowerInvariant();
                }
                else if (Uri.TryCreate(trimmedProxy, UriKind.Absolute, out Uri? proxyUri) &&
                         (proxyUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
                          proxyUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                          proxyUri.Scheme.Equals("socks5", StringComparison.OrdinalIgnoreCase) ||
                          proxyUri.Scheme.Equals("socks5h", StringComparison.OrdinalIgnoreCase)))
                {
                    normalizedProxy = trimmedProxy;
                }
                else
                {
                    errorMessage = strings.CliInvalidProxyError(proxyRaw);
                    return false;
                }
            }

            var mirrors = new List<string>();
            string[]? rawMirrors = parseResult.GetValue(MirrorOption);
            if (rawMirrors != null)
            {
                foreach (string m in rawMirrors)
                {
                    if (!string.IsNullOrWhiteSpace(m) && !mirrors.Contains(m.Trim(), StringComparer.Ordinal))
                    {
                        mirrors.Add(m.Trim());
                    }
                }
            }

            bool insecureFlag = parseResult.GetValue(InsecureOption);
            bool quietFlag = parseResult.GetValue(QuietOption);

            values = new CliDownloadOptionValues(
                SaveDirectory: string.IsNullOrWhiteSpace(dir) ? null : dir.Trim(),
                OutputFileName: output,
                OverwriteExisting: overwriteEffective,
                ConflictMode: normalizedConflict,
                MaxBytesPerSecond: limitRateBps,
                Mirrors: mirrors,
                ExpectedHash: expectedHash,
                Headers: headers,
                ProxySetting: normalizedProxy,
                UserAgent: NullIfWhiteSpace(parseResult.GetValue(UserAgentOption)),
                Referer: NullIfWhiteSpace(parseResult.GetValue(RefererOption)),
                Cookie: NullIfWhiteSpace(parseResult.GetValue(CookieOption)),
                AllowInsecureTls: insecureFlag ? true : null,
                Quiet: quietFlag);

            return true;
        }

        /// <summary>
        /// Applies layered overrides in strict precedence order:
        /// 1. Config file defaults (<paramref name="baseSettings"/>)
        /// 2. Parsed <c>curl</c> / URL metadata (<paramref name="parsedInput"/>)
        /// 3. Explicit CLI options (<paramref name="cliOptions"/>)
        /// 按严格优先级叠加配置覆盖：显式 CLI 选项 > curl 解析结果 > 配置文件默认值。
        /// </summary>
        public static ConsoleAppSettings MergeSettings(
            ConsoleAppSettings baseSettings,
            ParsedInputResult? parsedInput,
            CliDownloadOptionValues? cliOptions)
        {
            ConsoleAppSettings effective = baseSettings.Clone();
            effective.Download ??= new DownloadSettings();
            effective.Download.CustomHeaders ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // Layer 2: curl / parsed input overrides
            if (parsedInput != null)
            {
                ApplyHeaderDictionary(effective.Download, parsedInput.Headers);

                if (!string.IsNullOrWhiteSpace(parsedInput.Referer))
                {
                    effective.Download.Referer = parsedInput.Referer;
                }

                if (!string.IsNullOrWhiteSpace(parsedInput.Cookie))
                {
                    effective.Download.Cookie = parsedInput.Cookie;
                }

                if (!string.IsNullOrWhiteSpace(parsedInput.UserAgent))
                {
                    effective.Download.UserAgent = parsedInput.UserAgent;
                }

                if (!string.IsNullOrWhiteSpace(parsedInput.Authorization))
                {
                    effective.Download.Authorization = parsedInput.Authorization;
                }
            }

            // Layer 3: explicit CLI options (highest precedence)
            if (cliOptions != null)
            {
                if (!string.IsNullOrWhiteSpace(cliOptions.SaveDirectory))
                {
                    effective.SaveDirectory = cliOptions.SaveDirectory;
                }

                if (!string.IsNullOrWhiteSpace(cliOptions.ConflictMode))
                {
                    effective.RedownloadConflict = cliOptions.ConflictMode;
                }

                if (cliOptions.MaxBytesPerSecond.HasValue)
                {
                    effective.Download.MaxBytesPerSecond = cliOptions.MaxBytesPerSecond.Value;
                }

                if (cliOptions.AllowInsecureTls.HasValue)
                {
                    effective.Download.AllowInsecureTls = cliOptions.AllowInsecureTls.Value;
                }

                if (!string.IsNullOrWhiteSpace(cliOptions.ProxySetting))
                {
                    if (cliOptions.ProxySetting.Equals("system", StringComparison.OrdinalIgnoreCase))
                    {
                        effective.Download.ProxyMode = "System";
                        effective.Download.ProxyUrl = null;
                    }
                    else if (cliOptions.ProxySetting.Equals("direct", StringComparison.OrdinalIgnoreCase))
                    {
                        effective.Download.ProxyMode = "Direct";
                        effective.Download.ProxyUrl = null;
                    }
                    else
                    {
                        effective.Download.ProxyMode = "Custom";
                        effective.Download.ProxyUrl = cliOptions.ProxySetting;
                    }
                }

                ApplyHeaderDictionary(effective.Download, cliOptions.Headers);

                if (!string.IsNullOrWhiteSpace(cliOptions.Referer))
                {
                    effective.Download.Referer = cliOptions.Referer;
                }

                if (!string.IsNullOrWhiteSpace(cliOptions.Cookie))
                {
                    effective.Download.Cookie = cliOptions.Cookie;
                }

                if (!string.IsNullOrWhiteSpace(cliOptions.UserAgent))
                {
                    effective.Download.UserAgent = cliOptions.UserAgent;
                }
            }

            return effective;
        }

        private static void ApplyHeaderDictionary(DownloadSettings download, IReadOnlyDictionary<string, string> headers)
        {
            download.CustomHeaders ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (KeyValuePair<string, string> kv in headers)
            {
                if (kv.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase))
                {
                    download.Referer = kv.Value;
                }
                else if (kv.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
                {
                    download.Cookie = kv.Value;
                }
                else if (kv.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                {
                    download.UserAgent = kv.Value;
                }
                else if (kv.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                {
                    download.Authorization = kv.Value;
                }
                else
                {
                    download.CustomHeaders[kv.Key] = kv.Value;
                }
            }
        }

        private static string? NullIfWhiteSpace(string? value)
            => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
