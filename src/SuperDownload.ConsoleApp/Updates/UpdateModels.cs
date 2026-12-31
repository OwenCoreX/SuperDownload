using System;
using System.Collections.Generic;

namespace SuperDownload.ConsoleApp.Updates
{
    public static class UpdateChannels
    {
        public const string Stable = "stable";
        public const string PreRelease = "prerelease";
    }

    public enum UpdateCheckStatus
    {
        UpToDate = 0,
        UpdateAvailable = 1,
        RateLimited = 2,
        NetworkError = 3,
        InvalidResponse = 4,
        Cancelled = 5
    }

    public sealed record ReleaseAssetInfo(
        string Name,
        string DownloadUrl,
        long SizeBytes,
        string? Digest);

    public sealed class CachedReleaseInfo
    {
        public string TagName { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string? Body { get; set; }
        public string HtmlUrl { get; set; } = string.Empty;
        public bool IsPreRelease { get; set; }
        public DateTimeOffset? PublishedAtUtc { get; set; }
        public List<ReleaseAssetInfo> Assets { get; set; } = [];
        public string? MatchedAssetName { get; set; }
        public string? MatchedAssetUrl { get; set; }
        public long? MatchedAssetSizeBytes { get; set; }
        public string? MatchedAssetSha256 { get; set; }
    }

    public sealed class UpdateStateData
    {
        public string Channel { get; set; } = UpdateChannels.Stable;
        public DateTimeOffset? LastCheckedAtUtc { get; set; }
        public string? ETag { get; set; }
        public CachedReleaseInfo? CachedRelease { get; set; }
        public string? SkippedVersion { get; set; }
    }

    public sealed record MatchedReleaseAsset(
        string RuntimeIdentifier,
        string ExpectedFileName,
        string? AssetName,
        string? DownloadUrl,
        long? SizeBytes,
        string? Sha256)
    {
        public bool IsAvailable => !string.IsNullOrWhiteSpace(DownloadUrl);
    }

    public sealed record UpdateCheckResult(
        UpdateCheckStatus Status,
        SemVerVersion CurrentVersion,
        string CurrentDisplayVersion,
        SemVerVersion? LatestVersion,
        CachedReleaseInfo? Release,
        MatchedReleaseAsset? MatchedAsset,
        string Channel,
        bool FromCache,
        bool IsSkipped,
        DateTimeOffset? CheckedAtUtc,
        string? ErrorMessage = null)
    {
        public bool IsUpdateAvailable =>
            Status == UpdateCheckStatus.UpdateAvailable &&
            Release != null &&
            LatestVersion.HasValue;
    }
}
