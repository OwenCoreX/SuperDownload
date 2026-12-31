using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Updates;

namespace SuperDownload.Tests;

[TestClass]
public sealed class SemVerAndAppVersionTests
{
    [TestMethod]
    public void TryParse_ValidSemVer20Strings_ParsesComponents()
    {
        Assert.IsTrue(SemVerVersion.TryParse("v1.2.3", out SemVerVersion v1));
        Assert.AreEqual(1, v1.Major);
        Assert.AreEqual(2, v1.Minor);
        Assert.AreEqual(3, v1.Patch);
        Assert.IsNull(v1.PreRelease);
        Assert.IsNull(v1.BuildMetadata);
        Assert.IsFalse(v1.IsPreRelease);
        Assert.AreEqual("1.2.3", v1.ToString());
        Assert.AreEqual("v1.2.3", v1.ToDisplayString());

        Assert.IsTrue(SemVerVersion.TryParse("V2.0.1-rc.1+build.42", out SemVerVersion v2));
        Assert.AreEqual(2, v2.Major);
        Assert.AreEqual(0, v2.Minor);
        Assert.AreEqual(1, v2.Patch);
        Assert.AreEqual("rc.1", v2.PreRelease);
        Assert.AreEqual("build.42", v2.BuildMetadata);
        Assert.IsTrue(v2.IsPreRelease);
        Assert.AreEqual("2.0.1-rc.1", v2.ToString());
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("1.2")]
    [DataRow("1.2.3.4")]
    [DataRow("01.2.3")]
    [DataRow("1.2.3-")]
    [DataRow("1.2.3+")]
    [DataRow("1.2.3-alpha..1")]
    [DataRow("abc")]
    public void TryParse_InvalidStrings_ReturnsFalse(string? input)
    {
        Assert.IsFalse(SemVerVersion.TryParse(input, out _));
    }

    [TestMethod]
    public void CompareTo_FollowsSemVer20PrecedenceRules()
    {
        var alpha = SemVerVersion.Parse("1.2.0-alpha");
        var alpha1 = SemVerVersion.Parse("1.2.0-alpha.1");
        var alphaBeta = SemVerVersion.Parse("1.2.0-alpha.beta");
        var beta = SemVerVersion.Parse("1.2.0-beta");
        var beta2 = SemVerVersion.Parse("1.2.0-beta.2");
        var beta11 = SemVerVersion.Parse("1.2.0-beta.11");
        var rc1 = SemVerVersion.Parse("1.2.0-rc.1");
        var release = SemVerVersion.Parse("1.2.0");
        var releaseWithBuild = SemVerVersion.Parse("1.2.0+commit.abc123");

        Assert.IsTrue(alpha < alpha1);
        Assert.IsTrue(alpha1 < alphaBeta);
        Assert.IsTrue(alphaBeta < beta);
        Assert.IsTrue(beta < beta2);
        Assert.IsTrue(beta2 < beta11); // numeric comparison: 2 < 11
        Assert.IsTrue(beta11 < rc1);
        Assert.IsTrue(rc1 < release);

        // Numeric pre-release identifier < non-numeric identifier
        Assert.IsTrue(SemVerVersion.Parse("1.0.0-1") < SemVerVersion.Parse("1.0.0-alpha"));

        // Build metadata ignored in comparison and equality
        Assert.AreEqual(0, release.CompareTo(releaseWithBuild));
        Assert.AreEqual(release, releaseWithBuild);
    }

    [TestMethod]
    public void AppVersionResolver_PrefersInjectedInformationalVersion_AndIgnoresBuildMetadataForComparison()
    {
        SemVerVersion current = AppVersionResolver.ResolveCurrentVersionFromInputs(
            informationalVersion: "1.3.0-rc.1+sha.deadbeef",
            fallbackVersionNumber: "1.1.0",
            fallbackVersion: "1.1.0+xxx");

        Assert.AreEqual(SemVerVersion.Parse("1.3.0-rc.1"), current);
        Assert.AreEqual("sha.deadbeef", current.BuildMetadata);
        Assert.AreEqual(
            "v1.3.0-rc.1+sha.deadbeef",
            AppVersionResolver.ResolveDisplayVersionFromInputs("1.3.0-rc.1+sha.deadbeef", "1.1.0", "1.1.0+xxx"));
    }

    [TestMethod]
    public void AppVersionResolver_FallsBackToConfigData_WhenInformationalVersionIsDefaultOrEmpty()
    {
        SemVerVersion fromNull = AppVersionResolver.ResolveCurrentVersionFromInputs(null, "1.1.0", "1.1.0+xxx");
        Assert.AreEqual(SemVerVersion.Parse("1.1.0"), fromNull);

        SemVerVersion fromSdkDefault = AppVersionResolver.ResolveCurrentVersionFromInputs("1.0.0+abc123", "1.1.0", "1.1.0+xxx");
        Assert.AreEqual(SemVerVersion.Parse("1.1.0"), fromSdkDefault);

        string display = AppVersionResolver.ResolveDisplayVersionFromInputs("1.0.0+abc123", "1.1.0", "1.1.0+xxx");
        Assert.AreEqual("v1.1.0+xxx", display);
    }
}
