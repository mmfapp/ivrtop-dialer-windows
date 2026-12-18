using System.Text.RegularExpressions;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Core.Phone;

/// <summary>
/// The outgoing caller ID the user picks from the account's allowed list. It travels as a P-Preferred-Identity header
/// (<c>&lt;sip:NUMBER@domain&gt;</c>); the PBX uses it only when it trusts the endpoint (Asterisk: trust_id_inbound=yes)
/// and may still refuse a number it does not own. The native layer accepts only this shape (ivrtop_sip.h).
/// </summary>
public static partial class CallerIdRules
{
    public const int MaxNumbers = 20;
    public const string HeaderName = "P-Preferred-Identity";

    [GeneratedRegex(@"^\+?[0-9]{2,20}$")]
    private static partial Regex NumberRx();

    [GeneratedRegex(@"^[A-Za-z0-9.\-]{1,253}(:[0-9]{1,5})?$")]
    private static partial Regex DomainRx();

    /// <summary>"03-555 1234" → "035551234", "+972 3 555 1234" → "+97235551234"; null if it is not a phone number.</summary>
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = string.Concat(input.Trim().Where(c => c is not (' ' or '-' or '(' or ')' or '.')));
        return NumberRx().IsMatch(s) ? s : null;
    }

    /// <summary>The editor's text (comma, semicolon or one per line) → distinct normalized numbers, at most
    /// <see cref="MaxNumbers"/>. <paramref name="invalid"/> lists the entries that are not phone numbers.</summary>
    public static List<string> ParseList(string? text, out List<string> invalid)
    {
        invalid = [];
        var result = new List<string>();
        foreach (var part in (text ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Normalize(part) is not { } n) { invalid.Add(part); continue; }
            if (!result.Contains(n) && result.Count < MaxNumbers) result.Add(n);
        }
        return result;
    }

    /// <summary>The account's allowed numbers, cleaned (settings may be hand-edited).</summary>
    public static List<string> Allowed(SipAccount account) =>
        account.AllowedCallerIds.Select(Normalize).OfType<string>().Distinct().Take(MaxNumbers).ToList();

    /// <summary>The header value for a call from <paramref name="account"/>, or null to leave the caller ID to the PBX:
    /// nothing chosen, the choice is no longer in the allowed list, or the domain is not a plain host name.</summary>
    public static string? PreferredIdentity(SipAccount account)
    {
        if (Normalize(account.OutgoingCallerId) is not { } n || !Allowed(account).Contains(n)) return null;
        var domain = account.Domain.Trim();
        return DomainRx().IsMatch(domain) ? $"<sip:{n}@{domain}>" : null;
    }
}
