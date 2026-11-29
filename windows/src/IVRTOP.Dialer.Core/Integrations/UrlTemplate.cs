using System.Text.RegularExpressions;

namespace IVRTOP.Dialer.Core.Integrations;

/// <summary>
/// CRM URL templates. Supported variables (all URL-encoded on expansion):
///   {caller}      remote party number (incoming) / our number (outgoing)
///   {callee}      dialed / destination number
///   {remote}      the other party, regardless of direction
///   {name}        caller display name if known
///   {callId}      SIP Call-ID
///   {account}     account display name
///   {accountUser} SIP username of the account
///   {direction}   in | out
///   {timestamp}   ISO-8601 UTC
/// Unknown variables are rejected at save time; secrets are never available as variables.
/// Only https URLs to explicitly allowed hosts are opened.
/// </summary>
public static partial class UrlTemplate
{
    public static readonly IReadOnlyList<string> Variables = ["caller", "callee", "remote", "name", "callId", "account", "accountUser", "direction", "timestamp"];

    [GeneratedRegex(@"\{([A-Za-z]+)\}")]
    private static partial Regex Placeholder();

    public static bool Validate(string template, IReadOnlyCollection<string> allowedHosts, out string? error)
    {
        error = null;
        foreach (Match m in Placeholder().Matches(template))
        {
            if (!Variables.Contains(m.Groups[1].Value)) { error = $"unknown-variable:{m.Groups[1].Value}"; return false; }
        }
        var probe = Placeholder().Replace(template, "x");
        if (!Uri.TryCreate(probe, UriKind.Absolute, out var uri)) { error = "malformed"; return false; }
        if (uri.Scheme != Uri.UriSchemeHttps) { error = "https-required"; return false; }
        if (!string.IsNullOrEmpty(uri.UserInfo)) { error = "userinfo-not-allowed"; return false; }
        if (!IsHostAllowed(uri.Host, allowedHosts)) { error = "host-not-allowed"; return false; }
        return true;
    }

    public static Uri? Expand(string template, IReadOnlyDictionary<string, string?> values, IReadOnlyCollection<string> allowedHosts)
    {
        if (!Validate(template, allowedHosts, out _)) return null;
        var result = Placeholder().Replace(template, m =>
            values.TryGetValue(m.Groups[1].Value, out var v) && v is not null ? Uri.EscapeDataString(v) : "");
        return Uri.TryCreate(result, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && IsHostAllowed(u.Host, allowedHosts) ? u : null;
    }

    public static bool IsHostAllowed(string host, IReadOnlyCollection<string> allowedHosts) =>
        allowedHosts.Any(h =>
            h.StartsWith("*.", StringComparison.Ordinal)
                ? host.EndsWith(h[1..], StringComparison.OrdinalIgnoreCase)
                : host.Equals(h, StringComparison.OrdinalIgnoreCase));
}
