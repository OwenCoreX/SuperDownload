using System;
using System.Collections.Generic;
using System.Text;

namespace SuperDownload.Core.Helpers;

/// <summary>
/// Masks signed query parameters and embedded URL credentials for safe UI display
/// so temporary tokens and signatures are not exposed in screenshots.
/// 对 URL 中的签名查询参数与内嵌凭据进行打码脱敏展示，避免在截图或界面回显中泄露临时凭据。
/// </summary>
public static class UrlCredentialMasker
{
    public const string MaskToken = "***";

    private static readonly HashSet<string> SensitiveParamNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "sig",
        "sign",
        "signature",
        "hmac",
        "q-signature",
        "q-ak",
        "auth",
        "auth_key",
        "authorization",
        "tempauth",
        "temp_url_sig",
        "token",
        "access_token",
        "auth_token",
        "id_token",
        "refresh_token",
        "session_token",
        "security_token",
        "security-token",
        "apikey",
        "api_key",
        "api-key",
        "key-pair-id",
        "secret",
        "client_secret",
        "password",
        "passwd",
        "pwd",
        "credential",
        "accesskeyid",
        "awsaccesskeyid",
        "ossaccesskeyid",
        "googleaccessid",
        "x-amz-signature",
        "x-amz-credential",
        "x-amz-security-token",
        "x-oss-signature",
        "x-oss-credential",
        "x-oss-security-token",
        "x-cos-signature",
        "x-cos-security-token",
        "x-goog-signature",
        "x-goog-credential",
        "x-obs-signature",
        "x-obs-security-token",
        "jwt",
        "ticket",
        "sas"
    };

    private static readonly string[] SensitiveParamSuffixes =
    [
        "-signature",
        "_signature",
        "-credential",
        "_credential",
        "-security-token",
        "_security_token",
        "-token",
        "_token",
        "-secret",
        "_secret",
        "-access-key",
        "_access_key",
        "-accesskeyid",
        "_accesskeyid",
        "-sig",
        "_sig",
        "-apikey",
        "_apikey",
        "-api-key",
        "_api_key"
    ];

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="parameterName"/> represents a sensitive credential or signature parameter.
    /// 判断查询参数名是否属于签名、令牌或临时凭据等敏感参数。
    /// </summary>
    public static bool IsSensitiveParameterName(string? parameterName)
    {
        if (string.IsNullOrWhiteSpace(parameterName))
        {
            return false;
        }

        string normalized = parameterName.Trim();
        if (SensitiveParamNames.Contains(normalized))
        {
            return true;
        }

        foreach (string suffix in SensitiveParamSuffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Masks embedded userinfo credentials and sensitive/signed query parameters in <paramref name="url"/> for display,
    /// leaving the underlying URL shape and non-sensitive parameters intact.
    /// 将 <paramref name="url"/> 中的内嵌账号密码与签名/令牌查询参数替换为打码占位符，保留非敏感结构用于界面展示。
    /// </summary>
    public static string MaskSensitiveUrl(string? url)
    {
        return MaskSensitiveUrl(url, out _);
    }

    /// <summary>
    /// Masks embedded userinfo credentials and sensitive/signed query parameters in <paramref name="url"/> for display,
    /// reporting via <paramref name="wasMasked"/> whether any redaction occurred.
    /// 将 <paramref name="url"/> 中的内嵌账号密码与签名/令牌查询参数替换为打码占位符，并通过 <paramref name="wasMasked"/> 返回是否发生了脱敏。
    /// </summary>
    public static string MaskSensitiveUrl(string? url, out bool wasMasked)
    {
        wasMasked = false;
        if (string.IsNullOrWhiteSpace(url))
        {
            return url ?? string.Empty;
        }

        int fragmentIndex = url.IndexOf('#');
        string withoutFragment = fragmentIndex >= 0 ? url[..fragmentIndex] : url;
        string fragmentPart = fragmentIndex >= 0 ? url[fragmentIndex..] : string.Empty;

        int queryIndex = withoutFragment.IndexOf('?');
        string basePart = queryIndex >= 0 ? withoutFragment[..queryIndex] : withoutFragment;
        string queryPart = queryIndex >= 0 ? withoutFragment[(queryIndex + 1)..] : string.Empty;

        string maskedBase = MaskAuthorityUserInfo(basePart, out bool userInfoMasked);
        if (userInfoMasked)
        {
            wasMasked = true;
        }

        if (queryIndex < 0)
        {
            return wasMasked ? maskedBase + fragmentPart : url;
        }

        string maskedQuery = MaskQueryString(queryPart, out bool queryMasked);
        if (queryMasked)
        {
            wasMasked = true;
        }

        return wasMasked ? $"{maskedBase}?{maskedQuery}{fragmentPart}" : url;
    }

    private static string MaskAuthorityUserInfo(string baseUrl, out bool masked)
    {
        masked = false;
        int schemeEnd = baseUrl.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
        {
            return baseUrl;
        }

        int authorityStart = schemeEnd + 3;
        int pathStart = baseUrl.IndexOf('/', authorityStart);
        int authorityEnd = pathStart >= 0 ? pathStart : baseUrl.Length;
        string authority = baseUrl[authorityStart..authorityEnd];

        int atIndex = authority.LastIndexOf('@');
        if (atIndex < 0)
        {
            return baseUrl;
        }

        string userInfo = authority[..atIndex];
        string hostPort = authority[(atIndex + 1)..];
        int colonIndex = userInfo.IndexOf(':');
        string maskedUserInfo = colonIndex >= 0
            ? $"{MaskToken}:{MaskToken}"
            : MaskToken;

        masked = true;
        return $"{baseUrl[..authorityStart]}{maskedUserInfo}@{hostPort}{baseUrl[authorityEnd..]}";
    }

    private static string MaskQueryString(string query, out bool masked)
    {
        masked = false;
        if (string.IsNullOrEmpty(query))
        {
            return query;
        }

        string[] segments = query.Split('&');
        var sb = new StringBuilder(query.Length);

        for (int i = 0; i < segments.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('&');
            }

            string segment = segments[i];
            int eqIndex = segment.IndexOf('=');
            string rawKey = eqIndex >= 0 ? segment[..eqIndex] : segment;
            string decodedKey = SafeUnescape(rawKey);

            if (IsSensitiveParameterName(rawKey) || IsSensitiveParameterName(decodedKey))
            {
                masked = true;
                sb.Append(rawKey);
                if (eqIndex >= 0)
                {
                    sb.Append('=').Append(MaskToken);
                }
            }
            else
            {
                sb.Append(segment);
            }
        }

        return masked ? sb.ToString() : query;
    }

    private static string SafeUnescape(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch
        {
            return value;
        }
    }
}
