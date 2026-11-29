using System.Text.RegularExpressions;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Sip;

public static partial class SipUriUtil
{
    [GeneratedRegex("^\\s*(?:\"(?<name>(?:[^\"\\\\]|\\\\.)*)\"|(?<name2>[^<]*?))\\s*<(?<uri>[^>]+)>")]
    private static partial Regex NameAddr();

    /// <summary>Parses <c>"Display" &lt;sip:user@host&gt;</c> or a bare URI.</summary>
    public static (string? Display, string Uri) ParseNameAddr(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return (null, "");
        var m = NameAddr().Match(s);
        if (!m.Success) return (null, s.Trim().Trim('<', '>'));
        var name = m.Groups["name"].Success ? m.Groups["name"].Value.Replace("\\\"", "\"") : m.Groups["name2"].Value.Trim();
        return (string.IsNullOrWhiteSpace(name) ? null : name, m.Groups["uri"].Value);
    }

    /// <summary>User part of a SIP/tel URI ("sip:0501234567@pbx;user=phone" → "0501234567").</summary>
    public static string UserPart(string uri)
    {
        var u = uri;
        var colon = u.IndexOf(':');
        if (colon >= 0 && colon < 6) u = u[(colon + 1)..];
        var at = u.IndexOf('@');
        if (at >= 0) u = u[..at];
        var semi = u.IndexOfAny([';', '?']);
        if (semi >= 0) u = u[..semi];
        return Uri.UnescapeDataString(u);
    }

    /// <summary>Escapes a display name for use inside a quoted SIP display-name.</summary>
    public static string QuoteDisplay(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "" : "\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "") + "\" ";

    public static string TransportParam(SipTransport t) => t switch
    {
        SipTransport.Tcp => ";transport=tcp",
        SipTransport.Tls => ";transport=tls",
        SipTransport.Udp => ";transport=udp",
        _ => "",
    };

    /// <summary>Builds the request URI for a dial target, applying the account's number format and transport.</summary>
    public static string BuildDestination(DialTarget target, SipAccount account, string defaultCountryCode)
    {
        if (target.Kind == DialTargetKind.SipUri) return target.Value;
        var number = PhoneNumberNormalizer.ApplyDialFormat(target.Value, account.DialFormat, defaultCountryCode);
        // Trailing ",123" pause sequences are DTMF after connect - not part of the request URI.
        var comma = number.IndexOf(',');
        if (comma >= 0) number = number[..comma];
        var user = Uri.EscapeDataString(number).Replace("%2B", "+").Replace("%2A", "*").Replace("%23", "%23");
        var host = HostPort(account);
        return $"sip:{user}@{host}{TransportParam(account.Transport)}";
    }

    public static string HostPort(SipAccount a)
    {
        var host = a.Domain.Contains(':') && !a.Domain.StartsWith('[') && a.Domain.Count(c => c == ':') > 1 ? $"[{a.Domain}]" : a.Domain;
        return a.Port is > 0 and not 5060 and not 5061 ? $"{host}:{a.Port}" : host;
    }

    /// <summary>Resolves a domain account into an engine configuration (password supplied separately, in memory).</summary>
    public static SipAccountConfig BuildConfig(SipAccount a, string password, string? turnPassword, string instanceId)
    {
        var tp = TransportParam(a.Transport);
        var registrarHost = string.IsNullOrWhiteSpace(a.Registrar) ? HostPort(a) : a.Registrar!.Replace("sip:", "", StringComparison.OrdinalIgnoreCase);
        // "sips:" is deliberately not used (Asterisk support is inconsistent); TLS is enforced by binding
        // the account to the TLS transport in the native layer, which never falls back to UDP/TCP.
        const string scheme = "sip";
        string? proxy = null;
        if (!string.IsNullOrWhiteSpace(a.OutboundProxy))
        {
            var p = a.OutboundProxy!.Trim();
            if (!p.StartsWith("sip", StringComparison.OrdinalIgnoreCase)) p = "sip:" + p;
            if (!p.Contains(";lr", StringComparison.OrdinalIgnoreCase)) p += ";lr";
            if (tp.Length > 0 && !p.Contains("transport=", StringComparison.OrdinalIgnoreCase)) p += tp;
            proxy = p;
        }

        return new SipAccountConfig
        {
            IdUri = $"{QuoteDisplay(a.DisplayName)}<sip:{Uri.EscapeDataString(a.Username)}@{a.Domain}>",
            RegistrarUri = $"{scheme}:{registrarHost}{tp}",
            OutboundProxyUri = proxy,
            AuthUsername = a.EffectiveAuthUsername,
            Realm = string.IsNullOrWhiteSpace(a.Realm) ? "*" : a.Realm!,
            Password = password,
            Transport = a.Transport,
            RegistrationExpirySeconds = Math.Clamp(a.RegistrationExpirySeconds, 60, 3600),
            KeepAliveSeconds = Math.Clamp(a.KeepAliveSeconds, 0, 300),
            Srtp = a.Srtp,
            SecureSignalingRequired = a.Srtp == SrtpMode.Mandatory && a.Transport == SipTransport.Tls,
            IceEnabled = a.IceEnabled && a.Nat is NatTraversalMode.Auto or NatTraversalMode.Ice or NatTraversalMode.Turn,
            RtcpMux = a.RtcpMux,
            StunServers = a.StunServers,
            TurnServer = a.Nat is NatTraversalMode.Turn or NatTraversalMode.Auto ? a.TurnServer : null,
            TurnUsername = a.TurnUsername,
            TurnPassword = turnPassword,
            IpVersion = a.IpVersion,
            RegisterOnAdd = a.IsEnabled,
            SubscribeMwi = true,
            ContactParams = $";+sip.instance=\"<urn:uuid:{instanceId}>\"",
            UserAgentInstanceId = instanceId,
        };
    }
}
