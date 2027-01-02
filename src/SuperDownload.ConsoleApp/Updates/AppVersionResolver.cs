using System;
using System.Reflection;

namespace SuperDownload.ConsoleApp.Updates
{
    /// <summary>
    /// Unified application version resolver shared by <see cref="UI.AboutInfoProvider"/> and update checking.
    /// 统一的应用版本解析器，供关于页与自动更新检查共用。
    /// </summary>
    public static class AppVersionResolver
    {
        /// <summary>
        /// Resolves the current <see cref="SemVerVersion"/> (build metadata ignored for comparison).
        /// </summary>
        public static SemVerVersion ResolveCurrentVersion(Assembly? assembly = null)
        {
            Assembly target = assembly ?? Assembly.GetEntryAssembly() ?? typeof(AppVersionResolver).Assembly;
            string? infoVersion = target.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            string? assemblyVersion = FormatAssemblyVersion(target.GetName().Version);
            return ResolveCurrentVersionFromInputs(
                infoVersion,
                assemblyVersion,
                assemblyVersion);
        }

        /// <summary>
        /// Resolves the display version string prefixed with <c>v</c> (preserving build metadata when present in fallback).
        /// </summary>
        public static string ResolveDisplayVersion(Assembly? assembly = null)
        {
            Assembly target = assembly ?? Assembly.GetEntryAssembly() ?? typeof(AppVersionResolver).Assembly;
            string? infoVersion = target.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            string? assemblyVersion = FormatAssemblyVersion(target.GetName().Version);
            return ResolveDisplayVersionFromInputs(
                infoVersion,
                assemblyVersion,
                assemblyVersion);
        }

        private static string? FormatAssemblyVersion(Version? version)
        {
            return version is null ? null : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }

        internal static SemVerVersion ResolveCurrentVersionFromInputs(
            string? informationalVersion,
            string? fallbackVersionNumber,
            string? fallbackVersion)
        {
            if (TryResolveValidInformationalVersion(informationalVersion, fallbackVersionNumber, out SemVerVersion infoSemVer))
            {
                return infoSemVer;
            }

            if (SemVerVersion.TryParse(fallbackVersionNumber, out SemVerVersion numSemVer))
            {
                return numSemVer;
            }

            if (SemVerVersion.TryParse(fallbackVersion, out SemVerVersion fullSemVer))
            {
                return fullSemVer;
            }

            return new SemVerVersion(0, 0, 0);
        }

        internal static string ResolveDisplayVersionFromInputs(
            string? informationalVersion,
            string? fallbackVersionNumber,
            string? fallbackVersion)
        {
            if (TryResolveValidInformationalVersion(informationalVersion, fallbackVersionNumber, out SemVerVersion infoSemVer))
            {
                string trimmed = informationalVersion!.Trim();
                // Keep clean SemVer display (or include build metadata if explicitly provided by CI).
                string normalized = string.IsNullOrEmpty(infoSemVer.BuildMetadata)
                    ? infoSemVer.ToString()
                    : $"{infoSemVer}+{infoSemVer.BuildMetadata}";
                return trimmed.StartsWith('v') || trimmed.StartsWith('V')
                    ? $"v{normalized}"
                    : $"v{normalized}";
            }

            string? raw = !string.IsNullOrWhiteSpace(fallbackVersion)
                ? fallbackVersion.Trim()
                : fallbackVersionNumber?.Trim();

            if (string.IsNullOrWhiteSpace(raw))
            {
                return "v0.0.0";
            }

            return raw.StartsWith('v') || raw.StartsWith('V') ? raw : $"v{raw}";
        }

        private static bool TryResolveValidInformationalVersion(
            string? informationalVersion,
            string? fallbackVersionNumber,
            out SemVerVersion parsed)
        {
            parsed = default;
            if (string.IsNullOrWhiteSpace(informationalVersion))
            {
                return false;
            }

            if (!SemVerVersion.TryParse(informationalVersion, out SemVerVersion candidate))
            {
                return false;
            }

            // Filter out un-injected SDK default placeholder (1.0.0 or 1.0.0+<git-sha>) when the app fallback is higher/different,
            // as well as explicit placeholder markers like +xxx or 0.0.0.
            if (candidate.Major == 0 && candidate.Minor == 0 && candidate.Patch == 0)
            {
                return false;
            }

            if (string.Equals(candidate.BuildMetadata, "xxx", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (candidate.Major == 1 && candidate.Minor == 0 && candidate.Patch == 0 && !candidate.IsPreRelease &&
                SemVerVersion.TryParse(fallbackVersionNumber, out SemVerVersion fallbackSemVer) &&
                fallbackSemVer > candidate)
            {
                return false;
            }

            parsed = candidate;
            return true;
        }
    }
}
