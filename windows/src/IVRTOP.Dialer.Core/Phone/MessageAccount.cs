using System.Text.RegularExpressions;

namespace IVRTOP.Dialer.Core.Phone;

/// <summary>
/// The voicemail number in an MWI NOTIFY's <c>Message-Account</c> (RFC 3842). Asterisk sends the endpoint's
/// <c>voicemail_extension</c> there, or else the subscriber's own URI, so the account's own user is never taken.
/// Same rule as the Mac (<c>MessageAccount.voicemailNumber</c>); shared vectors in contracts/test-vectors/message-account.json.
/// </summary>
public static partial class MessageAccount
{
    [GeneratedRegex(@"^\+?[0-9*#]+$")]
    private static partial Regex Dialable();

    /// <summary>The dialable user part of a sip:/sips: URI (1-32 characters), unless it is <paramref name="ownUser"/>; else null.</summary>
    public static string? VoicemailNumber(string? header, string? ownUser)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        var s = header.Trim();
        if (s.Length >= 2 && s[0] == '<' && s[^1] == '>') s = s[1..^1].Trim();

        var colon = s.IndexOf(':');
        if (colon < 0) return null;
        var scheme = s[..colon];
        if (!scheme.Equals("sip", StringComparison.OrdinalIgnoreCase) && !scheme.Equals("sips", StringComparison.OrdinalIgnoreCase)) return null;

        var rest = s[(colon + 1)..];
        var at = rest.IndexOf('@');
        if (at <= 0) return null;
        var user = rest[..at];
        var semi = user.IndexOf(';');
        if (semi >= 0) user = user[..semi];

        if (user.Length is 0 or > 32 || !Dialable().IsMatch(user)) return null;
        if (ownUser is not null && user.Equals(ownUser.Trim(), StringComparison.OrdinalIgnoreCase)) return null;
        return user;
    }
}
