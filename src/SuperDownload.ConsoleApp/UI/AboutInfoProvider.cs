using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Logging;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Represents a single external NuGet package dependency parsed from <c>.deps.json</c>.
    /// 表示从 <c>.deps.json</c> 解析出的单个外部 NuGet 依赖包。
    /// </summary>
    public sealed record PackageDependencyInfo(string Name, string Version, bool IsDirect);

    /// <summary>
    /// Snapshot of all metadata displayed on the ConsoleApp About &amp; Diagnostics screen.
    /// ConsoleApp「关于与环境体检」页面展示的全部元数据快照。
    /// </summary>
    public sealed record AboutInfoSnapshot(
        string ProjectName,
        string Version,
        string Copyright,
        string DotNetDescription,
        string OsDescription,
        string Architecture,
        string DeploymentMode,
        HardwareInfoSnapshot Hardware,
        TerminalCapabilitiesSnapshot Terminal,
        string ConfigDirectory,
        string LogsDirectory,
        string DownloadDirectory,
        IReadOnlyList<PackageDependencyInfo> DirectDependencies,
        IReadOnlyList<PackageDependencyInfo> TransitiveDependencies,
        bool DepsManifestFound);

    /// <summary>
    /// Collects identity, runtime environment, hardware specs, local directory paths, and NuGet dependencies strictly within ConsoleApp.
    /// 仅在 ConsoleApp 内部收集项目信息、运行环境、硬件配置、关键目录与 NuGet 依赖，保持 Core 完全解耦。
    /// </summary>
    public static class AboutInfoProvider
    {
        public const string ProjectName = "SuperDownload.ConsoleApp";
        public const string RepositoryUrl = "https://github.com/OwenCoreX/SuperDownload";
        public const string IssuesUrl = "https://github.com/OwenCoreX/SuperDownload/issues";
        public static string CopyrightText => ConsoleAppConfigurationData.CopyrightInfo;

        /// <summary>
        /// Builds a fresh <see cref="AboutInfoSnapshot"/> for the current running application instance.
        /// 为当前运行实例构建 <see cref="AboutInfoSnapshot"/>。
        /// </summary>
        public static AboutInfoSnapshot Collect(string downloadDirectory)
        {
            Assembly assembly = typeof(AboutInfoProvider).Assembly;
            string version = ResolveDisplayVersion();
            string deploymentMode = ResolveDeploymentMode(assembly);

            string configFilePath = ConsoleSettingsManager.GetConfigFilePath();
            string configDir = Path.GetDirectoryName(configFilePath)
                ?? Path.Combine(AppContext.BaseDirectory, ConsoleSettingsManager.ConfigDirectoryName);
            string logsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, DownloadFileLogger.LogsDirectoryName));
            string resolvedDownloadDir = string.IsNullOrWhiteSpace(downloadDirectory)
                ? SaveDirectoryResolver.Resolve(SaveDirectoryResolver.DefaultKeyword)
                : Path.GetFullPath(downloadDirectory);

            (List<PackageDependencyInfo> direct, List<PackageDependencyInfo> transitive, bool found) =
                ReadDependenciesFromDepsJson(assembly);

            HardwareInfoSnapshot hardware = HardwareInfoProvider.Collect();
            TerminalCapabilitiesSnapshot terminal = TerminalCapabilitiesProvider.Collect();

            return new AboutInfoSnapshot(
                ProjectName: ProjectName,
                Version: version,
                Copyright: CopyrightText,
                DotNetDescription: RuntimeInformation.FrameworkDescription,
                OsDescription: RuntimeInformation.OSDescription.Trim(),
                Architecture: RuntimeInformation.OSArchitecture.ToString(),
                DeploymentMode: deploymentMode,
                Hardware: hardware,
                Terminal: terminal,
                ConfigDirectory: Path.GetFullPath(configDir),
                LogsDirectory: logsDir,
                DownloadDirectory: resolvedDownloadDir,
                DirectDependencies: direct,
                TransitiveDependencies: transitive,
                DepsManifestFound: found);
        }

        /// <summary>
        /// Formats a clean, Markdown-friendly diagnostic report suitable for pasting into GitHub Issues.
        /// 格式化为适合直接粘贴到 GitHub Issue 的 Markdown 环境体检报告。
        /// </summary>
        public static string FormatDiagnosticReport(AboutInfoSnapshot info, ConsoleStrings strings, bool includeTransitive)
        {
            ArgumentNullException.ThrowIfNull(info);
            ArgumentNullException.ThrowIfNull(strings);

            var sb = new StringBuilder(1024);
            sb.AppendLine($"### {info.ProjectName} ({info.Version})");
            sb.AppendLine($"- **{strings.AboutLabelProject}**: {info.ProjectName} - {strings.AboutTagline}");
            sb.AppendLine($"- **{strings.AboutLabelEngine}**: {strings.AboutEngineDescription}");
            sb.AppendLine($"- **{strings.AboutLabelVersion}**: `{info.Version}`");
            string copyrightSingleLine = string.Join(
                ' ',
                info.Copyright
                    .Replace("\r\n", "\n")
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            sb.AppendLine($"- **{strings.AboutLabelAuthor}**: {copyrightSingleLine}");
            sb.AppendLine();
            sb.AppendLine($"#### {strings.AboutSectionRuntime}");
            sb.AppendLine($"- **{strings.AboutLabelDotNet}**: {info.DotNetDescription}");
            sb.AppendLine($"- **{strings.AboutLabelOs}**: {info.OsDescription} ({info.Architecture})");
            sb.AppendLine($"- **{strings.AboutLabelDeployment}**: {info.DeploymentMode}");
            sb.AppendLine();
            sb.AppendLine($"#### {strings.AboutSectionHardware}");
            AppendMultiValueMarkdown(sb, strings.AboutLabelCpu, info.Hardware.CpuNames, strings.AboutHardwareUnknown);
            sb.AppendLine($"- **{strings.AboutLabelMemory}**: {info.Hardware.Memory.FormatDisplay(strings.AboutHardwareUnknown)}");
            AppendMultiValueMarkdown(sb, strings.AboutLabelGpu, info.Hardware.GpuDevices.Select(d => d.Name).ToList(), strings.AboutHardwareUnknown);
            AppendMultiValueMarkdown(sb, strings.AboutLabelNic, info.Hardware.NicDevices.Select(d => d.Name).ToList(), strings.AboutHardwareUnknown);
            sb.AppendLine();
            sb.AppendLine($"#### {strings.AboutSectionTerminal}");
            sb.AppendLine($"- **{strings.AboutLabelTerminal}**: {FormatTerminalSummary(info.Terminal, strings)}");
            sb.AppendLine($"- **{strings.AboutLabelColor}**: {FormatColorSummary(info.Terminal, strings)}");
            IReadOnlyList<TerminalCapabilityBadge> badges = BuildCapabilityBadges(info.Terminal, strings);
            sb.AppendLine($"- **{strings.AboutLabelFeatures}**: {string.Join(", ", badges.Select(b => $"{b.Icon} {b.Label}"))}");
            foreach (TerminalCapabilityBadge badge in badges)
            {
                if (badge.Support != TerminalCapabilitySupport.Supported && !string.IsNullOrWhiteSpace(badge.Reason))
                {
                    sb.AppendLine($"  - {badge.Icon} {badge.Label}: {badge.Reason}");
                }
            }
            sb.AppendLine();
            sb.AppendLine($"#### {strings.AboutSectionDirectories}");
            sb.AppendLine($"- **{strings.AboutLabelConfigDir}**: `{info.ConfigDirectory}`");
            sb.AppendLine($"- **{strings.AboutLabelLogsDir}**: `{info.LogsDirectory}`");
            sb.AppendLine($"- **{strings.AboutLabelDownloadDir}**: `{info.DownloadDirectory}`");
            sb.AppendLine();
            sb.AppendLine($"#### {strings.AboutSectionOpenSource}");
            sb.AppendLine($"- **{strings.AboutLabelRepo}**: {RepositoryUrl}");
            sb.AppendLine($"- **Issues**: {IssuesUrl}");
            sb.AppendLine();
            sb.AppendLine($"#### {strings.AboutSectionDependencies}");

            if (!info.DepsManifestFound)
            {
                sb.AppendLine($"- {strings.AboutDepsUnavailable}");
            }
            else
            {
                foreach (PackageDependencyInfo dep in info.DirectDependencies)
                {
                    sb.AppendLine($"- `{dep.Name}` {dep.Version}");
                }

                if (includeTransitive)
                {
                    foreach (PackageDependencyInfo dep in info.TransitiveDependencies)
                    {
                        sb.AppendLine($"- `{dep.Name}` {dep.Version} {strings.AboutDepsTransitiveTag}");
                    }
                }
            }

            return sb.ToString().TrimEnd();
        }

        internal static string FormatTerminalSummary(
            TerminalCapabilitiesSnapshot terminal,
            ConsoleStrings strings,
            int? liveWidth = null,
            int? liveHeight = null)
        {
            string baseName = !string.IsNullOrWhiteSpace(terminal.TerminalName)
                ? terminal.TerminalName
                : (terminal.IsInteractive ? strings.AboutHardwareUnknown : strings.AboutTerminalRedirected);

            var tags = new List<string>(3);
            if (terminal.IsInsideTmux) tags.Add("[tmux]");
            if (terminal.IsInsideScreen) tags.Add("[screen]");
            if (terminal.IsSshSession) tags.Add("[SSH]");

            int w = liveWidth is > 0 ? liveWidth.Value : terminal.WindowWidth;
            int h = liveHeight is > 0 ? liveHeight.Value : terminal.WindowHeight;

            var meta = new List<string>(2);
            if (terminal.IsInteractive && w > 0 && h > 0)
            {
                meta.Add($"{w}×{h}");
            }
            else if (!terminal.IsInteractive && !string.Equals(baseName, strings.AboutTerminalRedirected, StringComparison.Ordinal))
            {
                meta.Add(strings.AboutTerminalRedirected);
            }

            if (!string.IsNullOrWhiteSpace(terminal.OutputEncodingName))
            {
                meta.Add(terminal.OutputEncodingName);
            }

            var sb = new StringBuilder(baseName);
            if (tags.Count > 0)
            {
                sb.Append(' ');
                sb.Append(string.Join(' ', tags));
            }

            if (meta.Count > 0)
            {
                sb.Append(" (");
                sb.Append(string.Join(", ", meta));
                sb.Append(')');
            }

            return sb.ToString();
        }

        internal static string FormatColorSummary(TerminalCapabilitiesSnapshot terminal, ConsoleStrings strings)
        {
            string colorText = terminal.ColorLevel switch
            {
                TerminalColorLevel.TrueColor24Bit => strings.AboutTerminalColorTrueColor,
                TerminalColorLevel.Palette256 => strings.AboutTerminalColor256,
                TerminalColorLevel.Ansi16 => terminal.IsVtEnabled ? strings.AboutTerminalColor16Ansi : strings.AboutTerminalColor16Legacy,
                _ => strings.AboutTerminalColorNone
            };

            if (terminal.NoColorRequested)
            {
                colorText += " (NO_COLOR)";
            }

            return colorText;
        }

        internal readonly record struct TerminalCapabilityBadge(
            string Icon,
            string Label,
            TerminalCapabilitySupport Support,
            string? Reason);

        internal static IReadOnlyList<TerminalCapabilityBadge> BuildCapabilityBadges(
            TerminalCapabilitiesSnapshot terminal,
            ConsoleStrings strings)
        {
            var items = new List<TerminalCapabilityBadge>(6);
            bool isDumbTerm = string.Equals(terminal.TermEnv, "dumb", StringComparison.OrdinalIgnoreCase);

            void Add(string label, TerminalCapabilitySupport support, string? reason = null)
            {
                string icon = support switch
                {
                    TerminalCapabilitySupport.Supported => "✓",
                    TerminalCapabilitySupport.Limited => "~",
                    _ => "✗"
                };
                items.Add(new TerminalCapabilityBadge(icon, label, support, support == TerminalCapabilitySupport.Supported ? null : reason));
            }

            TerminalCapabilitySupport ansiSupport = terminal.IsVtEnabled
                ? TerminalCapabilitySupport.Supported
                : TerminalCapabilitySupport.Unsupported;
            string? ansiReason = ansiSupport == TerminalCapabilitySupport.Supported
                ? null
                : (!terminal.IsInteractive
                    ? strings.AboutCapReasonRedirected
                    : (isDumbTerm ? strings.AboutCapReasonDumbTerm : strings.AboutCapReasonVtUnavailable));
            Add(strings.AboutTerminalCapAnsiVt, ansiSupport, ansiReason);

            string? altScreenReason = terminal.AlternateScreen == TerminalCapabilitySupport.Supported
                ? null
                : (!terminal.IsInteractive
                    ? strings.AboutCapReasonRedirected
                    : (isDumbTerm ? strings.AboutCapReasonDumbTerm : strings.AboutCapReasonRequiresVt));
            Add(strings.AboutTerminalCapAltScreen, terminal.AlternateScreen, altScreenReason);

            string? taskbarReason = terminal.TaskbarProgress switch
            {
                TerminalCapabilitySupport.Supported => null,
                TerminalCapabilitySupport.Limited => strings.AboutCapReasonTaskbarLimited,
                _ => terminal.TaskbarProgressOptedOut
                    ? strings.AboutCapReasonTaskbarOptOut
                    : (!terminal.IsInteractive
                        ? strings.AboutCapReasonRedirected
                        : (!terminal.IsVtEnabled
                            ? strings.AboutCapReasonRequiresVt
                            : (!terminal.IsTaskbarProgressEnabled
                                ? strings.AboutCapReasonTaskbarDisabledByConfig
                                : strings.AboutCapReasonTaskbarLimited)))
            };
            Add(
                terminal.TaskbarProgressOptedOut ? strings.AboutTerminalCapTaskbarDisabled : strings.AboutTerminalCapTaskbarProgress,
                terminal.TaskbarProgress,
                taskbarReason);

            string? mouseReason = terminal.MouseInput == TerminalCapabilitySupport.Supported
                ? null
                : (terminal.IsInputRedirected || !terminal.IsInteractive
                    ? strings.AboutCapReasonMouseRedirected
                    : strings.AboutCapReasonMouseNonWindows);
            Add(strings.AboutTerminalCapMouse, terminal.MouseInput, mouseReason);

            TerminalCapabilitySupport unicodeSupport = terminal.IsUtf8Output
                ? TerminalCapabilitySupport.Supported
                : TerminalCapabilitySupport.Unsupported;
            string? unicodeReason = unicodeSupport == TerminalCapabilitySupport.Supported
                ? null
                : strings.AboutCapReasonNonUtf8(string.IsNullOrWhiteSpace(terminal.OutputEncodingName) ? strings.AboutHardwareUnknown : terminal.OutputEncodingName);
            Add(strings.AboutTerminalCapUnicode, unicodeSupport, unicodeReason);

            string? clipboardReason = terminal.Clipboard == TerminalCapabilitySupport.Supported
                ? null
                : strings.AboutCapReasonClipboardNonWindows;
            Add(strings.AboutTerminalCapClipboard, terminal.Clipboard, clipboardReason);

            return items;
        }

        private static void AppendMultiValueMarkdown(
            StringBuilder sb,
            string label,
            IReadOnlyList<string> values,
            string unknownText)
        {
            if (values.Count == 0)
            {
                sb.AppendLine($"- **{label}**: {unknownText}");
                return;
            }

            if (values.Count == 1)
            {
                sb.AppendLine($"- **{label}**: {values[0]}");
                return;
            }

            sb.AppendLine($"- **{label}**:");
            foreach (string value in values)
            {
                sb.AppendLine($"  - {value}");
            }
        }

        private static string ResolveDisplayVersion()
        {
            string? raw = !string.IsNullOrWhiteSpace(ConsoleAppConfigurationData.Version)
                ? ConsoleAppConfigurationData.Version.Trim()
                : ConsoleAppConfigurationData.VersionNumber?.Trim();

            if (string.IsNullOrWhiteSpace(raw))
            {
                return "v0.0.0";
            }

            return raw.StartsWith('v') || raw.StartsWith('V') ? raw : $"v{raw}";
        }

        private static string ResolveDeploymentMode(Assembly assembly)
        {
            bool isSingleFile = string.IsNullOrEmpty(assembly.Location);
            string kind = isSingleFile ? "Single-file" : "Unpackaged";
            string rid = RuntimeInformation.RuntimeIdentifier;

            string? runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
            bool isSelfContained = !string.IsNullOrEmpty(runtimeDir) &&
                                   string.Equals(
                                       Path.GetFullPath(runtimeDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                                       Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                                       StringComparison.OrdinalIgnoreCase);

            string hostingModel = isSelfContained ? "Self-contained" : "Framework-dependent";
            return $"{kind} ({rid}, {hostingModel})";
        }

        private static (List<PackageDependencyInfo> Direct, List<PackageDependencyInfo> Transitive, bool Found)
            ReadDependenciesFromDepsJson(Assembly assembly)
        {
            var direct = new List<PackageDependencyInfo>();
            var transitive = new List<PackageDependencyInfo>();

            string? depsPath = FindDepsJsonPath(assembly);
            if (string.IsNullOrEmpty(depsPath) || !File.Exists(depsPath))
            {
                return (direct, transitive, false);
            }

            try
            {
                using FileStream stream = File.OpenRead(depsPath);
                using JsonDocument doc = JsonDocument.Parse(stream);
                JsonElement root = doc.RootElement;

                var packageLibraryKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var projectLibraryKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var allPackages = new Dictionary<string, PackageDependencyInfo>(StringComparer.OrdinalIgnoreCase);

                if (root.TryGetProperty("libraries", out JsonElement libraries) &&
                    libraries.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty lib in libraries.EnumerateObject())
                    {
                        string? type = lib.Value.TryGetProperty("type", out JsonElement typeEl)
                            ? typeEl.GetString()
                            : null;

                        if (string.Equals(type, "project", StringComparison.OrdinalIgnoreCase))
                        {
                            projectLibraryKeys.Add(lib.Name);
                            continue;
                        }

                        if (!string.Equals(type, "package", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        packageLibraryKeys.Add(lib.Name);
                        int slash = lib.Name.IndexOf('/');
                        if (slash > 0 && slash + 1 < lib.Name.Length)
                        {
                            string pkgName = lib.Name[..slash];
                            string pkgVersion = lib.Name[(slash + 1)..];
                            allPackages[pkgName] = new PackageDependencyInfo(pkgName, pkgVersion, IsDirect: false);
                        }
                    }
                }

                // A package is considered direct if any local project entry directly depends on it.
                // 若某个外部 NuGet 包被任意本地项目（type == "project"）直接引用，则归类为直接依赖。
                var directNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty("targets", out JsonElement targets) &&
                    targets.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty target in targets.EnumerateObject())
                    {
                        if (target.Value.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        foreach (JsonProperty entry in target.Value.EnumerateObject())
                        {
                            if (!projectLibraryKeys.Contains(entry.Name))
                            {
                                continue;
                            }

                            if (!entry.Value.TryGetProperty("dependencies", out JsonElement deps) ||
                                deps.ValueKind != JsonValueKind.Object)
                            {
                                continue;
                            }

                            foreach (JsonProperty dep in deps.EnumerateObject())
                            {
                                if (allPackages.ContainsKey(dep.Name))
                                {
                                    directNames.Add(dep.Name);
                                }
                            }
                        }
                    }
                }

                foreach (PackageDependencyInfo pkg in allPackages.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (directNames.Contains(pkg.Name))
                    {
                        direct.Add(pkg with { IsDirect = true });
                    }
                    else
                    {
                        transitive.Add(pkg);
                    }
                }

                return (direct, transitive, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return (direct, transitive, false);
            }
        }

        private static string? FindDepsJsonPath(Assembly assembly)
        {
            string? asmName = assembly.GetName().Name;
            if (!string.IsNullOrEmpty(asmName))
            {
                string candidate = Path.Combine(AppContext.BaseDirectory, $"{asmName}.deps.json");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            if (AppContext.GetData("APP_CONTEXT_DEPS_FILES") is string depsFiles &&
                !string.IsNullOrWhiteSpace(depsFiles))
            {
                foreach (string path in depsFiles.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (File.Exists(path))
                    {
                        return path;
                    }
                }
            }

            return null;
        }
    }
}
