using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Persistence;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.ConsoleApp.Updates;
using SuperDownload.Core.Persistence;

namespace SuperDownload.ConsoleApp.Cli
{
    /// <summary>
    /// Builds and handles CLI subcommands: <c>resume</c>, <c>config</c>, <c>history</c>, <c>update</c>, and <c>about</c>.
    /// 构建并处理 CLI 子命令：<c>resume</c>、<c>config</c>、<c>history</c>、<c>update</c> 与 <c>about</c>。
    /// </summary>
    internal static class CliSubcommands
    {
        public static Command BuildResumeCommand(
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            CliRuntimeDependencies deps,
            TextWriter output,
            TextWriter error)
        {
            var resumeCmd = new Command("resume", strings.CliResumeDescription);

            var allOption = new Option<bool>("--all")
            {
                Description = strings.CliResumeAllOptionDescription
            };
            var targetArg = new Argument<string?>("target")
            {
                Description = strings.CliResumeTargetArgDescription,
                Arity = ArgumentArity.ZeroOrOne
            };
            targetArg.CompletionSources.Add(ctx =>
            {
                string saveDir = SaveDirectoryResolver.Resolve(settings.SaveDirectory);
                IReadOnlyList<IncompleteDownloadInfo> tasks = deps.IncompleteTasksScanner != null
                    ? deps.IncompleteTasksScanner(saveDir)
                    : DownloadCheckpointManager.ScanIncompleteTasks(saveDir);

                var candidates = new List<string>(tasks.Count * 2);
                for (int i = 0; i < tasks.Count; i++)
                {
                    candidates.Add((i + 1).ToString(CultureInfo.InvariantCulture));
                    if (!string.IsNullOrWhiteSpace(tasks[i].FileName))
                    {
                        candidates.Add(tasks[i].FileName);
                    }
                }

                string prefix = ctx.WordToComplete ?? string.Empty;
                return candidates
                    .Where(c => c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.Ordinal);
            });

            resumeCmd.Options.Add(allOption);
            resumeCmd.Arguments.Add(targetArg);

            var listCmd = new Command("list", strings.CliResumeListDescription);
            listCmd.SetAction((_, _) =>
            {
                int code = ExecuteResumeList(settings, strings, deps, output);
                return Task.FromResult(code);
            });
            resumeCmd.Subcommands.Add(listCmd);

            resumeCmd.SetAction(async (parseResult, _) =>
            {
                bool resumeAll = parseResult.GetValue(allOption);
                string? target = parseResult.GetValue(targetArg);

                if (!resumeAll && string.IsNullOrWhiteSpace(target))
                {
                    return ExecuteResumeList(settings, strings, deps, output);
                }

                string saveDir = SaveDirectoryResolver.Resolve(settings.SaveDirectory);
                IReadOnlyList<IncompleteDownloadInfo> tasks = deps.IncompleteTasksScanner != null
                    ? deps.IncompleteTasksScanner(saveDir)
                    : DownloadCheckpointManager.ScanIncompleteTasks(saveDir);

                if (tasks.Count == 0)
                {
                    output.WriteLine(strings.CliResumeNoTasksFound(saveDir));
                    return AppExitCodes.Success;
                }

                IReadOnlyList<IncompleteDownloadInfo> selected;
                if (resumeAll)
                {
                    selected = tasks;
                }
                else
                {
                    IncompleteDownloadInfo? match = MatchIncompleteTask(tasks, target!.Trim());
                    if (match == null)
                    {
                        error.WriteLine(strings.CliResumeTaskNotFound(target.Trim()));
                        return AppExitCodes.InvalidInput;
                    }

                    selected = [match];
                }

                if (deps.ResumeExecutor != null)
                {
                    return await deps.ResumeExecutor(selected, settings, strings);
                }

                return await Program.ExecuteBatchResumeCliAsync(selected, settings, strings);
            });

            return resumeCmd;
        }

