using System.Net;

namespace SuperDownload.Core.Models;

public class HttpHeadRequestItem
{
    public string? Url { get; init; }
    public bool IsDownloadable { get; init; }

    public string? MimeType { get; init; }
    public string? FileName { get; init; }

    public long? ContentLength { get; init; }
    public bool SupportsRange { get; init; }

    public string? ETag { get; init; }
    public DateTimeOffset? LastModified { get; init; }

    public bool IsSuccess { get; init; }
    public HttpStatusCode HttpStatusCode { get; init; }
    public int HttpStatusCodeInt => (int)HttpStatusCode;
    public string? ErrorMessage { get; init; }

    public string? HttpHeadersString { get; init; }
    public HttpResponseMessage? HttpRawResponseMessage { get; init; }

    public string FileSize => Helper.FileHelper.ToReadableFileSize(ContentLength, true);
    
}