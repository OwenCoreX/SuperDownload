namespace SuperDownload.Core.Models;

public sealed record HttpRedirectHop(
    int StatusCode,
    string FromUrl,
    string ToUrl,
    string RequestHeadersText,
    string ResponseHeadersText);
