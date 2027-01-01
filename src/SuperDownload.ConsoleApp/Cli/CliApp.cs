using System;
using System.Collections.Generic;
using System.CommandLine;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.Cli
{
    /// <summary>
    /// Entry point for <c>System.CommandLine</c>-based CLI parsing, validation, and command dispatch.
    /// 基于 <c>System.CommandLine</c> 的 CLI 解析、参数校验与命令分发入口。
    /// </summary>
    internal static class CliApp
    {
        public static async Task<int> RunAsync(
            string[] args,
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            CliRuntimeDependencies? deps = null,
            TextWriter? output = null,
            TextWriter? error = null,
            CancellationToken cancellationToken = default)
        {
            deps ??= new CliRuntimeDependencies();
            output ??= Console.Out;
            error ??= Console.Error;

            if (args == null || args.Length == 0)
            {
                error.WriteLine(strings.CliMissingDownloadUrlError);
                return AppExitCodes.InvalidInput;
            }

            // 1. Pre-process direct `curl` invocations or `-- curl ...` passthrough.
            CliCurlPreprocessor.PreprocessResult preprocessed = CliCurlPreprocessor.Preprocess(args);

            if (preprocessed.IsDirectCurlRootInvocation)
            {
                return await ExecuteDownloadFromRawInputAsync(
                    preprocessed.PassthroughCurlCommand!,
                    cliOptions: null,
                    settings,
                    strings,
                    deps,
                    output,
                    error);
            }

            // 2. Build RootCommand + Download + Subcommands.
            var rootOptions = new CliDownloadOptionSet(strings, inputRequired: false);
            var rootCommand = new RootCommand(strings.CliRootDescription);
            foreach (Option opt in rootCommand.Options)
            {
                if (opt is System.CommandLine.Help.HelpOption helpOption)
                {
                    helpOption.Description = strings.CliHelpOptionDescription;
                    if (helpOption.Action is System.CommandLine.Invocation.SynchronousCommandLineAction originalHelpAction &&
                        strings.IsZh)
                    {
                        helpOption.Action = new LocalizedHelpAction(originalHelpAction, strings.CliHelpDescriptionHeading);
                    }
                }
                else if (opt is System.CommandLine.VersionOption)
                {
                    opt.Description = strings.CliVersionOptionDescription;
                }
            }
            rootOptions.AttachTo(rootCommand);

            rootCommand.SetAction((parseResult, _) =>
                HandleDownloadCommandAsync(
                    parseResult,
                    rootOptions,
                    preprocessed.PassthroughCurlCommand,
                    settings,
                    strings,
                    deps,
                    output,
                    error));

            var downloadOptions = new CliDownloadOptionSet(strings, inputRequired: preprocessed.PassthroughCurlCommand == null);
            var downloadCommand = new Command("download", strings.CliDownloadDescription);
            downloadOptions.AttachTo(downloadCommand);
            downloadCommand.SetAction((parseResult, _) =>
                HandleDownloadCommandAsync(
                    parseResult,
                    downloadOptions,
                    preprocessed.PassthroughCurlCommand,
                    settings,
                    strings,
                    deps,
                    output,
                    error));

            rootCommand.Subcommands.Add(downloadCommand);
            rootCommand.Subcommands.Add(CliSubcommands.BuildResumeCommand(settings, strings, deps, output, error));
            rootCommand.Subcommands.Add(CliSubcommands.BuildConfigCommand(settings, strings, deps, output, error));
            rootCommand.Subcommands.Add(CliSubcommands.BuildHistoryCommand(strings, deps, output));
            rootCommand.Subcommands.Add(CliSubcommands.BuildUpdateCommand(settings, strings, deps, output, error));
            rootCommand.Subcommands.Add(CliSubcommands.BuildAboutCommand(settings, strings, deps, output));
            rootCommand.Subcommands.Add(CliCompletionGenerator.BuildCompletionCommand(strings, output, error));

            // 3. Parse and normalize System.CommandLine parse errors to AppExitCodes.InvalidInput (2).
            ParseResult parseResult = rootCommand.Parse(preprocessed.CommandLineArgs);
            var invocationConfig = new InvocationConfiguration
            {
                Output = output,
                Error = error
            };

            if (parseResult.Errors.Count > 0)
            {
                await parseResult.InvokeAsync(invocationConfig, cancellationToken);
                return AppExitCodes.InvalidInput;
            }

            return await parseResult.InvokeAsync(invocationConfig, cancellationToken);
        }

        private static async Task<int> HandleDownloadCommandAsync(
            ParseResult parseResult,
            CliDownloadOptionSet optionSet,
            string? passthroughCurlCommand,
            ConsoleAppSettings baseSettings,
            ConsoleStrings strings,
            CliRuntimeDependencies deps,
            TextWriter output,
            TextWriter error)
        {
            if (!optionSet.TryExtractValues(parseResult, strings, out CliDownloadOptionValues? cliOptions, out string? validationError))
            {
                error.WriteLine(validationError);
                return AppExitCodes.InvalidInput;
            }

            string? rawInput = !string.IsNullOrWhiteSpace(passthroughCurlCommand)
                ? passthroughCurlCommand
                : parseResult.GetValue(optionSet.InputArgument);

            if (string.IsNullOrWhiteSpace(rawInput))
            {
                error.WriteLine(strings.CliMissingDownloadUrlError);
                return AppExitCodes.InvalidInput;
            }

            return await ExecuteDownloadFromRawInputAsync(
                rawInput,
                cliOptions,
                baseSettings,
                strings,
                deps,
                output,
                error);
        }

        private static async Task<int> ExecuteDownloadFromRawInputAsync(
            string rawInput,
            CliDownloadOptionValues? cliOptions,
            ConsoleAppSettings baseSettings,
            ConsoleStrings strings,
            CliRuntimeDependencies deps,
            TextWriter output,
            TextWriter error)
        {
            string trimmed = rawInput.Trim();
            ParsedInputResult parsedInput = InputUrlParser.Parse(trimmed, strings.IsZhCn);

            string targetUrl;
            var mergedMirrors = new List<string>();
            ParsedInputResult? effectiveParsed = null;

            if (parsedInput.IsValid)
            {
                if (!string.IsNullOrWhiteSpace(parsedInput.Notice) && !(cliOptions?.Quiet ?? false))
                {
                    output.WriteLine(parsedInput.Notice);
                }

                targetUrl = parsedInput.PrimaryUrl;
                effectiveParsed = parsedInput;
                foreach (string mirror in parsedInput.MirrorUrls)
                {
                    if (!string.IsNullOrWhiteSpace(mirror) && !mergedMirrors.Contains(mirror, StringComparer.Ordinal))
                    {
                        mergedMirrors.Add(mirror);
                    }
                }
            }
            else if (Program.IsValidHttpUrl(trimmed))
            {
                targetUrl = trimmed;
            }
            else
            {
                error.WriteLine(strings.InvalidTaskInputNotice);
                return AppExitCodes.InvalidInput;
            }

            // Explicit --mirror options are appended/merged alongside any mirrors extracted from input.
            if (cliOptions != null)
            {
                foreach (string cliMirror in cliOptions.Mirrors)
                {
                    if (!mergedMirrors.Contains(cliMirror, StringComparer.Ordinal))
                    {
                        mergedMirrors.Add(cliMirror);
                    }
                }
            }

            ConsoleAppSettings effectiveSettings = CliDownloadOptionSet.MergeSettings(
                baseSettings,
                effectiveParsed,
                cliOptions);

            var request = new CliDownloadRequest(
                TargetUrl: targetUrl,
                EffectiveSettings: effectiveSettings,
                Mirrors: mergedMirrors,
                ExpectedHash: cliOptions?.ExpectedHash,
                OutputFileName: cliOptions?.OutputFileName,
                OverwriteExisting: cliOptions?.OverwriteExisting,
                Quiet: cliOptions?.Quiet ?? false);

            if (deps.DownloadExecutor != null)
            {
                return await deps.DownloadExecutor(request);
            }

            return await Program.ExecuteCliDownloadRequestAsync(request, strings);
        }

        private sealed class LocalizedHelpAction : System.CommandLine.Invocation.SynchronousCommandLineAction
        {
            private readonly System.CommandLine.Invocation.SynchronousCommandLineAction _inner;
            private readonly string _descriptionHeading;

            public LocalizedHelpAction(
                System.CommandLine.Invocation.SynchronousCommandLineAction inner,
                string descriptionHeading)
            {
                _inner = inner;
                _descriptionHeading = descriptionHeading;
            }

            public override int Invoke(ParseResult parseResult)
            {
                var buffer = new StringWriter();
                var originalOut = parseResult.InvocationConfiguration.Output;
                parseResult.InvocationConfiguration.Output = buffer;
                int result;
                try
                {
                    result = _inner.Invoke(parseResult);
                }
                finally
                {
                    parseResult.InvocationConfiguration.Output = originalOut;
                }

                string text = buffer.ToString();
                if (text.StartsWith("Description:", StringComparison.Ordinal))
                {
                    text = _descriptionHeading + text["Description:".Length..];
                }
                else
                {
                    text = text.Replace("\nDescription:", "\n" + _descriptionHeading, StringComparison.Ordinal);
                }

                originalOut.Write(text);
                return result;
            }
        }
    }
}
