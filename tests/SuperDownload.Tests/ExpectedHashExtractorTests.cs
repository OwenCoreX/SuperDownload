using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class ExpectedHashExtractorTests
{
    private static readonly string SampleMd5Hex = "0123456789abcdef0123456789abcdef";
    private static readonly string SampleSha1Hex = new('b', 40);
    private static readonly string SampleSha256Hex = new('c', 64);
    private static readonly string SampleSha512Hex = new('d', 128);

    private static string HexToBase64(string hex) =>
        Convert.ToBase64String(Convert.FromHexString(hex));

    [TestMethod]
    public void TryExtractFromUrl_PrefersStrongestAlgorithmAndHandlesGenericKeys()
    {
        // Multiple hash params -> SHA256 beats MD5
        string multiUrl = $"https://dl.example.com/app.zip?md5={SampleMd5Hex}&sha256={SampleSha256Hex.ToUpperInvariant()}";
        ExpectedHashInfo? best = ExpectedHashExtractor.TryExtractFromUrl(multiUrl);
        Assert.IsNotNull(best);
        Assert.AreEqual("SHA256", best.Algorithm);
        Assert.AreEqual(SampleSha256Hex, best.HexValue);
        Assert.AreEqual("URL", best.Source);

        // Generic key with prefixed algorithm (?checksum=sha1:...)
        string prefixedUrl = $"https://dl.example.com/app.zip?checksum=sha1:{SampleSha1Hex}";
        ExpectedHashInfo? prefixed = ExpectedHashExtractor.TryExtractFromUrl(prefixedUrl);
        Assert.IsNotNull(prefixed);
        Assert.AreEqual("SHA1", prefixed.Algorithm);
        Assert.AreEqual(SampleSha1Hex, prefixed.HexValue);

        // Generic key with 8-char hex must NOT be misclassified as CRC32 (avoids false positives on short IDs)
        ExpectedHashInfo? shortId = ExpectedHashExtractor.TryExtractFromUrl("https://dl.example.com/app.zip?hash=deadbeef");
        Assert.IsNull(shortId);
    }

    [TestMethod]
    public void TryExtractFromHeaders_FollowsPriorityOrderAndDecodesRfc9530ReprDigest()
    {
        string sha256B64 = HexToBase64(SampleSha256Hex);
        string md5B64 = HexToBase64(SampleMd5Hex);

        // Repr-Digest (RFC 9530) takes highest priority over Digest, Content-MD5, and ETag
        var probe = new HttpHeadRequestItem
        {
            ReprDigestHeader = $"md5=:{md5B64}:, sha-256=:{sha256B64}:",
            DigestHeader = $"MD5={md5B64}",
            ContentMd5 = md5B64,
            ETag = $"\"{SampleMd5Hex}\""
        };

        ExpectedHashInfo? fromRepr = ExpectedHashExtractor.TryExtractFromHeaders(probe);
        Assert.IsNotNull(fromRepr);
        Assert.AreEqual("SHA256", fromRepr.Algorithm);
        Assert.AreEqual(SampleSha256Hex, fromRepr.HexValue);
        Assert.AreEqual("Repr-Digest", fromRepr.Source);

        // Digest (RFC 3230) fallback when Repr-Digest absent
        var digestProbe = new HttpHeadRequestItem
        {
            DigestHeader = $"SHA-512={HexToBase64(SampleSha512Hex)}",
            ContentMd5 = md5B64
        };
        ExpectedHashInfo? fromDigest = ExpectedHashExtractor.TryExtractFromHeaders(digestProbe);
        Assert.IsNotNull(fromDigest);
        Assert.AreEqual("SHA512", fromDigest.Algorithm);
        Assert.AreEqual(SampleSha512Hex, fromDigest.HexValue);
        Assert.AreEqual("Digest", fromDigest.Source);

        // Content-MD5 Base64 decoding
        var contentMd5Probe = new HttpHeadRequestItem { ContentMd5 = md5B64 };
        ExpectedHashInfo? fromContentMd5 = ExpectedHashExtractor.TryExtractFromHeaders(contentMd5Probe);
        Assert.IsNotNull(fromContentMd5);
        Assert.AreEqual("MD5", fromContentMd5.Algorithm);
        Assert.AreEqual(SampleMd5Hex, fromContentMd5.HexValue);
        Assert.AreEqual("Content-MD5", fromContentMd5.Source);

        // Cloud metadata headers (COS / OSS) hex format
        var cosProbe = new HttpHeadRequestItem { CosMetaMd5 = SampleMd5Hex.ToUpperInvariant() };
        ExpectedHashInfo? fromCos = ExpectedHashExtractor.TryExtractFromHeaders(cosProbe);
        Assert.IsNotNull(fromCos);
        Assert.AreEqual("x-cos-meta-md5", fromCos.Source);
        Assert.AreEqual(SampleMd5Hex, fromCos.HexValue);
    }

    [TestMethod]
    public void TryExtractFromHeaders_ETagAcceptsStrong32HexOnlyAndRejectsWeakOrMultipart()
    {
        var strongProbe = new HttpHeadRequestItem { ETag = $"\"{SampleMd5Hex.ToUpperInvariant()}\"" };
        ExpectedHashInfo? strong = ExpectedHashExtractor.TryExtractFromHeaders(strongProbe);
        Assert.IsNotNull(strong);
        Assert.AreEqual("MD5", strong.Algorithm);
        Assert.AreEqual(SampleMd5Hex, strong.HexValue);
        Assert.AreEqual("ETag", strong.Source);

        // Weak ETag W/"..." must be rejected
        var weakProbe = new HttpHeadRequestItem { ETag = $"W/\"{SampleMd5Hex}\"" };
        Assert.IsNull(ExpectedHashExtractor.TryExtractFromHeaders(weakProbe));

        // S3/OSS multipart ETag "<md5>-<parts>" must be rejected
        var multipartProbe = new HttpHeadRequestItem { ETag = $"\"{SampleMd5Hex}-5\"" };
        Assert.IsNull(ExpectedHashExtractor.TryExtractFromHeaders(multipartProbe));
    }

    [TestMethod]
    public void TryParseUserInput_SupportsPrefixedAndBareHexIncludingCrc32()
    {
        ExpectedHashInfo? prefixed = ExpectedHashExtractor.TryParseUserInput($"SHA-256:{SampleSha256Hex.ToUpperInvariant()}");
        Assert.IsNotNull(prefixed);
        Assert.AreEqual("SHA256", prefixed.Algorithm);
        Assert.AreEqual(SampleSha256Hex, prefixed.HexValue);
        Assert.AreEqual("User", prefixed.Source);

        ExpectedHashInfo? equalsFmt = ExpectedHashExtractor.TryParseUserInput($"md5={SampleMd5Hex}");
        Assert.IsNotNull(equalsFmt);
        Assert.AreEqual("MD5", equalsFmt.Algorithm);

        // Bare 8-char CRC32 is allowed for explicit user input
        ExpectedHashInfo? crc32 = ExpectedHashExtractor.TryParseUserInput("DEADBEEF");
        Assert.IsNotNull(crc32);
        Assert.AreEqual("CRC32", crc32.Algorithm);
        Assert.AreEqual("deadbeef", crc32.HexValue);

        // Wrong length for declared algorithm or non-hex -> null
        Assert.IsNull(ExpectedHashExtractor.TryParseUserInput($"sha256:{SampleMd5Hex}"));
        Assert.IsNull(ExpectedHashExtractor.TryParseUserInput("zzzzzzzz"));
    }

    [TestMethod]
    public void Verify_MatchesCaseInsensitivelyAndHandlesMismatchOrMissingExpected()
    {
        var computed = new List<HashResult>
        {
            new("SHA-256", SampleSha256Hex.ToUpperInvariant(), Supported: true),
            new("MD5", SampleMd5Hex, Supported: true)
        };

        // No expected hash
        HashVerificationResult noExpected = ExpectedHashExtractor.Verify(null, computed);
        Assert.IsFalse(noExpected.HasExpected);
        Assert.IsFalse(noExpected.IsMatch);

        // Matching algorithm (normalized SHA256 == SHA-256) and hex (case-insensitive)
        var expectedMatch = new ExpectedHashInfo("SHA256", SampleSha256Hex, "User");
        HashVerificationResult matched = ExpectedHashExtractor.Verify(expectedMatch, computed);
        Assert.IsTrue(matched.HasExpected);
        Assert.IsTrue(matched.IsMatch);
        Assert.IsNotNull(matched.Actual);

        // Mismatching hex
        var expectedMismatch = new ExpectedHashInfo("SHA256", new string('f', 64), "User");
        HashVerificationResult mismatched = ExpectedHashExtractor.Verify(expectedMismatch, computed);
        Assert.IsTrue(mismatched.HasExpected);
        Assert.IsFalse(mismatched.IsMatch);
    }
}
