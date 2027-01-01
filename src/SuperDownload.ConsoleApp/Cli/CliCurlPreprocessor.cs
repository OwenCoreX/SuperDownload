using System;
using System.Collections.Generic;

namespace SuperDownload.ConsoleApp.Cli
{
    /// <summary>
    /// Pre-processes raw CLI arguments to detect direct <c>curl</c> / <c>curl.exe</c> invocations
    /// and explicit <c>--</c> passthrough separators before <c>System.CommandLine</c> parses options.
    /// 在 <c>System.CommandLine</c> 解析选项之前预处理原始命令行参数，识别直接的 <c>curl</c> / <c>curl.exe</c>
    /// 透传调用以及显式 <c>--</c> 分隔符后的参数。
    /// </summary>
    internal static class CliCurlPreprocessor
    {
        public sealed record PreprocessResult(
            string[] CommandLineArgs,
            string? PassthroughCurlCommand,
            bool IsDirectCurlRootInvocation);

        /// <summary>
        /// Inspects <paramref name="args"/> and separates any <c>curl</c> passthrough payload
        /// so <c>curl</c> flags (e.g. <c>-H</c>, <c>-A</c>, <c>-X</c>) do not collide with SuperDownload CLI options.
        /// 检查 <paramref name="args"/> 并分离 <c>curl</c> 透传内容，避免 <c>curl</c> 参数与 SuperDownload 选项冲突。
        /// </summary>
        public static PreprocessResult Preprocess(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return new PreprocessResult(Array.Empty<string>(), null, false);
            }

            // Case 1: Direct curl invocation at root, e.g. `superdownload curl -H ... https://...`
            // or a single quoted argument `superdownload "curl -H ... https://..."`.
            if (IsCurlCommandToken(args[0]))
            {
                string rawCurl = args.Length == 1
                    ? args[0].Trim()
                    : JoinTokensPreservingCurlQuoting(args);
                return new PreprocessResult(Array.Empty<string>(), rawCurl, IsDirectCurlRootInvocation: true);
            }

            if (args.Length == 1 && StartsWithCurlCommand(args[0]))
            {
                return new PreprocessResult(Array.Empty<string>(), args[0].Trim(), IsDirectCurlRootInvocation: true);
            }

            // Case 2: Explicit `--` separator, e.g. `superdownload download -d ./out -- curl -H ... https://...`
            // or `superdownload -d ./out -- curl -H ... https://...`.
            int separatorIndex = Array.IndexOf(args, "--");
            if (separatorIndex >= 0 && separatorIndex < args.Length - 1)
            {
                string[] before = args[..separatorIndex];
                string[] after = args[(separatorIndex + 1)..];

                if (after.Length > 0 && (IsCurlCommandToken(after[0]) || (after.Length == 1 && StartsWithCurlCommand(after[0]))))
                {
                    string rawCurl = after.Length == 1
                        ? after[0].Trim()
                        : JoinTokensPreservingCurlQuoting(after);
                    return new PreprocessResult(before, rawCurl, IsDirectCurlRootInvocation: false);
                }
            }

            return new PreprocessResult(args, null, IsDirectCurlRootInvocation: false);
        }

        internal static bool IsCurlCommandToken(string? token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            string trimmed = token.Trim();
            return trimmed.Equals("curl", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Equals("curl.exe", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool StartsWithCurlCommand(string? input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            string trimmed = input.TrimStart();
            return StartsWithWord(trimmed, "curl") || StartsWithWord(trimmed, "curl.exe");
        }

        private static bool StartsWithWord(string input, string word)
        {
            return input.StartsWith(word, StringComparison.OrdinalIgnoreCase) &&
                   input.Length > word.Length &&
                   char.IsWhiteSpace(input[word.Length]);
        }

        /// <summary>
        /// Reconstructs a curl command string from pre-split argv tokens, re-quoting any token
        /// containing whitespace or quotes so <c>InputUrlParser</c>'s tokenizer preserves boundaries.
        /// 将已拆分的 argv 令牌重新拼接为 curl 命令字符串，对含空白或引号的参数补回引号以便 <c>InputUrlParser</c> 正确分词。
        /// </summary>
        internal static string JoinTokensPreservingCurlQuoting(IReadOnlyList<string> tokens)
        {
            var parts = new string[tokens.Count];
            for (int i = 0; i < tokens.Count; i++)
            {
                string token = tokens[i] ?? string.Empty;
                if (token.Length == 0 || ContainsWhitespace(token))
                {
                    parts[i] = "\"" + token.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
                }
                else
                {
                    parts[i] = token;
                }
            }

            return string.Join(' ', parts);
        }

        private static bool ContainsWhitespace(string value)
        {
            foreach (char ch in value)
            {
                if (char.IsWhiteSpace(ch))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
