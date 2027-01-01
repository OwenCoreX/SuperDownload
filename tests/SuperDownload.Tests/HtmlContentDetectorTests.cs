using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Requests;
using SuperDownload.Core.Services;

namespace SuperDownload.Tests;

[TestClass]
public sealed class HtmlContentDetectorTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(responder(request));
        }
    }

    [DataTestMethod]
    [DataRow("text/html", true)]
    [DataRow("text/html; charset=utf-8", true)]
    [DataRow("APPLICATION/XHTML+XML; charset=UTF-8", true)]
    [DataRow("application/octet-stream", false)]
    [DataRow("text/plain", false)]
    [DataRow("", false)]
    [DataRow(null, false)]
    public void IsHtmlMimeType_DetectsHtmlMediaTypesCaseInsensitively(string? mimeType, bool expected)
    {
        Assert.AreEqual(expected, HtmlContentDetector.IsHtmlMimeType(mimeType));
    }

    [TestMethod]
    public void IsHtmlResponse_ReadsRawContentTypeFallback()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([])
        };
        response.Content.Headers.TryAddWithoutValidation("Content-Type", "text/html; charset=utf-8");

        Assert.IsTrue(HtmlContentDetector.IsHtmlResponse(response));
        Assert.AreEqual("text/html", HtmlContentDetector.GetMediaType(response));
    }

    [TestMethod]
    public void LooksLikeHtmlPayload_DetectsCommonHtmlAndAntiCrawlPages()
    {
        byte[] docTypePage = Encoding.UTF8.GetBytes("  \r\n<!DOCTYPE html><html><head><title>Just a moment...</title></head><body>Checking browser</body></html>");
        Assert.IsTrue(HtmlContentDetector.LooksLikeHtmlPayload(docTypePage));

        byte[] commentedPage = Encoding.UTF8.GetBytes("<!-- WAF challenge -->\n<html lang=\"en\"><body>Verify</body></html>");
        Assert.IsTrue(HtmlContentDetector.LooksLikeHtmlPayload(commentedPage));

        byte[] bomPage = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("<html><head><meta charset='utf-8'></head></html>")];
        Assert.IsTrue(HtmlContentDetector.LooksLikeHtmlPayload(bomPage));

        byte[] utf16LePage = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<!doctype html><html><body>OK</body></html>")];
        Assert.IsTrue(HtmlContentDetector.LooksLikeHtmlPayload(utf16LePage));

        byte[] jsChallenge = Encoding.UTF8.GetBytes("<script>window.location.href='/challenge';</script>");
        Assert.IsTrue(HtmlContentDetector.LooksLikeHtmlPayload(jsChallenge));
    }

    [TestMethod]
    public void LooksLikeHtmlPayload_DoesNotFalsePositiveOnBinaryOrNonHtmlFiles()
    {
        Assert.IsFalse(HtmlContentDetector.LooksLikeHtmlPayload([0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00])); // ZIP
        Assert.IsFalse(HtmlContentDetector.LooksLikeHtmlPayload([0x1F, 0x8B, 0x08, 0x00, 0x00, 0x00])); // GZIP
        Assert.IsFalse(HtmlContentDetector.LooksLikeHtmlPayload([0x7F, (byte)'E', (byte)'L', (byte)'F', 0x02, 0x01, 0x00])); // ELF
        Assert.IsFalse(HtmlContentDetector.LooksLikeHtmlPayload(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"10\" height=\"10\"/></svg>")));
        Assert.IsFalse(HtmlContentDetector.LooksLikeHtmlPayload(Encoding.UTF8.GetBytes("SHA256 (release.tar.gz) = abcdef123456")));
        Assert.IsFalse(HtmlContentDetector.LooksLikeHtmlPayload([]));
    }

    [TestMethod]
    public void IsHtmlFile_InspectsDiskFileSafely()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sd-html-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string htmlPath = Path.Combine(tempDir, "anti-crawl.bin");
            File.WriteAllText(htmlPath, "<!DOCTYPE html><html><head><title>Verify</title></head><body>Captcha</body></html>", Encoding.UTF8);
            Assert.IsTrue(HtmlContentDetector.IsHtmlFile(htmlPath));

            string binPath = Path.Combine(tempDir, "archive.tar.gz");
            File.WriteAllBytes(binPath, [0x1F, 0x8B, 0x08, 0x00, 0x00, 0x00, 0x01, 0x02]);
            Assert.IsFalse(HtmlContentDetector.IsHtmlFile(binPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task DownloadService_WhenServerSpoofsOctetStreamForHtmlAntiCrawlPage_CompletesWithHtmlWarningDiagnostic()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sd-dl-html-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string htmlBody = "<!DOCTYPE html><html><head><title>Security Verification</title></head><body>" +
                              new string('A', 4096) + "</body></html>";
            byte[] payloadBytes = Encoding.UTF8.GetBytes(htmlBody);

            using var handler = new StubHandler(req =>
            {
                if (req.Method == HttpMethod.Head)
                {
                    var headResp = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent([])
                    };
                    headResp.Content.Headers.ContentLength = payloadBytes.Length;
                    headResp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    return headResp;
                }

                var getResp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payloadBytes)
                };
                getResp.Content.Headers.ContentLength = payloadBytes.Length;
                getResp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                return getResp;
            });

            using var httpClient = new HttpClient(handler);
            var option = new DownloadOption
            {
                AutoProbeCompanionHash = false,
                AutoProbeMetalinkMirrors = false,
                EnableServerGeoLookup = false
            };

            await using var service = new DownloadService(option, httpClient: httpClient);
            var headRequest = new HttpHeadRequest(httpClient);
            HttpHeadRequestItem probe = await headRequest.GetHeadAsync("https://example.com/big-release.tar.gz");
            DownloadTask task = await service.PrepareTaskAsync(probe, tempDir);
            await service.StartAsync(task);

            Assert.AreEqual(DownloadState.Completed, task.State);
            Assert.IsTrue(task.IsHtmlContentDetected);
            Assert.IsTrue(service.Diagnostics.WarningCount >= 1);
            Assert.IsTrue(
                service.Diagnostics.Snapshot().Any(d =>
                    d.Severity == DiagnosticSeverity.Warning &&
                    d.Kind == DiagnosticKind.HtmlContentDetected));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task DownloadService_WhenProbeReturnsTextHtml_FlagsTaskAndEmitsWarningDiagnostic()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sd-dl-texthtml-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] payloadBytes = Encoding.UTF8.GetBytes("<html><body><h1>Please verify</h1></body></html>");

            using var handler = new StubHandler(req =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(req.Method == HttpMethod.Head ? [] : payloadBytes)
                };
                resp.Content.Headers.ContentLength = payloadBytes.Length;
                resp.Content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
                return resp;
            });

            using var httpClient = new HttpClient(handler);
            var option = new DownloadOption
            {
                AutoProbeCompanionHash = false,
                AutoProbeMetalinkMirrors = false,
                EnableServerGeoLookup = false
            };

            await using var service = new DownloadService(option, httpClient: httpClient);
            var headRequest = new HttpHeadRequest(httpClient);
            HttpHeadRequestItem probe = await headRequest.GetHeadAsync("https://example.com/verify");
            DownloadTask task = await service.PrepareTaskAsync(probe, tempDir);
            await service.StartAsync(task);

            Assert.AreEqual(DownloadState.Completed, task.State);
            Assert.IsTrue(task.IsHtmlContentDetected);
            Assert.IsTrue(
                service.Diagnostics.Snapshot().Any(d =>
                    d.Severity == DiagnosticSeverity.Warning &&
                    d.Kind == DiagnosticKind.HtmlContentDetected));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
