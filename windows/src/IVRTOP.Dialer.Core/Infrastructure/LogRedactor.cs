using System.Text.RegularExpressions;

namespace IVRTOP.Dialer.Core.Infrastructure;

/// <summary>
/// Removes secrets from any text that may end up in a log file or a support bundle:
/// SIP digest responses, Authorization headers, passwords (incl. setup-link pass=), bearer tokens,
/// SRTP keys (a=crypto) and TURN credentials.
/// </summary>
public static partial class LogRedactor
{
    [GeneratedRegex(@"((?:Proxy-)?Authorization\s*:\s*\w+)\s+[^\r\n]*", RegexOptions.IgnoreCase)]
    private static partial Regex AuthHeader();

    [GeneratedRegex(@"(a=crypto:\d+\s+\S+\s+inline:)[^\s|]+", RegexOptions.IgnoreCase)]
    private static partial Regex SdpCrypto();

    // \d{0,2}: setup links number extra accounts (pass2=…pass10=), which must be redacted too.
    [GeneratedRegex(@"(""?(?:password|passwd|pass|pwd|secret|token|device_secret|deviceSecret|access_token|refresh_token|setupToken)\d{0,2}""?\s*[:=]\s*""?)[^""&\s,;}]+", RegexOptions.IgnoreCase)]
    private static partial Regex KeyValueSecret();

    [GeneratedRegex(@"(Bearer\s+)[A-Za-z0-9._~+/=-]+", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"([?&#](?:token|code|pass\d{0,2}|p\d{0,2}|cid)=)[^&\s]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlToken();

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        text = AuthHeader().Replace(text, "$1 [REDACTED]");
        text = SdpCrypto().Replace(text, "$1[REDACTED]");
        text = KeyValueSecret().Replace(text, "$1[REDACTED]");
        text = Bearer().Replace(text, "$1[REDACTED]");
        text = UrlToken().Replace(text, "$1[REDACTED]");
        return text;
    }
}
