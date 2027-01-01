using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public class ErrorAdvisorTests
{
    [TestMethod]
    public void DescribeProbeFailure_404WithEmptyKeyPairId_ReportsIncompleteSignedUrlAdvice()
    {
        var probe = new HttpHeadRequestItem
        {
            Url = "https://download.jetbrains.com/rider/JetBrains.Rider.exe",
            FinalUrl = "https://download-cdn.clf.jetbrains.com.cn/rider/JetBrains.Rider.exe?Expires=1798874501&Signature=abc&Key-Pair-Id=",
            HttpStatusCode = HttpStatusCode.NotFound,
            ErrorCategory = DownloadErrorCategory.FatalClientError,
            ErrorMessage = "[Probe] HTTP 404 Not Found: remote file does not exist."
        };
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");

        ErrorAdvice advice = ErrorAdvisor.DescribeProbeFailure(probe, zh);

        Assert.AreEqual(zh.ErrTitleSignedUrlIncomplete(404), advice.Title);
        Assert.IsTrue(advice.Reasons.Any(r => r.Contains("Key-Pair-Id=", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void DescribeProbeFailure_404WithCompleteUrl_ReportsStandardNotFoundAdvice()
    {
        var probe = new HttpHeadRequestItem
        {
            Url = "https://example.com/missing.exe",
            FinalUrl = "https://example.com/missing.exe",
            HttpStatusCode = HttpStatusCode.NotFound,
            ErrorCategory = DownloadErrorCategory.FatalClientError,
            ErrorMessage = "[Probe] HTTP 404 Not Found: remote file does not exist."
        };
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");

        ErrorAdvice advice = ErrorAdvisor.DescribeProbeFailure(probe, zh);

        Assert.AreEqual(zh.ErrTitleNotFound, advice.Title);
    }

    [TestMethod]
    public void ConfirmScreenRenderState_DefaultsExpandedToTrue()
    {
        var state = new ConfirmScreen.RenderState();

        Assert.IsTrue(state.Expanded);
    }
}