        public static Command BuildConfigCommand(
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            CliRuntimeDependencies deps,
            TextWriter output,
            TextWriter error)
        {
            var configCmd = new Command("config", strings.CliConfigDescription);

            var pathCmd = new Command("path", strings.CliConfigPathDescription);
            pathCmd.SetAction((_, _) =>
            {
                string configPath = deps.ConfigPathProvider?.Invoke() ?? ConsoleSettingsManager.GetConfigFilePath();
                output.WriteLine(configPath);
                return Task.FromResult(AppExitCodes.Success);
            });

            var showCmd = new Command("show", strings.CliConfigShowDescription);
            showCmd.SetAction((_, _) =>
            {
                string configPath = deps.ConfigPathProvider?.Invoke() ?? ConsoleSettingsManager.GetConfigFilePath();
                output.WriteLine($"Config Path       : {configPath}");
                output.WriteLine($"Language          : {settings.Language}");
                output.WriteLine($"SaveDirectory     : {settings.SaveDirectory} ({SaveDirectoryResolver.Resolve(settings.SaveDirectory)})");
                output.WriteLine($"RedownloadConflict: {settings.RedownloadConflict}");
                output.WriteLine($"TelemetryMode     : {settings.TelemetryMode}");
                output.WriteLine($"UpdateChannel     : {settings.UpdateChannel}");
                output.WriteLine($"HashAlgorithms    : {string.Join(", ", settings.HashAlgorithms ?? [])}");
                output.WriteLine($"Strategy          : {settings.Download?.Strategy ?? "Auto"}");
                output.WriteLine($"ProxyMode         : {settings.Download?.ProxyMode ?? "System"}");
                if (!string.IsNullOrWhiteSpace(settings.Download?.ProxyUrl))
                {
                    output.WriteLine($"ProxyUrl          : {settings.Download.ProxyUrl}");
                }
                output.WriteLine($"MaxBytesPerSecond : {settings.Download?.MaxBytesPerSecond ?? 0}");
                return Task.FromResult(AppExitCodes.Success);
            });

            var validateCmd = new Command("validate", strings.CliConfigValidateDescription);
            validateCmd.SetAction((_, _) =>
            {
                string configPath = deps.ConfigPathProvider?.Invoke() ?? ConsoleSettingsManager.GetConfigFilePath();
                int code = ExecuteConfigValidate(configPath, strings, output, error);
                return Task.FromResult(code);
            });

            var editCmd = new Command("edit", strings.CliConfigEditDescription);
            editCmd.SetAction((_, _) =>
            {
                string configPath = deps.ConfigPathProvider?.Invoke() ?? ConsoleSettingsManager.GetConfigFilePath();
                if (!File.Exists(configPath))
                {
                    ConsoleSettingsManager.LoadOrCreate(Path.GetDirectoryName(Path.GetDirectoryName(configPath)));
                }

                var (success, exitCode, launchError) = deps.ConfigEditorLauncher != null
                    ? deps.ConfigEditorLauncher(configPath, strings)
                    : CliConfigEditor.OpenInEditor(configPath, strings);

                if (!success)
                {
                    error.WriteLine(launchError ?? strings.CliConfigNoEditorFound);
                    return Task.FromResult(exitCode);
                }

                return Task.FromResult(AppExitCodes.Success);
            });

            configCmd.Subcommands.Add(pathCmd);
            configCmd.Subcommands.Add(showCmd);
            configCmd.Subcommands.Add(validateCmd);
            configCmd.Subcommands.Add(editCmd);

            // Default `superdownload config` prints path.
            configCmd.SetAction((_, _) =>
            {
                string configPath = deps.ConfigPathProvider?.Invoke() ?? ConsoleSettingsManager.GetConfigFilePath();
                output.WriteLine(configPath);
                return Task.FromResult(AppExitCodes.Success);
            });

            return configCmd;
        }

        public static Command BuildHistoryCommand(
            ConsoleStrings strings,
            CliRuntimeDependencies deps,
            TextWriter output)
        {
            var historyCmd = new Command("history", strings.CliHistoryDescription);

            var limitOption = new Option<int>("--limit", "-n")
            {
                Description = strings.CliHistoryLimitOptionDescription,
                DefaultValueFactory = _ => 20
            };

            var listCmd = new Command("list", strings.CliHistoryListDescription);
            listCmd.Options.Add(limitOption);
            listCmd.SetAction((parseResult, _) =>
            {
                int limit = Math.Max(1, parseResult.GetValue(limitOption));
                ExecuteHistoryList(limit, strings, deps, output);
                return Task.FromResult(AppExitCodes.Success);
            });

            var clearCmd = new Command("clear", strings.CliHistoryClearDescription);
            clearCmd.SetAction((_, _) =>
            {
                if (deps.HistoryClearer != null)
                {
                    deps.HistoryClearer();
                }
                else
                {
                    DownloadHistoryStore.Clear();
                }

                output.WriteLine(strings.CliHistoryCleared);
                return Task.FromResult(AppExitCodes.Success);
            });

            historyCmd.Options.Add(limitOption);
            historyCmd.Subcommands.Add(listCmd);
            historyCmd.Subcommands.Add(clearCmd);

            historyCmd.SetAction((parseResult, _) =>
            {
                int limit = Math.Max(1, parseResult.GetValue(limitOption));
                ExecuteHistoryList(limit, strings, deps, output);
                return Task.FromResult(AppExitCodes.Success);
            });

            return historyCmd;
        }

