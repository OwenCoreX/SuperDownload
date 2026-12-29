using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Engine;

namespace SuperDownload.Tests;

[TestClass]
public sealed class MirrorSourceManagerTests
{
    [TestMethod]
    public void Constructor_DeduplicatesTrimsAndTracksHasMirrors()
    {
        var single = new MirrorSourceManager("  https://primary.example.com/a.bin  ", ["https://primary.example.com/a.bin", " ", null!]);
        Assert.IsFalse(single.HasMirrors);
        Assert.AreEqual(1, single.AllUrls.Count);
        Assert.AreEqual("https://primary.example.com/a.bin", single.AllUrls[0]);

        var multi = new MirrorSourceManager(
            "https://primary.example.com/a.bin",
            ["https://m1.example.com/a.bin", "https://m1.example.com/a.bin", " https://m2.example.com/a.bin "]);
        Assert.IsTrue(multi.HasMirrors);
        Assert.AreEqual(3, multi.AllUrls.Count);
        Assert.AreEqual("https://m2.example.com/a.bin", multi.AllUrls[2]);
    }

    [TestMethod]
    public void AcquireUrl_ColdStartDistributesEvenlyAcrossMirrorsByInFlightCount()
    {
        var manager = new MirrorSourceManager(
            "https://p.example.com/f.bin",
            ["https://m1.example.com/f.bin", "https://m2.example.com/f.bin"]);

        string u1 = manager.AcquireUrl();
        string u2 = manager.AcquireUrl();
        string u3 = manager.AcquireUrl();

        // All 3 distinct URLs should be leased once each before any gets a 2nd lease
        CollectionAssert.AreEquivalent(
            new[] { "https://p.example.com/f.bin", "https://m1.example.com/f.bin", "https://m2.example.com/f.bin" },
            new[] { u1, u2, u3 });
    }

    [TestMethod]
    public void SelectBestUrl_PrefersFasterEmaMirrorAndBalancesByInFlightScore()
    {
        const string primary = "https://p.example.com/f.bin";
        const string fastMirror = "https://fast.example.com/f.bin";
        var manager = new MirrorSourceManager(primary, [fastMirror]);

        // Record speed samples: primary = 2 MB/s, fastMirror = 20 MB/s
        Assert.AreEqual(primary, manager.AcquireUrl());
        manager.ReleaseUrl(primary, bytesTransferred: 2_000_000, elapsed: TimeSpan.FromSeconds(1), succeeded: true);

        Assert.AreEqual(fastMirror, manager.AcquireUrl(excludeUrl: primary));
        manager.ReleaseUrl(fastMirror, bytesTransferred: 20_000_000, elapsed: TimeSpan.FromSeconds(1), succeeded: true);

        // fastMirror score = 20M / 1 > primary 2M / 1
        Assert.AreEqual(fastMirror, manager.SelectBestUrl());

        // Even with 1 lease in flight, fastMirror (20M / 2 = 10M) still beats idle primary (2M / 1 = 2M)
        Assert.AreEqual(fastMirror, manager.AcquireUrl());
        Assert.AreEqual(fastMirror, manager.SelectBestUrl());

        // Excluding fastMirror routes cleanly to primary
        Assert.AreEqual(primary, manager.SelectBestUrl(excludeUrl: fastMirror));
    }

    [TestMethod]
    public void ReleaseUrl_FailureAndRateLimitCooldown_RoutesAwayToHealthySibling()
    {
        const string primary = "https://p.example.com/f.bin";
        const string mirror = "https://m.example.com/f.bin";
        var manager = new MirrorSourceManager(primary, [mirror]);

        // Primary fails -> enters 5s cooldown
        string leased = manager.AcquireUrl();
        Assert.AreEqual(primary, leased);
        manager.ReleaseUrl(primary, bytesTransferred: 0, elapsed: TimeSpan.FromMilliseconds(200), succeeded: false);

        // Next selection must avoid cooling-down primary and pick mirror
        Assert.AreEqual(mirror, manager.SelectBestUrl());

        // Even if mirror is excluded, Tier 2 prefers healthy mirror over cooling-down primary
        Assert.AreEqual(mirror, manager.SelectBestUrl(excludeUrl: mirror));
    }

    [TestMethod]
    public void SelectBestUrl_AllSourcesCoolingDown_PicksSoonestExpiringNonExcludedSource()
    {
        const string primary = "https://p.example.com/f.bin";
        const string mirror1 = "https://m1.example.com/f.bin";
        const string mirror2 = "https://m2.example.com/f.bin";
        var manager = new MirrorSourceManager(primary, [mirror1, mirror2]);

        // Put primary on 10s rate-limit cooldown, mirror1 on 5s failure cooldown, mirror2 on 10s rate-limit cooldown
        manager.AcquireUrl();
        manager.ReleaseUrl(primary, 0, TimeSpan.FromMilliseconds(50), succeeded: false, isRateLimited: true);

        manager.AcquireUrl(excludeUrl: primary);
        manager.ReleaseUrl(mirror1, 0, TimeSpan.FromMilliseconds(50), succeeded: false, isRateLimited: false);

        manager.AcquireUrl(excludeUrl: mirror1);
        manager.ReleaseUrl(mirror2, 0, TimeSpan.FromMilliseconds(50), succeeded: false, isRateLimited: true);

        // Tier 3: all cooling down -> mirror1 has shortest cooldown (5s vs 10s)
        Assert.AreEqual(mirror1, manager.SelectBestUrl());

        // Excluding mirror1 picks primary (earlier 10s cooldown than mirror2)
        Assert.AreEqual(primary, manager.SelectBestUrl(excludeUrl: mirror1));
    }

    [TestMethod]
    public void GetHealthSnapshot_TracksAvailableAndCoolingDownMirrors()
    {
        const string primary = "https://p.example.com/f.bin";
        const string mirror1 = "https://m1.example.com/f.bin";
        const string mirror2 = "https://m2.example.com/f.bin";
        var manager = new MirrorSourceManager(primary, [mirror1, mirror2]);

        Assert.AreEqual((3, 3), manager.GetHealthSnapshot());

        manager.AcquireUrl();
        manager.ReleaseUrl(primary, 0, TimeSpan.FromMilliseconds(50), succeeded: false, isRateLimited: true);
        Assert.AreEqual((2, 3), manager.GetHealthSnapshot());

        manager.AcquireUrl();
        manager.ReleaseUrl(mirror1, 0, TimeSpan.FromMilliseconds(50), succeeded: false, isRateLimited: false);
        Assert.AreEqual((1, 3), manager.GetHealthSnapshot());
    }
}
