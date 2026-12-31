using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.Updates
{
    /// <summary>
    /// Checks GitHub Releases API for <c>OwenCoreX/SuperDownload</c> updates with proxy support,
    /// 24-hour cooldown, ETag/304 quota saving, and channel-aware caching.
    /// </summary>
    public sealed class GitHubUpdateChecker
    {
        public const string RepositoryOwner = "OwenCoreX";
        public const string RepositoryName = "SuperDownload";
        public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases/latest";
        public const string ReleasesListApiUrl = $"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases?per_page=10";
        public const string ReleasesPageUrl = $"https://github.com/{RepositoryOwner}/{RepositoryName}/releases";

        public static readonly TimeSpan DefaultCooldown = TimeSpan.FromHours(24);
        public static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan ManualTimeout = TimeSpan.FromSeconds(15);

        private readonly HttpMessageHandler? _customHandler;
        private readonly Func<DateTimeOffset> _utcNowProvider;
        private readonly string? _stateFilePath;
        private readonly SemVerVersion? _currentVersionOverride;
        private readonly string? _runtimeIdentifierOverride;

        public GitHubUpdateChecker(
            HttpMessageHandler? customHandler = null,
            Func<DateTimeOffset>? utcNowProvider = null,
            string? stateFilePath = null,
            SemVerVersion? currentVersionOverride = null,
            string? runtimeIdentifierOverride = null)
        {
            _customHandler = customHandler;
            _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
            _stateFilePath = stateFilePath;
            _currentVersionOverride = currentVersionOverride;
            _runtimeIdentifierOverride = runtimeIdentifierOverride;
        }

        public Task<UpdateCheckResult> CheckAsync(
            ConsoleAppSettings settings,
            bool forceRefresh,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return CheckInternalAsync(
                settings,
                forceRefresh,
                timeout ?? (forceRefresh ? ManualTimeout : StartupTimeout),
                DefaultCooldown,
                cancellationToken);
        }

        internal async Task<UpdateCheckResult> CheckInternalAsync(
            ConsoleAppSettings settings,
            bool forceRefresh,
            TimeSpan timeout,
            TimeSpan cooldown,
            CancellationToken cancellationToken = default)
        {
            SemVerVersion currentVersion = _currentVersionOverride ?? AppVersionResolver.ResolveCurrentVersion();
            string currentDisplay = currentVersion.ToDisplayString();
            string channel = ConsoleAppSettings.NormalizeUpdateChannel(settings.UpdateChannel);
            DateTimeOffset now = _utcNowProvider();

            UpdateStateData state = UpdateStateStore.LoadForChannel(channel, _stateFilePath);

            if (!forceRefresh &&
                state.CachedRelease != null &&
                state.LastCheckedAtUtc.HasValue &&
                (now - state.LastCheckedAtUtc.Value) < cooldown)
            {
                return BuildResultFromRelease(
                    state.CachedRelease,
                    currentVersion,
                    currentDisplay,
                    channel,
                    state.SkippedVersion,
                    fromCache: true,
                    checkedAtUtc: state.LastCheckedAtUtc);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            try
            {
                using HttpClient client = CreateHttpClient(settings.Download ?? new DownloadSettings(), currentVersion, timeout);
                string requestUrl = string.Equals(channel, UpdateChannels.PreRelease, StringComparison.OrdinalIgnoreCase)
                    ? ReleasesListApiUrl
                    : LatestReleaseApiUrl;

                using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
                if (!string.IsNullOrWhiteSpace(state.ETag) &&
                    EntityTagHeaderValue.TryParse(state.ETag, out EntityTagHeaderValue? etag))
                {
                    request.Headers.IfNoneMatch.Add(etag);
                }

                using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);

                if (response.StatusCode == HttpStatusCode.NotModified && state.CachedRelease != null)
                {
                    state.LastCheckedAtUtc = now;
                    UpdateStateStore.Save(state, _stateFilePath);
                    return BuildResultFromRelease(
                        state.CachedRelease,
                        currentVersion,
                        currentDisplay,
                        channel,
                        state.SkippedVersion,
                        fromCache: true,
                        checkedAtUtc: now);
                }

                if (IsRateLimitedResponse(response))
                {
                    string rateMsg = BuildRateLimitMessage(response);
                    return new UpdateCheckResult(
                        UpdateCheckStatus.RateLimited,
                        currentVersion,
                        currentDisplay,
                        LatestVersion: null,
                        Release: state.CachedRelease,
                        MatchedAsset: null,
                        Channel: channel,
                        FromCache: false,
                        IsSkipped: false,
                        CheckedAtUtc: state.LastCheckedAtUtc,
                        ErrorMessage: rateMsg);
                }

                if (!response.IsSuccessStatusCode)
                {
                    return new UpdateCheckResult(
                        UpdateCheckStatus.NetworkError,
                        currentVersion,
                        currentDisplay,
                        LatestVersion: null,
                        Release: state.CachedRelease,
                        MatchedAsset: null,
                        Channel: channel,
                        FromCache: false,
                        IsSkipped: false,
                        CheckedAtUtc: state.LastCheckedAtUtc,
                        ErrorMessage: $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
                }

                string json = await response.Content.ReadAsStringAsync(timeoutCts.Token);
                CachedReleaseInfo? parsedRelease = ParseReleasePayload(json, channel);
                if (parsedRelease == null || string.IsNullOrWhiteSpace(parsedRelease.TagName))
                {
                    return new UpdateCheckResult(
                        UpdateCheckStatus.InvalidResponse,
                        currentVersion,
                        currentDisplay,
                        LatestVersion: null,
                        Release: state.CachedRelease,
                        MatchedAsset: null,
                        Channel: channel,
                        FromCache: false,
                        IsSkipped: false,
                        CheckedAtUtc: state.LastCheckedAtUtc,
                        ErrorMessage: "No valid release found in GitHub API response.");
                }

                MatchedReleaseAsset matched = ReleaseAssetMatcher.Match(
                    parsedRelease.Assets,
                    parsedRelease.Body,
                    _runtimeIdentifierOverride);

                if (matched.IsAvailable &&
                    string.IsNullOrWhiteSpace(matched.Sha256) &&
                    !string.IsNullOrWhiteSpace(matched.AssetName))
                {
                    ReleaseAssetInfo? sumsAsset = parsedRelease.Assets.FirstOrDefault(a =>
                        string.Equals(a.Name, ReleaseAssetMatcher.ChecksumsFileName, StringComparison.OrdinalIgnoreCase));
                    if (sumsAsset != null && !string.IsNullOrWhiteSpace(sumsAsset.DownloadUrl))
                    {
                        string? fetchedSha = await TryFetchSha256FromSumsAsync(
                            client,
                            sumsAsset.DownloadUrl,
                            matched.AssetName,
                            timeoutCts.Token);
                        if (!string.IsNullOrWhiteSpace(fetchedSha))
                        {
                            matched = matched with { Sha256 = fetchedSha };
                        }
                    }
                }

                parsedRelease.MatchedAssetName = matched.AssetName;
                parsedRelease.MatchedAssetUrl = matched.DownloadUrl;
                parsedRelease.MatchedAssetSizeBytes = matched.SizeBytes;
                parsedRelease.MatchedAssetSha256 = matched.Sha256;

                if (response.Headers.ETag != null)
                {
                    state.ETag = response.Headers.ETag.ToString();
                }

                state.Channel = channel;
                state.LastCheckedAtUtc = now;
                state.CachedRelease = parsedRelease;
                UpdateStateStore.Save(state, _stateFilePath);

                return BuildResultFromRelease(
                    parsedRelease,
                    currentVersion,
                    currentDisplay,
                    channel,
                    state.SkippedVersion,
                    fromCache: false,
                    checkedAtUtc: now);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Cancelled,
                    currentVersion,
                    currentDisplay,
                    LatestVersion: null,
                    Release: state.CachedRelease,
                    MatchedAsset: null,
                    Channel: channel,
                    FromCache: false,
                    IsSkipped: false,
                    CheckedAtUtc: state.LastCheckedAtUtc,
                    ErrorMessage: "Cancelled");
            }
            catch (OperationCanceledException)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NetworkError,
                    currentVersion,
                    currentDisplay,
                    LatestVersion: null,
                    Release: state.CachedRelease,
                    MatchedAsset: null,
                    Channel: channel,
                    FromCache: false,
                    IsSkipped: false,
                    CheckedAtUtc: state.LastCheckedAtUtc,
                    ErrorMessage: "Request timed out.");
            }
            catch (JsonException ex)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.InvalidResponse,
                    currentVersion,
                    currentDisplay,
                    LatestVersion: null,
                    Release: state.CachedRelease,
                    MatchedAsset: null,
                    Channel: channel,
                    FromCache: false,
                    IsSkipped: false,
                    CheckedAtUtc: state.LastCheckedAtUtc,
                    ErrorMessage: ex.Message);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NetworkError,
                    currentVersion,
                    currentDisplay,
                    LatestVersion: null,
                    Release: state.CachedRelease,
                    MatchedAsset: null,
                    Channel: channel,
                    FromCache: false,
                    IsSkipped: false,
                    CheckedAtUtc: state.LastCheckedAtUtc,
                    ErrorMessage: ex.Message);
            }
        }

        private UpdateCheckResult BuildResultFromRelease(
            CachedReleaseInfo release,
            SemVerVersion currentVersion,
            string currentDisplay,
            string channel,
            string? skippedVersion,
            bool fromCache,
            DateTimeOffset? checkedAtUtc)
        {
            if (!SemVerVersion.TryParse(release.TagName, out SemVerVersion latestVersion))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.InvalidResponse,
                    currentVersion,
                    currentDisplay,
                    LatestVersion: null,
                    Release: release,
                    MatchedAsset: null,
                    Channel: channel,
                    FromCache: fromCache,
                    IsSkipped: false,
                    CheckedAtUtc: checkedAtUtc,
                    ErrorMessage: $"Unrecognized release tag: '{release.TagName}'.");
            }

            MatchedReleaseAsset matched = ReleaseAssetMatcher.Match(
                release.Assets,
                release.Body,
                _runtimeIdentifierOverride);

            if (!string.IsNullOrWhiteSpace(release.MatchedAssetSha256) &&
                string.IsNullOrWhiteSpace(matched.Sha256) &&
                string.Equals(matched.AssetName, release.MatchedAssetName, StringComparison.OrdinalIgnoreCase))
            {
                matched = matched with { Sha256 = release.MatchedAssetSha256 };
            }

            bool hasNewer = latestVersion > currentVersion;
            bool isSkipped = !string.IsNullOrWhiteSpace(skippedVersion) &&
                             SemVerVersion.TryParse(skippedVersion, out SemVerVersion skippedSemVer) &&
                             latestVersion == skippedSemVer;

            return new UpdateCheckResult(
                hasNewer ? UpdateCheckStatus.UpdateAvailable : UpdateCheckStatus.UpToDate,
                currentVersion,
                currentDisplay,
                latestVersion,
                release,
                matched,
                channel,
                fromCache,
                isSkipped,
                checkedAtUtc);
        }

        private HttpClient CreateHttpClient(DownloadSettings downloadSettings, SemVerVersion currentVersion, TimeSpan timeout)
        {
            HttpClient client;
            if (_customHandler != null)
            {
                client = new HttpClient(_customHandler, disposeHandler: false);
            }
            else
            {
                var handler = new HttpClientHandler
                {
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
                };

                var (proxyMode, webProxy, _) = ConsoleAppSettings.ResolveProxySettings(downloadSettings);
                if (proxyMode == ProxyMode.Direct)
                {
                    handler.UseProxy = false;
                }
                else if (proxyMode == ProxyMode.Custom && webProxy != null)
                {
                    handler.UseProxy = true;
                    handler.Proxy = webProxy;
                }
                else
                {
                    handler.UseProxy = true;
                }

                client = new HttpClient(handler, disposeHandler: true);
            }

            client.Timeout = timeout;
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"SuperDownload/{currentVersion}");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            return client;
        }

        private static CachedReleaseInfo? ParseReleasePayload(string json, string channel)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Object)
            {
                return ParseSingleRelease(root);
            }

            if (root.ValueKind == JsonValueKind.Array)
            {
                CachedReleaseInfo? bestRelease = null;
                SemVerVersion? bestSemVer = null;

                foreach (JsonElement item in root.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    bool isDraft = item.TryGetProperty("draft", out JsonElement draftEl) &&
                                   draftEl.ValueKind == JsonValueKind.True;
                    if (isDraft)
                    {
                        continue;
                    }

                    bool isPre = item.TryGetProperty("prerelease", out JsonElement preEl) &&
                                 preEl.ValueKind == JsonValueKind.True;
                    if (string.Equals(channel, UpdateChannels.Stable, StringComparison.OrdinalIgnoreCase) && isPre)
                    {
                        continue;
                    }

                    CachedReleaseInfo? candidate = ParseSingleRelease(item);
                    if (candidate == null)
                    {
                        continue;
                    }

                    if (SemVerVersion.TryParse(candidate.TagName, out SemVerVersion candidateVer))
                    {
                        if (!bestSemVer.HasValue || candidateVer > bestSemVer.Value)
                        {
                            bestSemVer = candidateVer;
                            bestRelease = candidate;
                        }
                    }
                    else if (bestRelease == null)
                    {
                        bestRelease = candidate;
                    }
                }

                return bestRelease;
            }

            return null;
        }

        private static CachedReleaseInfo? ParseSingleRelease(JsonElement element)
        {
            if (!element.TryGetProperty("tag_name", out JsonElement tagEl))
            {
                return null;
            }

            string? tagName = tagEl.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(tagName))
            {
                return null;
            }

            string? name = element.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() : null;
            string? body = element.TryGetProperty("body", out JsonElement bodyEl) ? bodyEl.GetString() : null;
            string htmlUrl = element.TryGetProperty("html_url", out JsonElement urlEl) && !string.IsNullOrWhiteSpace(urlEl.GetString())
                ? urlEl.GetString()!
                : ReleasesPageUrl;
            bool isPre = element.TryGetProperty("prerelease", out JsonElement preEl) &&
                         preEl.ValueKind == JsonValueKind.True;

            DateTimeOffset? publishedAt = null;
            if (element.TryGetProperty("published_at", out JsonElement pubEl) &&
                pubEl.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(pubEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset dt))
            {
                publishedAt = dt.ToUniversalTime();
            }

            var assets = new List<ReleaseAssetInfo>();
            if (element.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement assetEl in assetsEl.EnumerateArray())
                {
                    string? assetName = assetEl.TryGetProperty("name", out JsonElement anEl) ? anEl.GetString() : null;
                    string? dlUrl = assetEl.TryGetProperty("browser_download_url", out JsonElement dlEl) ? dlEl.GetString() : null;
                    long size = assetEl.TryGetProperty("size", out JsonElement szEl) && szEl.TryGetInt64(out long s) ? s : 0;
                    string? digest = assetEl.TryGetProperty("digest", out JsonElement dgEl) ? dgEl.GetString() : null;

                    if (!string.IsNullOrWhiteSpace(assetName) && !string.IsNullOrWhiteSpace(dlUrl))
                    {
                        assets.Add(new ReleaseAssetInfo(assetName, dlUrl, size, digest));
                    }
                }
            }

            return new CachedReleaseInfo
            {
                TagName = tagName,
                Name = name,
                Body = body,
                HtmlUrl = htmlUrl,
                IsPreRelease = isPre,
                PublishedAtUtc = publishedAt,
                Assets = assets
            };
        }

        private static async Task<string?> TryFetchSha256FromSumsAsync(
            HttpClient client,
            string sumsUrl,
            string targetFileName,
            CancellationToken cancellationToken)
        {
            try
            {
                using HttpResponseMessage resp = await client.GetAsync(sumsUrl, cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    return null;
                }

                string content = await resp.Content.ReadAsStringAsync(cancellationToken);
                return ReleaseAssetMatcher.ParseSha256SumsText(content, targetFileName);
            }
            catch
            {
                return null;
            }
        }

        private static bool IsRateLimitedResponse(HttpResponseMessage response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return true;
            }

            if (response.StatusCode == HttpStatusCode.Forbidden &&
                response.Headers.TryGetValues("X-RateLimit-Remaining", out IEnumerable<string>? values))
            {
                return values.Any(v => string.Equals(v.Trim(), "0", StringComparison.Ordinal));
            }

            return false;
        }

        private static string BuildRateLimitMessage(HttpResponseMessage response)
        {
            if (response.Headers.TryGetValues("X-RateLimit-Reset", out IEnumerable<string>? values) &&
                long.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long epoch))
            {
                DateTimeOffset resetAt = DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime();
                return $"GitHub API rate limit exceeded (resets at {resetAt:HH:mm:ss}).";
            }

            return "GitHub API rate limit exceeded (HTTP 403/429).";
        }
    }
}
