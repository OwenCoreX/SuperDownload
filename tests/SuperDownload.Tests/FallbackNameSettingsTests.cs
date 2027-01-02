using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.Core.Models;
using SuperDownload.Core.Requests;
using SuperDownload.Core.Strings;

namespace SuperDownload.Tests
{
    [TestClass]
    public sealed class FallbackNameSettingsTests
    {
        [TestMethod]
        public void Settings_FallbackNameOptions_DefaultAndDocumentedInJsonc()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"sd-fallback-test-{Guid.NewGuid():N}");
            try
            {
                SettingsLoadResult created = ConsoleSettingsManager.LoadOrCreate(tempDir);

                Assert.IsTrue(created.WasCreated);
                Assert.AreEqual("short-guid", created.Settings.FallbackNameMode);
                Assert.AreEqual("download", created.Settings.FallbackCustomName);

                DownloadOption option = created.Settings.ToDownloadOption();
                Assert.AreEqual(FallbackNameMode.ShortGuid, option.FallbackNameMode);
                Assert.AreEqual("download", option.FallbackCustomName);

                string jsonc = File.ReadAllText(created.FilePath);
                StringAssert.Contains(jsonc, "\"fallbackNameMode\": \"short-guid\"");
                StringAssert.Contains(jsonc, "\"fallbackCustomName\": \"download\"");
                StringAssert.Contains(jsonc, FallbackNameStrategies.UnknownFileTypeExtension);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [TestMethod]
        public void Settings_FallbackNameOptions_RoundTripAndMapToDownloadOption()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"sd-fallback-rt-{Guid.NewGuid():N}");
            try
            {
                var settings = new ConsoleAppSettings
                {
                    FallbackNameMode = "custom",
                    FallbackCustomName = "my-archive"
                };

                ConsoleAppSettings cloned = settings.Clone();
                Assert.AreEqual("custom", cloned.FallbackNameMode);
                Assert.AreEqual("my-archive", cloned.FallbackCustomName);

                string configPath = ConsoleSettingsManager.GetConfigFilePath(tempDir);
                ConsoleSettingsManager.Save(settings, configPath);

                DownloadOption savedOption = settings.ToDownloadOption();
                Assert.AreEqual(FallbackNameMode.Custom, savedOption.FallbackNameMode);
                Assert.AreEqual("my-archive", savedOption.FallbackCustomName);
                Assert.AreEqual(
                    $"my-archive{FallbackNameStrategies.UnknownFileTypeExtension}",
                    savedOption.CreateFallbackNameStrategy()());

                SettingsLoadResult reloaded = ConsoleSettingsManager.LoadOrCreate(tempDir);
                Assert.IsFalse(reloaded.WasCreated);
                Assert.AreEqual("custom", reloaded.Settings.FallbackNameMode);
                Assert.AreEqual("my-archive", reloaded.Settings.FallbackCustomName);

                DownloadOption reloadedOption = reloaded.Settings.ToDownloadOption();
                Assert.AreEqual(FallbackNameMode.Custom, reloadedOption.FallbackNameMode);
                Assert.AreEqual("my-archive", reloadedOption.FallbackCustomName);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [TestMethod]
        public void Settings_FallbackNameMode_NormalizesAliasesAndInvalidValues()
        {
            Assert.AreEqual("no-dash-guid", ConsoleAppSettings.NormalizeFallbackNameMode("NoDashGuid"));
            Assert.AreEqual("standard-guid", ConsoleAppSettings.NormalizeFallbackNameMode("standard_guid"));
            Assert.AreEqual("custom", ConsoleAppSettings.NormalizeFallbackNameMode(" CUSTOM "));
            Assert.AreEqual("short-guid", ConsoleAppSettings.NormalizeFallbackNameMode("unknown-mode"));
            Assert.AreEqual("download", ConsoleAppSettings.NormalizeFallbackCustomName("   "));
            Assert.AreEqual("artifact", ConsoleAppSettings.NormalizeFallbackCustomName("  artifact  "));
        }

        [TestMethod]
        public void DownloadOption_CreateFallbackNameStrategy_IsIsolatedPerOptionInstance()
        {
            var customAlpha = new DownloadOption
            {
                FallbackNameMode = FallbackNameMode.Custom,
                FallbackCustomName = "alpha"
            };
            var customBeta = new DownloadOption
            {
                FallbackNameMode = FallbackNameMode.Custom,
                FallbackCustomName = "beta"
            };
            var noDash = new DownloadOption
            {
                FallbackNameMode = FallbackNameMode.NoDashGuid
            };
            var standard = new DownloadOption
            {
                FallbackNameMode = FallbackNameMode.StandardGuid
            };

            Assert.AreEqual($"alpha{FallbackNameStrategies.UnknownFileTypeExtension}", customAlpha.CreateFallbackNameStrategy()());
            Assert.AreEqual($"beta{FallbackNameStrategies.UnknownFileTypeExtension}", customBeta.CreateFallbackNameStrategy()());

            string noDashName = noDash.CreateFallbackNameStrategy()();
            StringAssert.EndsWith(noDashName, FallbackNameStrategies.UnknownFileTypeExtension);
            string noDashPrefix = noDashName[..^FallbackNameStrategies.UnknownFileTypeExtension.Length];
            Assert.AreEqual(32, noDashPrefix.Length);
            Assert.IsFalse(noDashPrefix.Contains('-'));

            string standardName = standard.CreateFallbackNameStrategy()();
            StringAssert.EndsWith(standardName, FallbackNameStrategies.UnknownFileTypeExtension);
            string standardPrefix = standardName[..^FallbackNameStrategies.UnknownFileTypeExtension.Length];
            Assert.IsTrue(Guid.TryParseExact(standardPrefix, "D", out _));
        }

        [TestMethod]
        public async Task HttpHeadRequest_UsesInjectedFallbackNameStrategyWithoutGlobalState()
        {
            using var handler = new StubHeadResponseHandler();
            using var client = new HttpClient(handler);

            var optionA = new DownloadOption
            {
                FallbackNameMode = FallbackNameMode.Custom,
                FallbackCustomName = "task-a"
            };
            var optionB = new DownloadOption
            {
                FallbackNameMode = FallbackNameMode.Custom,
                FallbackCustomName = "task-b"
            };

            var reqA = new HttpHeadRequest(client, fallbackNameStrategy: optionA.CreateFallbackNameStrategy());
            var reqB = new HttpHeadRequest(client, fallbackNameStrategy: optionB.CreateFallbackNameStrategy());

            HttpHeadRequestItem itemA = await reqA.GetHeadAsync("https://example.com/");
            HttpHeadRequestItem itemB = await reqB.GetHeadAsync("https://example.com/");

            Assert.IsTrue(itemA.IsSuccess);
            Assert.IsTrue(itemB.IsSuccess);
            Assert.AreEqual($"task-a{FallbackNameStrategies.UnknownFileTypeExtension}", itemA.FileName);
            Assert.AreEqual($"task-b{FallbackNameStrategies.UnknownFileTypeExtension}", itemB.FileName);
        }

        private sealed class StubHeadResponseHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new ByteArrayContent([])
                };
                response.Content.Headers.ContentLength = 1024;
                return Task.FromResult(response);
            }
        }
    }
}
