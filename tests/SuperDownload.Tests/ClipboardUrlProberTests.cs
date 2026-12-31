using System.Net;
using System.Net.Http.Headers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.Tests;

[TestClass]
public sealed class ClipboardUrlProberTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public List<HttpMethod> RecordedMethods { get; } = [];

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
            : this((req, _) => Task.FromResult(handler(req)))
        {
        }

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RecordedMethods.Add(request.Method);
            return _handler(request, cancellationToken);
        }
    }

    [DataTestMethod]
    [DataRow("https://example.com/archive.zip", true, "https://example.com/archive.zip")]
    [DataRow("  http://cdn.example.org/file.iso\r\n", true, "http://cdn.example.org/file.iso")]
    [DataRow("ftp://example.com/file.zip", false, "")]
    [DataRow("not a url at all", false, "")]
    [DataRow("https://example.com/a.zip https://example.com/b.zip", false, "")]
    [DataRow("https://example.com/a.zip\nsecond line", false, "")]
    [DataRow("", false, "")]
    [DataRow("   ", false, "")]
    public void TryExtractSingleHttpUrl_ValidatesExpectedInputs(string raw, bool expectedValid, string expectedUrl)
    {
        bool actual = ClipboardUrlProber.TryExtractSingleHttpUrl(raw, out string url);
        Assert.AreEqual(expectedValid, actual);
        Assert.AreEqual(expectedUrl, url);
    }

    [TestMethod]
    public void TryExtractSingleHttpUrl_RejectsOverlyLongUrl()
    {
        string huge = "https://example.com/" + new string('a', 4100);
        Assert.IsFalse(ClipboardUrlProber.TryExtractSingleHttpUrl(huge, out string url));
        Assert.AreEqual(string.Empty, url);
    }

    [TestMethod]
    public async Task IsDownloadableAsync_SendsHeadRequestAndReturnsTrueForBinaryContent()
    {
        using var handler = new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([])
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            resp.Content.Headers.ContentLength = 1024;
            return resp;
        });

        using var client = new HttpClient(handler);
        bool result = await ClipboardUrlProber.IsDownloadableAsync(client, "https://example.com/app.zip");

        Assert.IsTrue(result);
        Assert.AreEqual(1, handler.RecordedMethods.Count);
        Assert.AreEqual(HttpMethod.Head, handler.RecordedMethods[0]);
    }

    [TestMethod]
    public async Task IsDownloadableAsync_ReturnsFalseForHtmlWebpageWithoutAttachment()
    {
        using var handler = new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([])
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
            return resp;
        });

        using var client = new HttpClient(handler);
        bool result = await ClipboardUrlProber.IsDownloadableAsync(client, "https://example.com/index.html");

        Assert.IsFalse(result);
    }

    [TestMethod]
    public async Task IsDownloadableAsync_ReturnsTrueForHtmlWithAttachmentDisposition()
    {
        using var handler = new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([])
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
            resp.Content.Headers.ContentDisposition = ContentDispositionHeaderValue.Parse("attachment; filename=\"report.html\"");
            return resp;
        });

        using var client = new HttpClient(handler);
        bool result = await ClipboardUrlProber.IsDownloadableAsync(client, "https://example.com/download");

        Assert.IsTrue(result);
    }

    [DataTestMethod]
    [DataRow(HttpStatusCode.NoContent)]
    [DataRow(HttpStatusCode.NotFound)]
    [DataRow(HttpStatusCode.MethodNotAllowed)]
    [DataRow(HttpStatusCode.InternalServerError)]
    public async Task IsDownloadableAsync_ReturnsFalseForNonDownloadableStatusCodes(HttpStatusCode statusCode)
    {
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(statusCode));
        using var client = new HttpClient(handler);

        bool result = await ClipboardUrlProber.IsDownloadableAsync(client, "https://example.com/file.bin");

        Assert.IsFalse(result);
    }

    [TestMethod]
    public async Task IsDownloadableAsync_ReturnsFalseOnTimeoutOrException()
    {
        using var handler = new StubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var client = new HttpClient(handler);
        bool result = await ClipboardUrlProber.IsDownloadableAsync(
            client,
            "https://example.com/slow.bin",
            timeout: TimeSpan.FromMilliseconds(80));

        Assert.IsFalse(result);
    }

    [TestMethod]
    public void TryApplyPendingPrefill_InsertsUrlWhenBufferEmptyAndUserHasNotEdited()
    {
        var buffer = new List<char>();
        int cursor = 0;
        bool applied = false;
        Task<string?> prefillTask = Task.FromResult<string?>("https://example.com/file.tar.gz");

        bool changed = DownloadCenterTaskBar.TryApplyPendingPrefill(
            prefillTask,
            ref applied,
            userEditedInput: false,
            buffer,
            ref cursor);

        Assert.IsTrue(changed);
        Assert.IsTrue(applied);
        Assert.AreEqual("https://example.com/file.tar.gz", new string(buffer.ToArray()));
        Assert.AreEqual(buffer.Count, cursor);

        // Second call should not re-apply
        bool second = DownloadCenterTaskBar.TryApplyPendingPrefill(
            prefillTask,
            ref applied,
            userEditedInput: false,
            buffer,
            ref cursor);
        Assert.IsFalse(second);
    }

    [TestMethod]
    public void TryApplyPendingPrefill_DoesNotOverwriteWhenUserEditedInput()
    {
        var buffer = new List<char>("abc");
        int cursor = 3;
        bool applied = false;
        Task<string?> prefillTask = Task.FromResult<string?>("https://example.com/file.tar.gz");

        bool changed = DownloadCenterTaskBar.TryApplyPendingPrefill(
            prefillTask,
            ref applied,
            userEditedInput: true,
            buffer,
            ref cursor);

        Assert.IsFalse(changed);
        Assert.IsTrue(applied);
        Assert.AreEqual("abc", new string(buffer.ToArray()));
    }

    [TestMethod]
    public void TryCompletePendingPrefill_ReturnsTrueWhenProbeCompletesWithNullSoInputUnlocks()
    {
        var buffer = new List<char>();
        int cursor = 0;
        bool applied = false;
        Task<string?> prefillTask = Task.FromResult<string?>(null);

        bool completedNow = DownloadCenterTaskBar.TryCompletePendingPrefill(
            prefillTask,
            ref applied,
            userEditedInput: false,
            buffer,
            ref cursor);

        Assert.IsTrue(completedNow);
        Assert.IsTrue(applied);
        Assert.AreEqual(0, buffer.Count);
        Assert.AreEqual(0, cursor);

        // Subsequent polls return false
        bool second = DownloadCenterTaskBar.TryCompletePendingPrefill(
            prefillTask,
            ref applied,
            userEditedInput: false,
            buffer,
            ref cursor);
        Assert.IsFalse(second);
    }

    [TestMethod]
    public void StartupClipboardPrivacyNotice_MatchesRequestedChineseTextAndColor()
    {
        var zhStrings = ConsoleStrings.FromLanguage("zh-cn");
        Assert.AreEqual(
            "隐私与安全性: 我们刚才读取了一次剪切板，以用于探测复制的内容是否为目标下载任务的 URL。",
            zhStrings.StartupClipboardPrivacyNotice);
        Assert.AreEqual("正在探测此URL...", zhStrings.StartupClipboardProbingPrompt);
        Assert.AreEqual("请键入、粘贴，或", zhStrings.DownloadCenterPromptPrefix);
        Assert.AreEqual("使用右键粘贴", zhStrings.DownloadCenterPromptRightClickHighlight);
        Assert.IsTrue(zhStrings.DownloadCenterPrompt.StartsWith("请键入、粘贴，或使用右键粘贴可下载的URL", StringComparison.Ordinal));

        Assert.AreEqual(new Rgb(31, 41, 55), UIColors.DarkSlateBlueBg);

        IReadOnlyList<string> wideLines = DownloadCenterTaskBar.BuildFooterNoticeLines(zhStrings.StartupClipboardPrivacyNotice, 120);
        Assert.AreEqual(1, wideLines.Count);

        IReadOnlyList<string> narrowLines = DownloadCenterTaskBar.BuildFooterNoticeLines(zhStrings.StartupClipboardPrivacyNotice, 60);
        Assert.IsTrue(narrowLines.Count >= 2);
    }

    [TestMethod]
    public void BuildHtopItems_ShowsClearButtonOnlyWhenInputHasContent()
    {
        var items = new[]
        {
            new HtopTaskBarItem("Ctrl+V", "粘贴", DownloadCenterAction.Paste),
            new HtopTaskBarItem("Alt+A", "关于", DownloadCenterAction.OpenAbout),
            new HtopTaskBarItem("Esc", "清空", DownloadCenterAction.ClearInput)
        };

        HtopItem[] withoutContent = DownloadCenterTaskBar.BuildHtopItems(items, hasInputContent: false);
        Assert.AreEqual(2, withoutContent.Length);
        Assert.IsFalse(withoutContent.Any(i => i.Label == "清空"));

        HtopItem[] withContent = DownloadCenterTaskBar.BuildHtopItems(items, hasInputContent: true);
        Assert.AreEqual(3, withContent.Length);
        Assert.AreEqual("Esc", withContent[2].Key);
        Assert.AreEqual("清空", withContent[2].Label);
        Assert.AreEqual("2", withContent[2].ActionId);
    }
}
