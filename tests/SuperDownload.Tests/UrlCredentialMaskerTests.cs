using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class UrlCredentialMaskerTests
{
    private static string Flatten(IReadOnlyList<ColoredSegment> line) =>
        string.Concat(line.Select(s => s.Text));

    [TestMethod]
    public void MaskSensitiveUrl_MasksAwsS3PresignedParamsAndPreservesNonSensitiveParams()
    {
        const string signedUrl =
            "https://bucket.s3.amazonaws.com/releases/app.tar.gz?X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20270101%2Fus-east-1%2Fs3%2Faws4_request&X-Amz-Date=20270101T000000Z&X-Amz-Expires=300&X-Amz-SignedHeaders=host&X-Amz-Security-Token=FwoGZXIvYXdzSECRETTOKEN&X-Amz-Signature=9f86d081884c7d659a2feaa0c55ad015";

        string masked = UrlCredentialMasker.MaskSensitiveUrl(signedUrl, out bool wasMasked);

        Assert.IsTrue(wasMasked);
        StringAssert.Contains(masked, "X-Amz-Algorithm=AWS4-HMAC-SHA256");
        StringAssert.Contains(masked, "X-Amz-Expires=300");
        StringAssert.Contains(masked, "X-Amz-Credential=***");
        StringAssert.Contains(masked, "X-Amz-Security-Token=***");
        StringAssert.Contains(masked, "X-Amz-Signature=***");
        Assert.IsFalse(masked.Contains("AKIAIOSFODNN7EXAMPLE"));
        Assert.IsFalse(masked.Contains("FwoGZXIvYXdzSECRETTOKEN"));
        Assert.IsFalse(masked.Contains("9f86d081884c7d659a2feaa0c55ad015"));
    }

    [TestMethod]
    public void MaskSensitiveUrl_MasksOssCosAzureGcsAndUserInfo()
    {
        string oss = UrlCredentialMasker.MaskSensitiveUrl(
            "https://oss.example.com/a.zip?OSSAccessKeyId=LTAI5tSecretId&Expires=1800000000&Signature=AbCdEf123456%3D%3D&x-oss-security-token=CAISsecret");
        Assert.IsFalse(oss.Contains("LTAI5tSecretId"));
        Assert.IsFalse(oss.Contains("AbCdEf123456"));
        Assert.IsFalse(oss.Contains("CAISsecret"));
        StringAssert.Contains(oss, "Expires=1800000000");

        string cos = UrlCredentialMasker.MaskSensitiveUrl(
            "https://cos.example.com/b.iso?q-sign-algorithm=sha1&q-ak=AKIDSecret123&q-signature=deadbeef9999");
        Assert.IsFalse(cos.Contains("AKIDSecret123"));
        Assert.IsFalse(cos.Contains("deadbeef9999"));
        StringAssert.Contains(cos, "q-ak=***");
        StringAssert.Contains(cos, "q-signature=***");

        string azure = UrlCredentialMasker.MaskSensitiveUrl(
            "https://acct.blob.core.windows.net/c/file.bin?sv=2023-01-03&sp=r&sig=SuperSecretSasSig123%2Babc#frag");
        Assert.IsFalse(azure.Contains("SuperSecretSasSig123"));
        StringAssert.Contains(azure, "sig=***#frag");
        StringAssert.Contains(azure, "sv=2023-01-03");

        string userInfo = UrlCredentialMasker.MaskSensitiveUrl("https://alice:TopSecretPass@files.example.com/archive.zip?download=1");
        Assert.IsFalse(userInfo.Contains("alice"));
        Assert.IsFalse(userInfo.Contains("TopSecretPass"));
        StringAssert.StartsWith(userInfo, "https://***:***@files.example.com/archive.zip?download=1");
    }

    [TestMethod]
    public void MaskSensitiveUrl_LeavesNormalUrlsUntouched()
    {
        const string normal = "https://example.com/releases/v1.2.0/app.tar.gz?arch=linux-x64&format=tar.gz#top";
        string masked = UrlCredentialMasker.MaskSensitiveUrl(normal, out bool wasMasked);

        Assert.IsFalse(wasMasked);
        Assert.AreEqual(normal, masked);
    }

    [TestMethod]
    public void ConfirmScreen_MasksSignedUrlsAcrossMainViewAndDetailsView()
    {
        const string originUrl = "https://example.com/download?token=SECRET_ORIGIN_TOKEN_999&version=1.2";
        const string hopUrl = "https://auth.example.com/relay?auth_key=SECRET_HOP_KEY_888";
        const string finalUrl = "https://cdn.example.com/app.tar.gz?X-Amz-Signature=SECRET_FINAL_SIG_777&X-Amz-Expires=600";
        const string mirrorUrl = "https://mirror.example.com/app.tar.gz?sig=SECRET_MIRROR_SIG_666";

        var probe = new HttpHeadRequestItem
        {
            Url = originUrl,
            FinalUrl = finalUrl,
            IsSuccess = true,
            IsDownloadable = true,
            ContentLength = 1024 * 1024,
            HttpStatusCode = HttpStatusCode.OK,
            HttpStatusLine = "HTTP/1.1 200 OK",
            RedirectHops =
            [
                new HttpRedirectHop(302, originUrl, hopUrl, string.Empty, string.Empty),
                new HttpRedirectHop(302, hopUrl, finalUrl, string.Empty, string.Empty)
            ],
            ResponseHeaders =
            [
                new KeyValuePair<string, IReadOnlyList<string>>("Location", [finalUrl])
            ]
        };

        var state = new ConfirmScreen.RenderState
        {
            CurrentFileName = "app.tar.gz",
            CurrentSaveDirectory = "/downloads",
            Expanded = true,
            CurrentMirrors = [mirrorUrl]
        };

        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
        string mainText = string.Join(
            '\n',
            ConfirmScreen.BuildContentLines(
                probe,
                new ConsoleAppSettings(),
                zh,
                readOnlyFileName: false,
                readOnlySaveDirectory: false,
                resumeProgressPercent: null,
                estimatedChunkCount: 4,
                width: 120,
                state).Select(Flatten));

        Assert.IsFalse(mainText.Contains("SECRET_ORIGIN_TOKEN_999"));
        Assert.IsFalse(mainText.Contains("SECRET_HOP_KEY_888"));
        Assert.IsFalse(mainText.Contains("SECRET_FINAL_SIG_777"));
        Assert.IsFalse(mainText.Contains("SECRET_MIRROR_SIG_666"));
        StringAssert.Contains(mainText, "token=***");
        StringAssert.Contains(mainText, "X-Amz-Signature=***");
        StringAssert.Contains(mainText, "X-Amz-Expires=600");
        StringAssert.Contains(mainText, "sig=***");

        string detailsText = string.Join(
            '\n',
            ConfirmScreen.BuildDetailsContentLines(probe, zh, 120).Select(Flatten));

        Assert.IsFalse(detailsText.Contains("SECRET_FINAL_SIG_777"));
        StringAssert.Contains(detailsText, "X-Amz-Signature=***");

        // When MaskSensitiveData is toggled to false ("否"), raw signed parameters are shown.
        state.MaskSensitiveData = false;
        string unmaskedMainText = string.Join(
            '\n',
            ConfirmScreen.BuildContentLines(
                probe,
                new ConsoleAppSettings(),
                zh,
                readOnlyFileName: false,
                readOnlySaveDirectory: false,
                resumeProgressPercent: null,
                estimatedChunkCount: 4,
                width: 120,
                state).Select(Flatten));
        StringAssert.Contains(unmaskedMainText, "SECRET_ORIGIN_TOKEN_999");
        StringAssert.Contains(unmaskedMainText, "SECRET_FINAL_SIG_777");

        string unmaskedDetailsText = string.Join(
            '\n',
            ConfirmScreen.BuildDetailsContentLines(probe, zh, 120, maskSensitiveData: false).Select(Flatten));
        StringAssert.Contains(unmaskedDetailsText, "SECRET_FINAL_SIG_777");
    }

    [TestMethod]
    public void TaskbarMaskToggle_DefaultsToTrueAndRendersGreenYesAndRedNoAcrossHomeAndConfirm()
    {
        bool original = SensitiveDataDisplayState.IsMaskingEnabled;
        try
        {
            Assert.IsTrue(SensitiveDataDisplayState.IsMaskingEnabled);
            Assert.IsFalse(SensitiveDataDisplayState.Toggle());
            Assert.IsFalse(SensitiveDataDisplayState.IsMaskingEnabled);
            Assert.IsTrue(SensitiveDataDisplayState.Toggle());

            ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
            var homeItems = new[]
            {
                new HtopTaskBarItem("F6", zh.TaskBarMaskDataLabel, DownloadCenterAction.ToggleMaskSensitiveData, zh.TaskBarYes, zh.TaskBarNo),
                new HtopTaskBarItem("Ctrl+Q", zh.TaskBarQuitLabel, DownloadCenterAction.Quit)
            };

            HtopItem[] htopOn = DownloadCenterTaskBar.BuildHtopItems(homeItems, hasInputContent: false, maskSensitiveData: true);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> rowsOn = HtopBar.Layout(htopOn, 80, out IReadOnlyList<HtopHitbox> hitboxesOn);
            Assert.AreEqual(1, rowsOn.Count);
            Assert.AreEqual(2, hitboxesOn.Count);
            ColoredSegment yesSeg = rowsOn[0].Single(s => s.Text == " 是 ");
            Assert.AreEqual(ConsoleColor.Green, yesSeg.FallbackFg);
            Assert.AreEqual(ConsoleColor.Black, yesSeg.FallbackBg);
            Assert.AreEqual(new Rgb(74, 222, 128), yesSeg.Fg);
            Assert.AreEqual(new Rgb(10, 46, 24), yesSeg.Bg);

            HtopItem[] htopOff = DownloadCenterTaskBar.BuildHtopItems(homeItems, hasInputContent: false, maskSensitiveData: false);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> rowsOff = HtopBar.Layout(htopOff, 80, out _);
            ColoredSegment noSeg = rowsOff[0].Single(s => s.Text == " 否 ");
            Assert.AreEqual(ConsoleColor.Red, noSeg.FallbackFg);
            Assert.AreEqual(ConsoleColor.Black, noSeg.FallbackBg);
            Assert.AreEqual(new Rgb(255, 92, 92), noSeg.Fg);
            Assert.AreEqual(new Rgb(56, 12, 12), noSeg.Bg);

            var probe = new HttpHeadRequestItem { IsSuccess = true, IsDownloadable = true };
            var confirmState = new ConfirmScreen.RenderState
            {
                CurrentSaveDirectory = "/downloads",
                MaskSensitiveData = true
            };
            List<HtopItem> confirmBarOn = ConfirmScreen.BuildBarItems(probe, false, false, confirmState, zh);
            HtopItem toggleItemOn = confirmBarOn.Single(i => i.ActionId == "toggle_mask_data");
            Assert.AreEqual(" 是 ", toggleItemOn.SuffixText);
            Assert.AreEqual(ConsoleColor.Green, toggleItemOn.SuffixFallbackFg);

            confirmState.MaskSensitiveData = false;
            confirmState.IsViewingDetails = true;
            List<HtopItem> detailsBarOff = ConfirmScreen.BuildBarItems(probe, false, false, confirmState, zh);
            HtopItem toggleItemOff = detailsBarOff.Single(i => i.ActionId == "toggle_mask_data");
            Assert.AreEqual(" 否 ", toggleItemOff.SuffixText);
            Assert.AreEqual(ConsoleColor.Red, toggleItemOff.SuffixFallbackFg);
        }
        finally
        {
            SensitiveDataDisplayState.IsMaskingEnabled = original;
        }
    }
}