        public static Command BuildUpdateCommand(
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            CliRuntimeDependencies deps,
            TextWriter output,
            TextWriter error)
        {
            var updateCmd = new Command("update", strings.CliUpdateDescription);
            var channelOption = new Option<string?>("--channel", "-c")
            {
                Description = strings.CliUpdateChannelOptionDescription
            };
            channelOption.CompletionSources.Add("stable", "prerelease");
            updateCmd.Options.Add(channelOption);

            updateCmd.SetAction(async (parseResult, ct) =>
            {
                string? channelRaw = parseResult.GetValue(channelOption);
                ConsoleAppSettings effectiveSettings = settings.Clone();
                if (!string.IsNullOrWhiteSpace(channelRaw))
                {
                    string normalized = channelRaw.Trim().ToLowerInvariant();
                    if (normalized is not ("stable" or "prerelease"))
                    {
                        error.WriteLine(strings.CliInvalidUpdateChannelError(channelRaw));
                        return AppExitCodes.InvalidInput;
                    }

                    effectiveSettings.UpdateChannel = normalized;
                }

                UpdateCheckResult result;
                if (deps.UpdateChecker != null)
                {
                    result = await deps.UpdateChecker(effectiveSettings, effectiveSettings.UpdateChannel);
                }
                else
                {
                    var checker = new GitHubUpdateChecker();
                    result = await checker.CheckAsync(effectiveSettings, forceRefresh: true, cancellationToken: ct);
                }

                output.WriteLine($"Current Version : {result.CurrentDisplayVersion}");
                output.WriteLine($"Channel         : {result.Channel}");

                switch (result.Status)
                {
                    case UpdateCheckStatus.UpdateAvailable:
                        output.WriteLine($"Latest Version  : {result.LatestVersion} ({strings.CliUpdateAvailableLabel})");
                        if (!string.IsNullOrWhiteSpace(result.MatchedAsset?.DownloadUrl))
                        {
                            output.WriteLine($"Download URL    : {result.MatchedAsset.DownloadUrl}");
                        }
                        if (!string.IsNullOrWhiteSpace(result.Release?.HtmlUrl))
                        {
                            output.WriteLine($"Release Page    : {result.Release.HtmlUrl}");
                        }
                        return AppExitCodes.Success;

                    case UpdateCheckStatus.UpToDate:
                        output.WriteLine($"Latest Version  : {result.LatestVersion?.ToString() ?? result.CurrentDisplayVersion} ({strings.CliUpToDateLabel})");
                        return AppExitCodes.Success;

                    default:
                        error.WriteLine(strings.CliUpdateCheckFailed(result.ErrorMessage ?? result.Status.ToString()));
                        return AppExitCodes.GeneralFailure;
                }
            });

            return updateCmd;
        }

        public static Command BuildAboutCommand(
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            CliRuntimeDependencies deps,
            TextWriter output)
        {
            var aboutCmd = new Command("about", strings.CliAboutDescription);
            aboutCmd.SetAction((_, _) =>
            {
                string saveDir = SaveDirectoryResolver.Resolve(settings.SaveDirectory);
                AboutInfoSnapshot info = deps.AboutCollector != null
                    ? deps.AboutCollector(saveDir)
                    : AboutInfoProvider.Collect(saveDir);

                string cpuText = info.Hardware.CpuNames.Count > 0 ? string.Join(", ", info.Hardware.CpuNames) : "Unknown";
                string memText = info.Hardware.Memory.FormatDisplay("Unknown");

                output.WriteLine($"{info.ProjectName} v{info.Version}");
                output.WriteLine($"Engine      : SwarmShift™ ({info.DeploymentMode})");
                output.WriteLine($"Runtime     : {info.DotNetDescription}");
                output.WriteLine($"OS / Arch   : {info.OsDescription} ({info.Architecture})");
                output.WriteLine($"CPU / RAM   : {cpuText} ({Environment.ProcessorCount} cores) / {memText}");
                output.WriteLine($"Terminal    : {info.Terminal.TerminalName} (VT={info.Terminal.IsVtEnabled}, Color={info.Terminal.ColorLevel}, Mouse={info.Terminal.MouseInput})");
                output.WriteLine($"Config Dir  : {info.ConfigDirectory}");
                output.WriteLine($"Logs Dir    : {info.LogsDirectory}");
                output.WriteLine($"Download Dir: {info.DownloadDirectory}");
                return Task.FromResult(AppExitCodes.Success);
            });

            return aboutCmd;
        }

