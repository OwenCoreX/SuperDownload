namespace SuperDownload.Core.Models
{
    public sealed record ExpectedHashInfo(string Algorithm, string HexValue, string Source);

    public sealed record HashVerificationResult(
        bool HasExpected,
        bool IsMatch,
        ExpectedHashInfo? Expected,
        SuperDownload.Core.Helpers.HashResult? Actual);
}
