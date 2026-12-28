using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class RetryPolicyHelperTests
{
    #region Item 14: HTTP Status Classification & Structured Exception Mapping

    [TestMethod]
    public void CreateHttpStatusException_429WithRetryAfter_ReturnsRateLimitedException()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(12));

        DownloadException ex = RetryPolicyHelper.CreateHttpStatusException(response, "Chunk #1");

        Assert.IsInstanceOfType<RateLimitedException>(ex);
        Assert.AreEqual(DownloadErrorCategory.RateLimited, ex.Category);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, ex.StatusCode);
        Assert.IsTrue(ex.IsRetryable);
        Assert.AreEqual(TimeSpan.FromSeconds(12), ex.RetryAfter);
        Assert.IsTrue(RetryPolicyHelper.IsTransientStatusCode(HttpStatusCode.TooManyRequests));
    }

    [DataTestMethod]
    [DataRow(412)]
    [DataRow(416)]
    public void CreateHttpStatusException_412And416_ReturnsResourceChangedException(int statusCode)
    {
        var code = (HttpStatusCode)statusCode;
        using var response = new HttpResponseMessage(code);

        DownloadException ex = RetryPolicyHelper.CreateHttpStatusException(response);

        Assert.IsInstanceOfType<ResourceChangedException>(ex);
        Assert.AreEqual(DownloadErrorCategory.ResourceChanged, ex.Category);
        Assert.AreEqual(code, ex.StatusCode);
        Assert.IsFalse(ex.IsRetryable);
        Assert.IsFalse(RetryPolicyHelper.IsTransientStatusCode(code));
    }

    [DataTestMethod]
    [DataRow(408)]
    [DataRow(421)]
    [DataRow(425)]
    [DataRow(499)]
    [DataRow(500)]
    [DataRow(502)]
    [DataRow(503)]
    [DataRow(504)]
    [DataRow(520)]
    [DataRow(522)]
    [DataRow(524)]
    [DataRow(530)]
    [DataRow(600)]
    [DataRow(618)]
    [DataRow(699)]
    public void CreateHttpStatusException_TransientServerAndEdgeCodes_MapToRetryableServerTransient(int statusCode)
    {
        var code = (HttpStatusCode)statusCode;
        using var response = new HttpResponseMessage(code);

        DownloadException ex = RetryPolicyHelper.CreateHttpStatusException(response);

        Assert.AreEqual(DownloadErrorCategory.ServerTransient, ex.Category);
        Assert.AreEqual(code, ex.StatusCode);
        Assert.IsTrue(ex.IsRetryable);
        Assert.IsTrue(RetryPolicyHelper.IsTransientStatusCode(code));
    }

    [DataTestMethod]
    [DataRow(525)]
    [DataRow(526)]
    public void CreateHttpStatusException_CloudflareOriginSslErrors_MapToNonRetryableTlsError(int statusCode)
    {
        var code = (HttpStatusCode)statusCode;
        using var response = new HttpResponseMessage(code);

        DownloadException ex = RetryPolicyHelper.CreateHttpStatusException(response);

        Assert.AreEqual(DownloadErrorCategory.TlsCertificateError, ex.Category);
        Assert.IsFalse(ex.IsRetryable);
        Assert.IsFalse(RetryPolicyHelper.IsTransientStatusCode(code));
    }

    [DataTestMethod]
    [DataRow(304, DownloadErrorCategory.ProtocolViolation)]
    [DataRow(301, DownloadErrorCategory.RedirectError)]
    [DataRow(302, DownloadErrorCategory.RedirectError)]
    [DataRow(307, DownloadErrorCategory.RedirectError)]
    [DataRow(308, DownloadErrorCategory.RedirectError)]
    [DataRow(400, DownloadErrorCategory.FatalClientError)]
    [DataRow(401, DownloadErrorCategory.FatalClientError)]
    [DataRow(403, DownloadErrorCategory.FatalClientError)]
    [DataRow(404, DownloadErrorCategory.FatalClientError)]
    [DataRow(405, DownloadErrorCategory.FatalClientError)]
    [DataRow(407, DownloadErrorCategory.FatalClientError)]
    [DataRow(410, DownloadErrorCategory.FatalClientError)]
    [DataRow(451, DownloadErrorCategory.FatalClientError)]
    [DataRow(501, DownloadErrorCategory.FatalClientError)]
    [DataRow(505, DownloadErrorCategory.FatalClientError)]
    [DataRow(509, DownloadErrorCategory.FatalClientError)]
    [DataRow(511, DownloadErrorCategory.FatalClientError)]
    public void CreateHttpStatusException_NonRetryableStatusCodes_MapToExpectedCategory(
        int statusCode,
        DownloadErrorCategory expectedCategory)
    {
        var code = (HttpStatusCode)statusCode;
        using var response = new HttpResponseMessage(code);

        DownloadException ex = RetryPolicyHelper.CreateHttpStatusException(response);

        Assert.AreEqual(expectedCategory, ex.Category);
        Assert.IsFalse(ex.IsRetryable);
        Assert.IsFalse(RetryPolicyHelper.IsTransientStatusCode(code));
    }

    #endregion

    #region Item 15: Transient Fault Detection, TLS Security Gate & HTTP/1.1 Fallback

    [TestMethod]
    public void ShouldRetryOnTransient_TlsCertificateErrors_AlwaysReturnFalseEvenWhenNested()
    {
        var directAuth = new AuthenticationException("Certificate expired");
        var nestedInIo = new IOException("TLS handshake failed", directAuth);
        var nestedInHttp = new HttpRequestException(
            HttpRequestError.SecureConnectionError,
            "SSL validation failed",
            inner: nestedInIo);

        Assert.IsTrue(RetryPolicyHelper.IsTlsCertificateError(directAuth));
        Assert.IsTrue(RetryPolicyHelper.IsTlsCertificateError(nestedInIo));
        Assert.IsTrue(RetryPolicyHelper.IsTlsCertificateError(nestedInHttp));

        Assert.IsFalse(RetryPolicyHelper.ShouldRetryOnTransient(directAuth));
        Assert.IsFalse(RetryPolicyHelper.ShouldRetryOnTransient(nestedInIo));
        Assert.IsFalse(RetryPolicyHelper.ShouldRetryOnTransient(nestedInHttp));
    }

    [TestMethod]
    public void ShouldRetryOnTransient_SecureConnectionErrorWithoutCertFailure_IsRetryable()
    {
        var transientTlsReset = new HttpRequestException(
            HttpRequestError.SecureConnectionError,
            "Connection reset during TLS handshake",
            inner: new IOException("TCP reset"));

        Assert.IsFalse(RetryPolicyHelper.IsTlsCertificateError(transientTlsReset));
        Assert.IsTrue(RetryPolicyHelper.ShouldRetryOnTransient(transientTlsReset));
    }

    [DataTestMethod]
    [DataRow(HttpRequestError.NameResolutionError, true)]
    [DataRow(HttpRequestError.ConnectionError, true)]
    [DataRow(HttpRequestError.ProxyTunnelError, true)]
    [DataRow(HttpRequestError.ResponseEnded, true)]
    [DataRow(HttpRequestError.HttpProtocolError, true)]
    [DataRow(HttpRequestError.VersionNegotiationError, true)]
    [DataRow(HttpRequestError.UserAuthenticationError, false)]
    [DataRow(HttpRequestError.ConfigurationLimitExceeded, false)]
    [DataRow(HttpRequestError.ExtendedConnectNotSupported, false)]
    [DataRow(HttpRequestError.InvalidResponse, false)]
    public void ShouldRetryOnTransient_HttpRequestErrorClassification_MatchesPolicy(
        HttpRequestError error,
        bool expectedRetryable)
    {
        var ex = new HttpRequestException(error, "test");

        Assert.AreEqual(expectedRetryable, RetryPolicyHelper.ShouldRetryOnTransient(ex));
    }

    [TestMethod]
    public void ShouldRetryOnTransient_IoTimeoutAndNonTransientExceptions()
    {
        Assert.IsTrue(RetryPolicyHelper.ShouldRetryOnTransient(new IOException("premature EOF")));
        Assert.IsTrue(RetryPolicyHelper.ShouldRetryOnTransient(new TimeoutException("read idle timeout")));
        Assert.IsFalse(RetryPolicyHelper.ShouldRetryOnTransient(new InvalidOperationException("bug")));
    }

    [TestMethod]
    public void IsHttp2EnhanceYourCalm_DetectsErrorCode0x0bDirectlyAndNested()
    {
        var enhanceYourCalm = new HttpProtocolException(0x0b, "ENHANCE_YOUR_CALM", innerException: null);
        var wrapped = new HttpRequestException(
            HttpRequestError.HttpProtocolError,
            "HTTP/2 throttled",
            inner: enhanceYourCalm);
        var otherProtoError = new HttpProtocolException(0x08, "CANCEL", innerException: null);

        Assert.IsTrue(RetryPolicyHelper.IsHttp2EnhanceYourCalm(enhanceYourCalm));
        Assert.IsTrue(RetryPolicyHelper.IsHttp2EnhanceYourCalm(wrapped));
        Assert.IsFalse(RetryPolicyHelper.IsHttp2EnhanceYourCalm(otherProtoError));
        Assert.IsFalse(RetryPolicyHelper.IsHttp2EnhanceYourCalm(new IOException("plain io")));
    }

    [TestMethod]
    public void ShouldFallbackToHttp11_IdentifiesProtocolAndMisdirectedErrorsOnly()
    {
        Assert.IsTrue(RetryPolicyHelper.ShouldFallbackToHttp11(
            new HttpProtocolException(0x08, "RST_STREAM", null)));
        Assert.IsTrue(RetryPolicyHelper.ShouldFallbackToHttp11(
            new HttpIOException(HttpRequestError.HttpProtocolError, "protocol error")));
        Assert.IsTrue(RetryPolicyHelper.ShouldFallbackToHttp11(
            new HttpRequestException(HttpRequestError.HttpProtocolError, "protocol error")));
        Assert.IsTrue(RetryPolicyHelper.ShouldFallbackToHttp11(
            new HttpRequestException(HttpRequestError.VersionNegotiationError, "h2 negotiation failed")));
        Assert.IsTrue(RetryPolicyHelper.ShouldFallbackToHttp11(
            new DownloadException(DownloadErrorCategory.ServerTransient, "421", HttpStatusCode.MisdirectedRequest, isRetryable: true)));

        Assert.IsFalse(RetryPolicyHelper.ShouldFallbackToHttp11(new TimeoutException("timeout")));
        Assert.IsFalse(RetryPolicyHelper.ShouldFallbackToHttp11(
            new HttpRequestException(HttpRequestError.ConnectionError, "conn refused")));
    }

    #endregion

    #region Item 16: ValidateChunkResponse Protocol & Consistency Checks

    private static HttpResponseMessage CreateValid206Response(
        long from = 1024,
        long to = 2047,
        long? totalLength = 10_000,
        string? contentType = "application/octet-stream",
        EntityTagHeaderValue? etag = null,
        DateTimeOffset? lastModified = null,
        string? contentEncoding = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(new byte[16])
        };
        response.Content.Headers.ContentRange = totalLength.HasValue
            ? new ContentRangeHeaderValue(from, to, totalLength.Value)
            : new ContentRangeHeaderValue(from, to);

        if (contentType != null)
        {
            response.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        }

        if (etag != null)
        {
            response.Headers.ETag = etag;
        }

        if (lastModified.HasValue)
        {
            response.Content.Headers.LastModified = lastModified.Value;
        }

        if (contentEncoding != null)
        {
            response.Content.Headers.ContentEncoding.Add(contentEncoding);
        }

        return response;
    }

    [TestMethod]
    public void ValidateChunkResponse_Valid206WithIdentityEncodingAndMatchingValidators_Succeeds()
    {
        var lm = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        using var response = CreateValid206Response(
            from: 1024,
            to: 2047,
            totalLength: 10_000,
            etag: new EntityTagHeaderValue("\"strong-v1\""),
            lastModified: lm,
            contentEncoding: "identity");

        RetryPolicyHelper.ValidateChunkResponse(
            response,
            chunkIndex: 1,
            requestedStart: 1024,
            expectedEtag: "\"strong-v1\"",
            expectedMimeType: "application/octet-stream",
            expectedTotalLength: 10_000,
            expectedLastModifiedUtc: lm.UtcDateTime);
    }

    [TestMethod]
    public void ValidateChunkResponse_200Ok_ThrowsRangeNotSupportedException()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK);

        Assert.ThrowsException<RangeNotSupportedException>(() =>
            RetryPolicyHelper.ValidateChunkResponse(response, chunkIndex: 0, requestedStart: 0));
    }

    [DataTestMethod]
    [DataRow(HttpStatusCode.NoContent)]
    [DataRow(HttpStatusCode.ResetContent)]
    [DataRow(HttpStatusCode.Created)]
    public void ValidateChunkResponse_UnexpectedSuccessStatus_ThrowsProtocolViolation(HttpStatusCode statusCode)
    {
        using var response = new HttpResponseMessage(statusCode);

        var ex = Assert.ThrowsException<DownloadException>(() =>
            RetryPolicyHelper.ValidateChunkResponse(response, chunkIndex: 0, requestedStart: 0));

        Assert.AreEqual(DownloadErrorCategory.ProtocolViolation, ex.Category);
        Assert.IsFalse(ex.IsRetryable);
    }

    [DataTestMethod]
    [DataRow("gzip")]
    [DataRow("br")]
    [DataRow("deflate")]
    public void ValidateChunkResponse_Compressed206_ThrowsRangeNotSupportedException(string encoding)
    {
        using var response = CreateValid206Response(contentEncoding: encoding);

        Assert.ThrowsException<RangeNotSupportedException>(() =>
            RetryPolicyHelper.ValidateChunkResponse(response, chunkIndex: 0, requestedStart: 1024));
    }

    [TestMethod]
    public void ValidateChunkResponse_MultipartByteranges_ThrowsProtocolViolation()
    {
        using var response = CreateValid206Response(contentType: "multipart/byteranges");

        var ex = Assert.ThrowsException<DownloadException>(() =>
            RetryPolicyHelper.ValidateChunkResponse(response, chunkIndex: 0, requestedStart: 1024));

        Assert.AreEqual(DownloadErrorCategory.ProtocolViolation, ex.Category);
    }

    [TestMethod]
    public void ValidateChunkResponse_MissingContentRange_ThrowsProtocolViolation()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(new byte[16])
        };

        var ex = Assert.ThrowsException<DownloadException>(() =>
            RetryPolicyHelper.ValidateChunkResponse(response, chunkIndex: 2, requestedStart: 1024));

        Assert.AreEqual(DownloadErrorCategory.ProtocolViolation, ex.Category);
    }

    [TestMethod]
    public void ValidateChunkResponse_ContentRangeStartMismatch_ThrowsProtocolViolation()
    {
        using var response = CreateValid206Response(from: 0, to: 1023);

        var ex = Assert.ThrowsException<DownloadException>(() =>
            RetryPolicyHelper.ValidateChunkResponse(response, chunkIndex: 2, requestedStart: 1024));

        Assert.AreEqual(DownloadErrorCategory.ProtocolViolation, ex.Category);
    }

    [TestMethod]
    public void ValidateChunkResponse_TotalLengthDrifted_ThrowsResourceChangedException()
    {
        using var response = CreateValid206Response(from: 1024, to: 2047, totalLength: 12_000);

        Assert.ThrowsException<ResourceChangedException>(() =>
            RetryPolicyHelper.ValidateChunkResponse(
                response,
                chunkIndex: 1,
                requestedStart: 1024,
                expectedTotalLength: 10_000));
    }

    [TestMethod]
    public void ValidateChunkResponse_HtmlHijackRejectedUnlessExpectedHtml()
    {
        using var hijacked = CreateValid206Response(contentType: "text/html");

        var ex = Assert.ThrowsException<DownloadException>(() =>
            RetryPolicyHelper.ValidateChunkResponse(
                hijacked,
                chunkIndex: 0,
                requestedStart: 1024,
                expectedMimeType: "application/zip"));
        Assert.AreEqual(DownloadErrorCategory.ProtocolViolation, ex.Category);

        // When the target file itself is HTML, text/html must be allowed.
        RetryPolicyHelper.ValidateChunkResponse(
            hijacked,
            chunkIndex: 0,
            requestedStart: 1024,
            expectedMimeType: "text/html");
    }

    [TestMethod]
    public void ValidateChunkResponse_StrongEtagMismatch_ThrowsResourceChangedException()
    {
        using var response = CreateValid206Response(etag: new EntityTagHeaderValue("\"v2\""));

        Assert.ThrowsException<ResourceChangedException>(() =>
            RetryPolicyHelper.ValidateChunkResponse(
                response,
                chunkIndex: 0,
                requestedStart: 1024,
                expectedEtag: "\"v1\""));
    }

    [TestMethod]
    public void ValidateChunkResponse_WeakEtagFallsBackToLastModifiedWithOneSecondTolerance()
    {
        var baseTime = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

        // Weak ETags differ, Last-Modified within 1s tolerance -> succeeds
        using var withinTolerance = CreateValid206Response(
            etag: new EntityTagHeaderValue("\"v2\"", isWeak: true),
            lastModified: new DateTimeOffset(baseTime.AddSeconds(1)));

        RetryPolicyHelper.ValidateChunkResponse(
            withinTolerance,
            chunkIndex: 0,
            requestedStart: 1024,
            expectedEtag: "W/\"v1\"",
            expectedLastModifiedUtc: baseTime);

        // Weak ETags differ, Last-Modified drifted by > 1s -> throws ResourceChangedException
        using var drifted = CreateValid206Response(
            etag: new EntityTagHeaderValue("\"v2\"", isWeak: true),
            lastModified: new DateTimeOffset(baseTime.AddSeconds(2)));

        Assert.ThrowsException<ResourceChangedException>(() =>
            RetryPolicyHelper.ValidateChunkResponse(
                drifted,
                chunkIndex: 0,
                requestedStart: 1024,
                expectedEtag: "W/\"v1\"",
                expectedLastModifiedUtc: baseTime));
    }

    #endregion
}
