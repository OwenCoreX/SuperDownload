using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.Core.Strings;

namespace SuperDownload.Tests
{
    [TestClass]
    [DoNotParallelize]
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
                Assert.AreEqual(FallbackNameMode.ShortGuid, FallbackNameStrategies.CurrentMode);
                Assert.AreEqual("download", FallbackNameStrategies.CustomName);

                string jsonc = File.ReadAllText(created.FilePath);
                StringAssert.Contains(jsonc, "\"fallbackNameMode\": \"short-guid\"");
                StringAssert.Contains(jsonc, "\"fallbackCustomName\": \"download\"");
                StringAssert.Contains(jsonc, FallbackNameStrategies.UnknownFileTypeExtension);
            }
            finally
            {
                FallbackNameStrategies.CurrentMode = FallbackNameMode.ShortGuid;
                FallbackNameStrategies.CustomName = "download";
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [TestMethod]
        public void Settings_FallbackNameOptions_RoundTripAndSyncStrategies()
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

                Assert.AreEqual(FallbackNameMode.Custom, FallbackNameStrategies.CurrentMode);
                Assert.AreEqual("my-archive", FallbackNameStrategies.CustomName);
                Assert.AreEqual($"my-archive{FallbackNameStrategies.UnknownFileTypeExtension}", FallbackNameStrategies.Default());

                // Reset static state before reloading from disk to verify LoadOrCreate restores it.
                FallbackNameStrategies.CurrentMode = FallbackNameMode.ShortGuid;
                FallbackNameStrategies.CustomName = "download";

                SettingsLoadResult reloaded = ConsoleSettingsManager.LoadOrCreate(tempDir);
                Assert.IsFalse(reloaded.WasCreated);
                Assert.AreEqual("custom", reloaded.Settings.FallbackNameMode);
                Assert.AreEqual("my-archive", reloaded.Settings.FallbackCustomName);
                Assert.AreEqual(FallbackNameMode.Custom, FallbackNameStrategies.CurrentMode);
                Assert.AreEqual("my-archive", FallbackNameStrategies.CustomName);
            }
            finally
            {
                FallbackNameStrategies.CurrentMode = FallbackNameMode.ShortGuid;
                FallbackNameStrategies.CustomName = "download";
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
    }
}