        private static int ExecuteResumeList(
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            CliRuntimeDependencies deps,
            TextWriter output)
        {
            string saveDir = SaveDirectoryResolver.Resolve(settings.SaveDirectory);
            IReadOnlyList<IncompleteDownloadInfo> tasks = deps.IncompleteTasksScanner != null
                ? deps.IncompleteTasksScanner(saveDir)
                : DownloadCheckpointManager.ScanIncompleteTasks(saveDir);

            if (tasks.Count == 0)
            {
                output.WriteLine(strings.CliResumeNoTasksFound(saveDir));
                return AppExitCodes.Success;
            }

            for (int i = 0; i < tasks.Count; i++)
            {
                IncompleteDownloadInfo task = tasks[i];
                string pct = task.TotalBytes > 0
                    ? $"{(task.DownloadedBytes * 100.0 / task.TotalBytes):F1}%"
                    : $"{task.DownloadedBytes} B";
                string status = task.IsIntegrityValid ? strings.CliStatusOk : strings.CliStatusTampered;
                output.WriteLine($"[{i + 1}] {task.FileName} ({pct}, {status})");
            }

            return AppExitCodes.Success;
        }

        private static IncompleteDownloadInfo? MatchIncompleteTask(
            IReadOnlyList<IncompleteDownloadInfo> tasks,
            string target)
        {
            if (int.TryParse(target, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
            {
                if (index >= 1 && index <= tasks.Count)
                {
                    return tasks[index - 1];
                }

                return null;
            }

            return tasks.FirstOrDefault(t =>
                t.FileName.Equals(target, StringComparison.OrdinalIgnoreCase) ||
                t.FileName.Contains(target, StringComparison.OrdinalIgnoreCase));
        }

        private static int ExecuteConfigValidate(
            string configPath,
            ConsoleStrings strings,
            TextWriter output,
            TextWriter error)
        {
            if (!File.Exists(configPath))
            {
                error.WriteLine($"{strings.CliConfigValidationFailed(configPath)} ({strings.CliConfigFileNotFoundReason})");
                return AppExitCodes.InvalidInput;
            }

            try
            {
                string jsonc = File.ReadAllText(configPath);
                var docOptions = new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                };
                using JsonDocument _ = JsonDocument.Parse(jsonc, docOptions);

                var serializerOptions = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                };
                ConsoleAppSettings? parsed = JsonSerializer.Deserialize<ConsoleAppSettings>(jsonc, serializerOptions);
                if (parsed == null)
                {
                    error.WriteLine($"{strings.CliConfigValidationFailed(configPath)} ({strings.CliConfigEmptyJsonReason})");
                    return AppExitCodes.InvalidInput;
                }

                output.WriteLine(strings.CliConfigValidNotice(configPath));
                return AppExitCodes.Success;
            }
            catch (Exception ex)
            {
                error.WriteLine($"{strings.CliConfigValidationFailed(configPath)}: {ex.Message}");
                return AppExitCodes.InvalidInput;
            }
        }

        private static void ExecuteHistoryList(
            int limit,
            ConsoleStrings strings,
            CliRuntimeDependencies deps,
            TextWriter output)
        {
            IReadOnlyList<DownloadHistoryEntry> entries = deps.HistoryLoader != null
                ? deps.HistoryLoader()
                : DownloadHistoryStore.LoadAll();

            if (entries.Count == 0)
            {
                output.WriteLine(strings.CliHistoryEmpty);
                return;
            }

            foreach (DownloadHistoryEntry entry in entries.Take(limit))
            {
                string status = entry.IsSuccess ? strings.CliStatusOk : strings.CliStatusFail;
                string time = entry.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                output.WriteLine($"[{time}] [{status}] {entry.FileName} ({entry.TotalBytes} B)");
            }
        }
    }
}
