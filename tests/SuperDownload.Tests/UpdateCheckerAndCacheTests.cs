using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Updates;

namespace SuperDownload.Tests;

[TestClass]
public sealed class UpdateCheckerAndCacheTests
{
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(responder(request));
        }
    }

    private static string CreateTempStateFilePath()
    {
        string dir = Path.Combine(Path.GetTempPath(), "SuperDownloadUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "update-state.json");
    }

    [TestMethod]
    public void UpdateStateStore_ChannelSwitch_InvalidatesCacheAndETag_ButPreservesSkippedVersion()
    {
        string path = CreateTempStateFilePath();
        try
        {
            var initial = new UpdateStateData
            {
                Channel = UpdateChannels.Stable,
                ETag = "\"etag-stable\"",
                LastCheckedAtUtc = DateTimeOffset.UtcNow,
                SkippedVersion = "1.2.0",
                CachedRelease = new CachedReleaseInfo { TagName = "v1.2.0", HtmlUrl = "https://example.com" }
            };
            UpdateStateStore.Save(initial, path);

            UpdateStateData switched = UpdateStateStore.LoadForChannel(UpdateChannels.PreRelease, path);
            Assert.AreEqual(UpdateChannels.PreRelease, switched.Channel);
            Assert.IsNull(switched.ETag);
            Assert.IsNull(switched.LastCheckedAtUtc);
            Assert.IsNull(switched.CachedRelease);
            Assert.AreEqual("1.2.0", switched.SkippedVersion);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [DataTestMethod]
    [DataRow("win-x64", "SuperDownload-ConsoleApp-win-x64.zip")]
    [DataRow("osx-arm64", "SuperDownload-ConsoleApp-osx-arm64.tar.gz")]
    [DataRow("osx-x64", "SuperDownload-ConsoleApp-osx-x64.tar.gz")]
    [DataRow("linux-x64", "SuperDownload-ConsoleApp-linux-x64.tar.gz")]
    [DataRow("linux-arm64", "SuperDownload-ConsoleApp-linux-arm64.tar.gz")]
    public void ReleaseAssetMatcher_MatchesExpectedAssetPerRid_AndExtractsSha256Priority(
        string rid,
        string expectedFileName)
    {
        string digestHash = new('a', 64);
        string bodyHash = new('b', 64);

        var assets = new List<ReleaseAssetInfo>
        {
            new(expectedFileName, $"https://example.com/{expectedFileName}", 1024, $"sha256:{digestHash}")
        };
        string body = $"| {expectedFileName} | {bodyHash} |";

        // Priority 1: digest wins over body
        MatchedReleaseAsset fromDigest = ReleaseAssetMatcher.Match(assets, body, rid);
        Assert.IsTrue(fromDigest.IsAvailable);
        Assert.AreEqual(expectedFileName, fromDigest.AssetName);
        Assert.AreEqual(digestHash, fromDigest.Sha256);

        // Priority 2: body table used when digest is missing
        var assetsNoDigest = new List<ReleaseAssetInfo>
        {
            new(expectedFileName, $"https://example.com/{expectedFileName}", 1024, null)
        };
        MatchedReleaseAsset fromBody = ReleaseAssetMatcher.Match(assetsNoDigest, body, rid);
        Assert.AreEqual(bodyHash, fromBody.Sha256);

        // Unsupported RID returns unavailable
        MatchedReleaseAsset unsupported = ReleaseAssetMatcher.Match(assets, body, "freebsd-x64");
        Assert.IsFalse(unsupported.IsAvailable);
        Assert.IsNull(unsupported.AssetName);
    }

    [TestMethod]
    public void ReleaseAssetMatcher_ParseSha256SumsText_ParsesStandardAndBinaryMarkers()
    {
        string h1 = new('1', 64);
        string h2 = new('2', 64);
        string sums = $"""
            {h1}  SuperDownload-ConsoleApp-win-x64.zip
            {h2} *./SuperDownload-ConsoleApp-linux-x64.tar.gz
            """;

        Assert.AreEqual(h1, ReleaseAssetMatcher.ParseSha256SumsText(sums, "SuperDownload-ConsoleApp-win-x64.zip"));
        Assert.AreEqual(h2, ReleaseAssetMatcher.ParseSha256SumsText(sums, "SuperDownload-ConsoleApp-linux-x64.tar.gz"));
        Assert.IsNull(ReleaseAssetMatcher.ParseSha256SumsText(sums, "SuperDownload-ConsoleApp-osx-arm64.tar.gz"));
    }

    [TestMethod]
    public async Task GitHubUpdateChecker_RespectsCooldown_SendsETag_Handles304_AndFetchesSha256SumsFallback()
    {
        string statePath = CreateTempStateFilePath();
        try
        {
            DateTimeOffset now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
            string expectedSha = new('c', 64);
            int callIndex = 0;

            using var handler = new StubHttpMessageHandler(req =>
            {
                if (req.RequestUri!.AbsoluteUri.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{expectedSha}  SuperDownload-ConsoleApp-win-x64.zip", Encoding.UTF8)
                    };
                }

                callIndex++;
                if (callIndex == 1)
                {
                    string json = """
                        {
                          "tag_name": "v1.2.0",
                          "name": "SuperDownload v1.2.0",
                          "body": "Release notes",
                          "html_url": "https://github.com/OwenCoreX/SuperDownload/releases/tag/v1.2.0",
                          "prerelease": false,
                          "published_at": "2026-12-31T12:00:00Z",
                          "assets": [
                            {
                              "name": "SuperDownload-ConsoleApp-win-x64.zip",
                              "browser_download_url": "https://example.com/win-x64.zip",
                              "size": 123456
                            },
                            {
                              "name": "SHA256SUMS.txt",
                              "browser_download_url": "https://example.com/SHA256SUMS.txt",
                              "size": 256
                            }
                          ]
                        }
                        """;
                    var resp = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(json, Encoding.UTF8, "application/json")
                    };
                    resp.Headers.ETag = new EntityTagHeaderValue("\"v120-etag\"");
                    return resp;
                }

                return new HttpResponseMessage(HttpStatusCode.NotModified);
            });

            var checker = new GitHubUpdateChecker(
                customHandler: handler,
                utcNowProvider: () => now,
                stateFilePath: statePath,
                currentVersionOverride: SemVerVersion.Parse("1.1.0"),
                runtimeIdentifierOverride: "win-x64");

            var settings = new ConsoleAppSettings { UpdateChannel = UpdateChannels.Stable };

            // 1. Initial check fetches release + SHA256SUMS.txt
            UpdateCheckResult first = await checker.CheckAsync(settings, forceRefresh: false);
            Assert.AreEqual(UpdateCheckStatus.UpdateAvailable, first.Status);
            Assert.IsFalse(first.FromCache);
            Assert.AreEqual(SemVerVersion.Parse("1.2.0"), first.LatestVersion);
            Assert.AreEqual(expectedSha, first.MatchedAsset?.Sha256);
            Assert.AreEqual(2, handler.Requests.Count); // release + SHA256SUMS.txt

            // 2. Within 24h cooldown without forceRefresh -> uses cache, 0 new HTTP requests
            now = now.AddHours(2);
            UpdateCheckResult cached = await checker.CheckAsync(settings, forceRefresh: false);
            Assert.IsTrue(cached.FromCache);
            Assert.AreEqual(UpdateCheckStatus.UpdateAvailable, cached.Status);
            Assert.AreEqual(2, handler.Requests.Count);

            // 3. forceRefresh: true sends If-None-Match and handles 304 Not Modified
            UpdateCheckResult forced = await checker.CheckAsync(settings, forceRefresh: true);
            Assert.IsTrue(forced.FromCache);
            Assert.AreEqual(UpdateCheckStatus.UpdateAvailable, forced.Status);
            Assert.AreEqual(3, handler.Requests.Count);
            Assert.AreEqual("\"v120-etag\"", handler.Requests[2].Headers.IfNoneMatch.ToString());
        }
        finally
        {
            string? dir = Path.GetDirectoryName(statePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task GitHubUpdateChecker_PreReleaseChannel_SelectsHighestSemVer_AndDetectsRateLimit()
    {
        string statePath = CreateTempStateFilePath();
        try
        {
            using var handler = new StubHttpMessageHandler(req =>
            {
                if (req.RequestUri!.AbsoluteUri.Contains("releases?per_page=10", StringComparison.Ordinal))
                {
                    string json = """
                        [
                          {
                            "tag_name": "v1.2.0-alpha.1",
                            "html_url": "https://example.com/alpha",
                            "prerelease": true,
                            "draft": false,
                            "assets": []
                          },
                          {
                            "tag_name": "v1.2.0-rc.2",
                            "html_url": "https://example.com/rc2",
                            "prerelease": true,
                            "draft": false,
                            "assets": []
                          }
                        ]
                        """;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(json, Encoding.UTF8, "application/json")
                    };
                }

                var rateResp = new HttpResponseMessage(HttpStatusCode.Forbidden);
                rateResp.Headers.Add("X-RateLimit-Remaining", "0");
                return rateResp;
            });

            var checker = new GitHubUpdateChecker(
                customHandler: handler,
                stateFilePath: statePath,
                currentVersionOverride: SemVerVersion.Parse("1.1.0"),
                runtimeIdentifierOverride: "linux-x64");

            var preSettings = new ConsoleAppSettings { UpdateChannel = UpdateChannels.PreRelease };
            UpdateCheckResult preResult = await checker.CheckAsync(preSettings, forceRefresh: true);
            Assert.AreEqual(UpdateCheckStatus.UpdateAvailable, preResult.Status);
            Assert.AreEqual(SemVerVersion.Parse("1.2.0-rc.2"), preResult.LatestVersion);

            // Switch to stable -> invalidates cache and hits /releases/latest (which returns 403 rate limit)
            var stableSettings = new ConsoleAppSettings { UpdateChannel = UpdateChannels.Stable };
            UpdateCheckResult rateResult = await checker.CheckAsync(stableSettings, forceRefresh: false);
            Assert.AreEqual(UpdateCheckStatus.RateLimited, rateResult.Status);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(statePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
