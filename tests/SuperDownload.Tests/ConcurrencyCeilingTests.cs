using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class ConcurrencyCeilingTests
{
    [TestMethod]
    public async Task AutoMode_WithAutoCapZero_PreservesDefaultBehaviorUpTo64()
    {
        var option = new DownloadOption
        {
            Strategy = DownloadStrategy.Auto,
            AutoMaxConcurrencyCap = 0
        };

        await using var scheduler = new WorkerPoolScheduler(downloadOption: option);

        Assert.AreEqual(DownloadOption.MaxSupportedConcurrency, scheduler.GlobalConcurrencyLimit);
        Assert.AreEqual(64, scheduler.EffectiveConcurrencyCeiling);

        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 25,
            MetricLabel: "RTT"));

        Assert.AreEqual(DownloadStrategy.Aggressive, scheduler.EffectiveStrategy);
        Assert.AreEqual(16, scheduler.ConfiguredWorkers);
        Assert.AreEqual(64, scheduler.MaxAdaptiveWorkers);
        Assert.AreEqual(12, scheduler.EffectiveMaxWorkers); // Aggressive slow-start initial workers

        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.UltraAggressive,
            StrategySelectionRule.PrivateLanUltraLowLatency,
            EffectiveLatencyMs: 2,
            MetricLabel: "RTT"));

        Assert.AreEqual(DownloadStrategy.UltraAggressive, scheduler.EffectiveStrategy);
        Assert.AreEqual(32, scheduler.ConfiguredWorkers);
        Assert.AreEqual(64, scheduler.MaxAdaptiveWorkers);
        Assert.AreEqual(24, scheduler.EffectiveMaxWorkers); // UltraAggressive slow-start initial workers
    }

    [TestMethod]
    public async Task AutoMode_WithCap8_ClampsAggressiveAndUltraAggressiveTo8()
    {
        var option = new DownloadOption
        {
            Strategy = DownloadStrategy.Auto,
            AutoMaxConcurrencyCap = 8
        };

        await using var scheduler = new WorkerPoolScheduler(downloadOption: option);

        Assert.AreEqual(8, scheduler.EffectiveConcurrencyCeiling);

        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 20,
            MetricLabel: "RTT"));

        Assert.AreEqual(DownloadStrategy.Aggressive, scheduler.EffectiveStrategy);
        Assert.AreEqual(8, scheduler.ConfiguredWorkers);
        Assert.AreEqual(8, scheduler.MaxAdaptiveWorkers);
        Assert.AreEqual(8, scheduler.EffectiveMaxWorkers);

        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.UltraAggressive,
            StrategySelectionRule.PrivateLanUltraLowLatency,
            EffectiveLatencyMs: 1,
            MetricLabel: "RTT"));

        Assert.AreEqual(DownloadStrategy.UltraAggressive, scheduler.EffectiveStrategy);
        Assert.AreEqual(8, scheduler.ConfiguredWorkers);
        Assert.AreEqual(8, scheduler.MaxAdaptiveWorkers);
        Assert.AreEqual(8, scheduler.EffectiveMaxWorkers);
    }

    [TestMethod]
    public async Task CustomModeAndUserCap_ExceedingDefault64_AreHardClampedTo64()
    {
        var customOption = new DownloadOption
        {
            Strategy = DownloadStrategy.Custom,
            MaxDegreeOfParallelism = 128,
            EnableAdaptiveWorkers = true,
            MaxAdaptiveWorkers = 128,
            AutoMaxConcurrencyCap = 128
        };

        Assert.AreEqual(64, customOption.GetGlobalMaxConcurrencyLimit());
        Assert.AreEqual(64, customOption.GetEffectiveConcurrencyCeiling());

        await using var customScheduler = new WorkerPoolScheduler(downloadOption: customOption);
        Assert.AreEqual(64, customScheduler.GlobalConcurrencyLimit);
        Assert.AreEqual(64, customScheduler.EffectiveConcurrencyCeiling);
        Assert.AreEqual(64, customScheduler.ConfiguredWorkers);
        Assert.AreEqual(64, customScheduler.MaxAdaptiveWorkers);

        var autoHighCapOption = new DownloadOption
        {
            Strategy = DownloadStrategy.Auto,
            AutoMaxConcurrencyCap = 128
        };

        await using var autoScheduler = new WorkerPoolScheduler(downloadOption: autoHighCapOption);
        autoScheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.UltraAggressive,
            StrategySelectionRule.PrivateLanUltraLowLatency,
            EffectiveLatencyMs: 1,
            MetricLabel: "RTT"));

        Assert.AreEqual(64, autoScheduler.EffectiveConcurrencyCeiling);
        Assert.AreEqual(32, autoScheduler.ConfiguredWorkers);
        Assert.AreEqual(64, autoScheduler.MaxAdaptiveWorkers);
    }

    [TestMethod]
    public async Task CustomGlobalMaxConcurrencyLimit_OverridesDefault64InBothDirections()
    {
        // Lower global limit (e.g. 24) clamps even Auto + UltraAggressive and user cap 48
        var loweredOption = new DownloadOption
        {
            Strategy = DownloadStrategy.Auto,
            GlobalMaxConcurrencyLimit = 24,
            AutoMaxConcurrencyCap = 48
        };

        await using var loweredScheduler = new WorkerPoolScheduler(downloadOption: loweredOption);
        loweredScheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.UltraAggressive,
            StrategySelectionRule.PrivateLanUltraLowLatency,
            EffectiveLatencyMs: 1,
            MetricLabel: "RTT"));

        Assert.AreEqual(24, loweredScheduler.GlobalConcurrencyLimit);
        Assert.AreEqual(24, loweredScheduler.EffectiveConcurrencyCeiling);
        Assert.AreEqual(24, loweredScheduler.ConfiguredWorkers);
        Assert.AreEqual(24, loweredScheduler.MaxAdaptiveWorkers);

        // Raised global limit (e.g. 128) allows Custom mode to scale up to 128
        var raisedOption = new DownloadOption
        {
            Strategy = DownloadStrategy.Custom,
            GlobalMaxConcurrencyLimit = 128,
            MaxDegreeOfParallelism = 96,
            EnableAdaptiveWorkers = true,
            MaxAdaptiveWorkers = 128
        };

        await using var raisedScheduler = new WorkerPoolScheduler(downloadOption: raisedOption);
        Assert.AreEqual(128, raisedScheduler.GlobalConcurrencyLimit);
        Assert.AreEqual(128, raisedScheduler.EffectiveConcurrencyCeiling);
        Assert.AreEqual(96, raisedScheduler.ConfiguredWorkers);
        Assert.AreEqual(128, raisedScheduler.MaxAdaptiveWorkers);

        // Non-positive GlobalMaxConcurrencyLimit falls back to default 64
        var fallbackOption = new DownloadOption
        {
            GlobalMaxConcurrencyLimit = 0
        };
        Assert.AreEqual(64, fallbackOption.GetGlobalMaxConcurrencyLimit());
    }

    [TestMethod]
    public void ConsoleSettings_JsoncAutoAndGlobalLimit_RoundTripAndValidation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SuperDownload_Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // First-run generation writes "auto" for autoMaxConcurrencyCap and 64 for globalMaxConcurrencyLimit
            SettingsLoadResult created = ConsoleSettingsManager.LoadOrCreate(tempDir);
            Assert.IsTrue(created.WasCreated);
            Assert.AreEqual(0, created.Settings.Download.AutoMaxConcurrencyCap);
            Assert.AreEqual(64, created.Settings.Download.GlobalMaxConcurrencyLimit);

            string rawJsonc = File.ReadAllText(created.FilePath);
            StringAssert.Contains(rawJsonc, "\"autoMaxConcurrencyCap\": \"auto\"");
            StringAssert.Contains(rawJsonc, "\"globalMaxConcurrencyLimit\": 64");

            // Reloading the generated file parses "auto" back to 0 and globalMaxConcurrencyLimit to 64
            SettingsLoadResult reloaded = ConsoleSettingsManager.LoadOrCreate(tempDir);
            Assert.IsFalse(reloaded.WasCreated);
            Assert.IsNull(reloaded.WarningMessage);
            Assert.AreEqual(0, reloaded.Settings.Download.AutoMaxConcurrencyCap);
            Assert.AreEqual(64, reloaded.Settings.Download.GlobalMaxConcurrencyLimit);

            // Legacy numeric 0 in JSON still deserializes cleanly to 0 (auto)
            string legacyJson = """{"download":{"autoMaxConcurrencyCap":0,"globalMaxConcurrencyLimit":32}}""";
            ConsoleAppSettings? legacy = JsonSerializer.Deserialize<ConsoleAppSettings>(
                legacyJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            Assert.IsNotNull(legacy);
            Assert.AreEqual(0, legacy.Download.AutoMaxConcurrencyCap);
            Assert.AreEqual(32, legacy.Download.GlobalMaxConcurrencyLimit);

            // Saving numeric cap > globalLimit clamps to globalLimit on save & ToDownloadOption
            reloaded.Settings.Download.GlobalMaxConcurrencyLimit = 32;
            reloaded.Settings.Download.AutoMaxConcurrencyCap = 48;
            ConsoleSettingsManager.Save(reloaded.Settings, created.FilePath);

            string updatedJsonc = File.ReadAllText(created.FilePath);
            StringAssert.Contains(updatedJsonc, "\"autoMaxConcurrencyCap\": 32");
            StringAssert.Contains(updatedJsonc, "\"globalMaxConcurrencyLimit\": 32");

            DownloadOption mapped = reloaded.Settings.ToDownloadOption();
            Assert.AreEqual(32, mapped.GlobalMaxConcurrencyLimit);
            Assert.AreEqual(32, mapped.AutoMaxConcurrencyCap);
            Assert.AreEqual(32, mapped.GetEffectiveConcurrencyCeiling());
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup errors.
            }
        }
    }
}
