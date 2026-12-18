using System.Text.RegularExpressions;
using System.Web;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Core.Activation;

/// <summary>Account details carried by a setup link. The password lives only in memory until it goes to DPAPI.</summary>
public sealed record SetupLinkData(
    string Domain,
    string Username,
    string Password,
    string? AuthUsername,
    string? DisplayName,
    SipTransport Transport,
    int? Port,
    string? OutboundProxy)
{
    public override string ToString() => $"{Username}@{Domain}"; // never prints the password
}

/// <summary>
/// Setup link with the SIP credentials inside it (no backend):
///   https://ivr.top/dialer/windows?user=101&amp;pass=SECRET
///   https://ivr.top/dialer/windows?user=101&amp;pass=A&amp;user2=102&amp;pass2=B        (several accounts, up to 10)
///   ivrtop-dialer://setup?user=101&amp;pass=SECRET                              (what the web page hands to the app)
/// Optional per account (suffix 2..10 for extra accounts): domain, name, auth, transport (auto|udp|tcp|tls), port, proxy.
/// Without "domain" the IVRTOP PBX domain <see cref="DefaultDomain"/> is used.
/// Every field is validated strictly; the app still asks the user to confirm before saving.
/// </summary>
public static partial class SetupLink
{
    private static readonly string[] DomainKeys = ["domain", "d", "server", "host"];

    /// <summary>IVRTOP PBX SIP domain used when the link has no "domain" parameter (confirmed by the owner 2026-11-26).</summary>
    public const string DefaultDomain = "sip.ivr.top";

    /// <summary>https hosts whose /dialer/windows links are setup links (also declared as AppUriHandler hosts in the MSIX manifest).</summary>
    public static readonly IReadOnlyList<string> WebHosts = ["ivr.top", "www.ivr.top"];
    public const string WebPath = "/dialer/windows";
    /// <summary>Setup-link paths accepted when pasted: the Windows one and the Mac one carry the same parameters (contracts/deep-links.md).</summary>
    public static readonly IReadOnlyList<string> WebPaths = [WebPath, "/dialer/mac"];
    public const int MaxAccountsPerLink = 10;

    [GeneratedRegex(@"^(?=.{1,253}$)(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)*[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?$")]
    private static partial Regex HostnameRegex();

