using System.Net;
using System.Net.Http.Headers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Models;
using SuperDownload.Core.Requests;

namespace SuperDownload.Tests;

[TestClass]
public sealed class HttpHeadRequestTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _handler;
        private int _callCount;

        public List<(HttpMethod Method, Uri? Uri, RangeHeaderValue? Range)> RecordedRequests { get; } = [];

        public StubHttpMessageHandler(Func<HttpRequestMessage, int, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int idx = Interlocked.Increment(ref _callCount);
            RecordedRequests.Add((request.Method, request.RequestUri, request.Headers.Range));
            return Task.FromResult(_handler(request, idx));
        }
    }

    [TestMethod]
    public async Task GetHeadAsync_FollowsRelativeAndCrossSchemeRedirectsAndFlagsHttpsDowngrade()
    {
        using var handler = new StubHttpMessageHandler((req, step) =>
        {
            return step switch
            {
                1 => new HttpResponseMessage(HttpStatusCode.MovedPermanently)
                {
                    Headers = { Location = new Uri("/mirror/v2/file.bin", UriKind.Relative) }
                },
                2 => new HttpResponseMessage(HttpStatusCode.Found)
                {
                    Headers = { Location = new Uri("http://edge.example.com/downloads/release.tar.gz", UriKind.Absolute) }
                },
                _ => CreateFinalHeadOk(contentLength: 1024 * 1024, acceptRanges: "bytes")
            };
        });

        using var httpClient = new HttpClient(handler);
        var probe = new HttpHeadRequest(httpClient, maxRedirects: 5);

        HttpHeadRequestItem item = await probe.GetHeadAsync("https://origin.example.com/latest");

        Assert.IsTrue(item.IsSuccess);
        Assert.AreEqual("http://edge.example.com/downloads/release.tar.gz", item.FinalUrl);
        Assert.AreEqual(2, item.RedirectCount);
        Assert.IsTrue(item.HasHttpsToHttpDowngrade);
        Assert.AreEqual(1024L * 1024, item.ContentLength);
        Assert.IsTrue(item.SupportsRange);
        Assert.AreEqual("https://origin.example.com/mirror/v2/file.bin", item.RedirectHops[0].ToUrl);
    }

    [TestMethod]
    public async Task GetHeadAsync_ExceedingMaxRedirects_ReturnsRedirectError()
    {
        using var handler = new StubHttpMessageHandler((req, step) => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri($"https://loop.example.com/hop/{step}", UriKind.Absolute) }
        });

        using var httpClient = new HttpClient(handler);
        var probe = new HttpHeadRequest(httpClient, maxRedirects: 3);

        HttpHeadRequestItem item = await probe.GetHeadAsync("https://loop.example.com/start");

        Assert.IsFalse(item.IsSuccess);
        Assert.IsFalse(item.IsDownloadable);
        Assert.AreEqual(DownloadErrorCategory.RedirectError, item.ErrorCategory);
        Assert.AreEqual(3, item.RedirectCount);
    }

    [DataTestMethod]
    [DataRow(HttpStatusCode.BadRequest)]
    [DataRow(HttpStatusCode.Forbidden)]
    [DataRow(HttpStatusCode.NotFound)]
    [DataRow(HttpStatusCode.MethodNotAllowed)]
    [DataRow(HttpStatusCode.NotImplemented)]
    public async Task GetHeadAsync_HeadRejectedOrMissed_FallsBackToGetRangeZeroZero(HttpStatusCode rejectStatus)
    {
        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                return new HttpResponseMessage(rejectStatus);
            }

            var partial = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent([0x01])
            };
            partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, 0, 50_000_000);
            partial.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            partial.Content.Headers.ContentDisposition = ContentDispositionHeaderValue.Parse(
                "attachment; filename=\"fallback.bin\"");
            return partial;
        });

        using var httpClient = new HttpClient(handler);
        var probe = new HttpHeadRequest(httpClient);

        HttpHeadRequestItem item = await probe.GetHeadAsync("https://s3.example.com/signed-object");

        Assert.IsTrue(item.IsSuccess);
        Assert.IsTrue(item.SupportsRange);
        Assert.AreEqual(50_000_000L, item.ContentLength);
        Assert.AreEqual("fallback.bin", item.FileName);
        Assert.AreEqual(2, handler.RecordedRequests.Count);
        Assert.AreEqual(HttpMethod.Head, handler.RecordedRequests[0].Method);
        Assert.AreEqual(HttpMethod.Get, handler.RecordedRequests[1].Method);
        Assert.AreEqual(0L, handler.RecordedRequests[1].Range?.Ranges.First().From);
        Assert.AreEqual(0L, handler.RecordedRequests[1].Range?.Ranges.First().To);
    }

    [TestMethod]
    public async Task GetHeadAsync_HeadAndFallbackGetBothReturn404_ReportsNotFoundFailure()
    {
        using var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var httpClient = new HttpClient(handler);
        var probe = new HttpHeadRequest(httpClient);

        HttpHeadRequestItem item = await probe.GetHeadAsync("https://cdn.example.com/missing.exe");

        Assert.IsFalse(item.IsSuccess);
        Assert.IsFalse(item.IsDownloadable);
        Assert.AreEqual(HttpStatusCode.NotFound, item.HttpStatusCode);
        Assert.AreEqual(DownloadErrorCategory.FatalClientError, item.ErrorCategory);
        Assert.AreEqual(2, handler.RecordedRequests.Count);
        Assert.AreEqual(HttpMethod.Head, handler.RecordedRequests[0].Method);
        Assert.AreEqual(HttpMethod.Get, handler.RecordedRequests[1].Method);
    }

    [TestMethod]
    public async Task GetHeadAsync_ExtractsRfc5987FileNameStarAndSanitizesInvalidChars()
    {
        using var handler = new StubHttpMessageHandler((_, _) =>
        {
            var resp = CreateFinalHeadOk(contentLength: 2048, acceptRanges: "bytes");
            resp.Content.Headers.TryAddWithoutValidation(
                "Content-Disposition",
                "attachment; filename=\"ascii.bin\"; filename*=UTF-8''report%3A2026%3Ffinal.zip");
            return resp;
        });

        using var httpClient = new HttpClient(handler);
        var probe = new HttpHeadRequest(httpClient);

        HttpHeadRequestItem item = await probe.GetHeadAsync("https://cdn.example.com/download?id=42");

        Assert.IsTrue(item.IsSuccess);
        Assert.IsNotNull(item.FileName);
        Assert.IsFalse(item.FileName.Contains(':'), $"Invalid char ':' was not sanitized: {item.FileName}");
        Assert.IsFalse(item.FileName.Contains('?'), $"Invalid char '?' was not sanitized: {item.FileName}");
        StringAssert.EndsWith(item.FileName, ".zip");
    }

    [TestMethod]
    public async Task GetHeadAsync_204NoContent_ReturnsProtocolViolation()
    {
        using var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var httpClient = new HttpClient(handler);
        var probe = new HttpHeadRequest(httpClient);

        HttpHeadRequestItem item = await probe.GetHeadAsync("https://cdn.example.com/empty");

        Assert.IsFalse(item.IsSuccess);
        Assert.IsFalse(item.IsDownloadable);
        Assert.AreEqual(DownloadErrorCategory.ProtocolViolation, item.ErrorCategory);
    }

    private static HttpResponseMessage CreateFinalHeadOk(long contentLength, string acceptRanges)
    {
        var resp = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([])
        };
        resp.Headers.AcceptRanges.Add(acceptRanges);
        resp.Content.Headers.ContentLength = contentLength;
        resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return resp;
    }
}