    public static IReadOnlyDictionary<string, string> ReadParameters(string query)
    {
        var q = HttpUtility.ParseQueryString(query.TrimStart('?', '#'));
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in q.AllKeys)
            if (key is not null && q[key] is { } v) d[key] = v;
        return d;
    }

    public static bool IsWebSetupUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps
        && WebHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)
        && WebPaths.Contains(uri.AbsolutePath.TrimEnd('/'), StringComparer.OrdinalIgnoreCase);

    /// <summary>Accepts the https link, an ivrtop-dialer:// link, or a bare "user=..&amp;pass=.." string (pasted in the app).</summary>
    public static bool TryParseText(string? text, out IReadOnlyList<SetupLinkData> accounts, out string? error)
    {
        accounts = [];
        error = "bad-link";
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4096) return false;
        text = text.Trim();
        string query;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            if (!(IsWebSetupUri(uri) || uri.Scheme == ActivationParser.Scheme)) return false;
            query = uri.Query.Length > 1 ? uri.Query : uri.Fragment;
        }
        else if (text.Contains('=')) query = text;
        else return false;
        return TryParse(ReadParameters(query), out accounts, out error);
    }

    /// <summary>Parses 1..10 accounts: "user/pass" (+ optional fields), then "user2/pass2", "user3/pass3", ...</summary>
    public static bool TryParse(IReadOnlyDictionary<string, string> p, out IReadOnlyList<SetupLinkData> accounts, out string? error)
    {
        var list = new List<SetupLinkData>();
        accounts = list;
        for (var i = 1; i <= MaxAccountsPerLink; i++)
        {
            var suffix = i == 1 ? "" : i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!HasAny(p, suffix, "user", "u", "username")) { if (i == 1) { error = "missing-fields"; return false; } continue; }
            if (!TryParseOne(p, suffix, out var one, out error)) return false;
            if (list.Any(a => a.Username.Equals(one!.Username, StringComparison.OrdinalIgnoreCase) && a.Domain.Equals(one.Domain, StringComparison.OrdinalIgnoreCase)))
                continue; // same account twice in one link
            list.Add(one!);
        }
        error = null;
        return list.Count > 0;
    }

    private static bool HasAny(IReadOnlyDictionary<string, string> p, string suffix, params string[] keys) =>
        keys.Any(k => p.TryGetValue(k + suffix, out var v) && !string.IsNullOrWhiteSpace(v));

    private static bool TryParseOne(IReadOnlyDictionary<string, string> p, string s, out SetupLinkData? data, out string? error)
    {
        data = null;
        string? Get(params string[] keys)
        {
            foreach (var k in keys)
                if (p.TryGetValue(k + s, out var v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
            return null;
        }
        string? Raw(params string[] keys)
        {
            foreach (var k in keys)
                if (p.TryGetValue(k + s, out var v) && v.Length > 0) return v; // passwords are not trimmed
            return null;
        }

        // Own domain → otherwise the first account's domain (extra accounts) → otherwise the IVRTOP default.
        var domain = Get("domain", "d", "server", "host");
        if (domain is null && s.Length > 0)
            domain = DomainKeys
                .Select(k => p.TryGetValue(k, out var v) ? v?.Trim() : null)
                .FirstOrDefault(v => !string.IsNullOrEmpty(v));
        domain ??= DefaultDomain;
        var user = Get("user", "u", "username");
        var pass = Raw("pass", "p", "password");
        var auth = Get("auth", "a", "authuser");
        var name = Get("name", "n");
        var transportText = Get("transport", "t");
        var portText = Get("port");
        var proxy = Get("proxy");

        if (user is null || string.IsNullOrEmpty(pass)) { error = "missing-fields"; return false; }

        domain = domain.Replace("sip:", "", StringComparison.OrdinalIgnoreCase);
        int? port = null;
        var colon = domain.LastIndexOf(':');
        if (colon > 0 && domain.IndexOf(':') == colon && int.TryParse(domain[(colon + 1)..], out var embeddedPort))
        {
            port = embeddedPort;
            domain = domain[..colon];
        }
        if (!IsValidHost(domain)) { error = "bad-domain"; return false; }
        if (!IsValidUser(user) || (auth is not null && !IsValidUser(auth))) { error = "bad-user"; return false; }
        if (pass.Length > 128 || pass.Any(char.IsControl)) { error = "bad-password"; return false; }
        if (name is not null && (name.Length > 80 || name.Any(char.IsControl))) { error = "bad-name"; return false; }
        if (proxy is not null && !IsValidHost(proxy.Replace("sip:", "", StringComparison.OrdinalIgnoreCase).Split(':')[0])) { error = "bad-proxy"; return false; }

        if (portText is not null)
        {
            if (!int.TryParse(portText, out var pp) || pp is < 1 or > 65535) { error = "bad-port"; return false; }
            port = pp;
        }

        var transport = transportText?.ToLowerInvariant() switch
        {
            null or "" or "auto" => SipTransport.Auto,
            "udp" => SipTransport.Udp,
            "tcp" => SipTransport.Tcp,
            "tls" => SipTransport.Tls,
            _ => (SipTransport?)null,
        };
        if (transport is null) { error = "bad-transport"; return false; }

        data = new SetupLinkData(domain, user, pass, auth, name, transport.Value, port, proxy);
        error = null;
        return true;
    }

    public static SipAccount ToAccount(SetupLinkData d) => new()
    {
        DisplayName = d.DisplayName ?? d.Username,
        PhoneNumber = d.Username.All(char.IsAsciiDigit) && d.Username.Length >= 9 ? d.Username : "",
        Username = d.Username,
        AuthUsername = d.AuthUsername,
        Domain = d.Domain,
        Port = d.Port,
        OutboundProxy = d.OutboundProxy,
        Transport = d.Transport,
        Srtp = d.Transport == SipTransport.Tls ? SrtpMode.Optional : SrtpMode.Disabled,
    };

    private static bool IsValidHost(string host) =>
        HostnameRegex().IsMatch(host) || System.Net.IPAddress.TryParse(host.Trim('[', ']'), out _);

    private static bool IsValidUser(string user) =>
        user.Length is >= 1 and <= 64 && !user.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '"' or '@' or ':' or ';');
}
