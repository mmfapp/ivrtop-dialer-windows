using System.Text.RegularExpressions;
using System.Web;
using IVRTOP.Dialer.Core.Phone;

namespace IVRTOP.Dialer.Core.Activation;

public enum ActivationKind { None, OpenMain, Background, Setup, Dial, ShowContact, NotificationAction, Invalid }

public sealed record ActivationRequest(ActivationKind Kind, IReadOnlyDictionary<string, string> Parameters, string? Source = null)
{
    public static ActivationRequest None { get; } = new(ActivationKind.None, new Dictionary<string, string>());
    public static ActivationRequest Invalid(string why) => new(ActivationKind.Invalid, new Dictionary<string, string> { ["reason"] = why });
    public string? Get(string key) => Parameters.TryGetValue(key, out var v) ? v : null;
}

/// <summary>
/// Parses and VALIDATES everything that can arrive from outside the process:
/// command line, ivrtop-dialer:// links, tel:/sip:/callto: handlers.
/// Never trusts input: length limits, strict validation; credentials are accepted ONLY on setup links
/// (see SetupLink) and are saved only after the user confirms;
/// and dialing requests are only pre-fills that still require an explicit user action
/// (unless an approved Local API client asks - that path does not go through here).
/// </summary>
public static partial class ActivationParser
{
    public const string Scheme = "ivrtop-dialer";
    private const int MaxUriLength = 2048;

    [GeneratedRegex("^[0-9a-fA-F-]{32,36}$")]
    private static partial Regex GuidRegex();

    public static ActivationRequest FromCommandLine(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return new(ActivationKind.OpenMain, new Dictionary<string, string>(), "cli");
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a.Equals("--background", StringComparison.OrdinalIgnoreCase) || a.Equals("--autostart", StringComparison.OrdinalIgnoreCase))
                return new(ActivationKind.Background, new Dictionary<string, string>(), "autostart");
            if (a.Equals("--uri", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                return FromUri(args[i + 1]);
            // Unpackaged launches include the exe path ("C:\...\IVRTOP.Dialer.exe"): a file path is not a URI.
            if (IsFileSystemPath(a)) continue;
            if (a.Contains(':')) return FromUri(a);
        }
        return new(ActivationKind.OpenMain, new Dictionary<string, string>(), "cli");
    }

    private static bool IsFileSystemPath(string a) =>
        (a.Length >= 3 && char.IsAsciiLetter(a[0]) && a[1] == ':' && (a[2] == '\\' || a[2] == '/'))   // C:\...
        || a.StartsWith(@"\\", StringComparison.Ordinal)                                             // UNC
        || a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    public static ActivationRequest FromUri(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return ActivationRequest.None;
        raw = raw.Trim().Trim('"');
        if (raw.Length > MaxUriLength) return ActivationRequest.Invalid("too-long");

        var colon = raw.IndexOf(':');
        if (colon <= 0) return ActivationRequest.Invalid("no-scheme");
        var scheme = raw[..colon].ToLowerInvariant();

        switch (scheme)
        {
            case "tel":
            case "callto":
            case "sip":
            case "sips":
                return DialFrom(raw, scheme);
            case Scheme:
                return FromAppUri(raw);
            case "https":
            {
                // https://ivr.top/dialer/windows?user=..&pass=.. (MSIX App URI Handler activation, or a pasted link)
                if (!Uri.TryCreate(raw, UriKind.Absolute, out var web) || !SetupLink.IsWebSetupUri(web)) return ActivationRequest.Invalid("unsupported-url");
                var p = SetupLink.ReadParameters(web.Query.Length > 1 ? web.Query : web.Fragment);
                return SetupLink.TryParse(p, out _, out var err) ? new(ActivationKind.Setup, p, "web") : ActivationRequest.Invalid(err ?? "bad-link");
            }
            default:
                return ActivationRequest.Invalid("unsupported-scheme");
        }
    }

    private static ActivationRequest FromAppUri(string raw)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return ActivationRequest.Invalid("malformed");
        var action = (uri.Host + uri.AbsolutePath).Trim('/').ToLowerInvariant();
        var q = HttpUtility.ParseQueryString(uri.Query);

        // Only the setup action may carry credentials; any other action carrying them is rejected.
        if (action is not ("setup" or "provision"))
            foreach (var forbidden in new[] { "password", "pass", "p", "pwd", "secret" })
                if (q[forbidden] is not null) return ActivationRequest.Invalid("credentials-in-url");

        switch (action)
        {
            case "":
            case "open":
                return new(ActivationKind.OpenMain, new Dictionary<string, string>(), Scheme);

            case "setup":
            case "provision":
            {
                // Credentials link: validated here, saved only after the user confirms in the app.
                var setupParams = SetupLink.ReadParameters(uri.Query);
                if (!SetupLink.TryParse(setupParams, out _, out var error)) return ActivationRequest.Invalid(error ?? "bad-link");
                return new(ActivationKind.Setup, setupParams, Scheme);
            }

            case "call":
            case "dial":
            {
                var number = q["number"] ?? q["to"];
                var r = DialFrom("tel:" + (number ?? ""), Scheme);
                if (r.Kind != ActivationKind.Dial) return r;
                var p = new Dictionary<string, string>(r.Parameters);
                if (q["account"] is { } acc && GuidRegex().IsMatch(acc)) p["account"] = acc;
                if (q["name"] is { } name && name.Length <= 80) p["name"] = name;
                return r with { Parameters = p };
            }

            case "contact":
            {
                var number = q["number"];
                var t = PhoneNumberNormalizer.Parse(number);
                if (t.Kind is DialTargetKind.Empty or DialTargetKind.Invalid) return ActivationRequest.Invalid("bad-number");
                return new(ActivationKind.ShowContact, new Dictionary<string, string> { ["number"] = t.Value }, Scheme);
            }

            default:
                return ActivationRequest.Invalid("unknown-action");
        }
    }

    private static ActivationRequest DialFrom(string raw, string source)
    {
        var target = PhoneNumberNormalizer.Parse(raw);
        if (target.Kind is DialTargetKind.Empty or DialTargetKind.Invalid) return ActivationRequest.Invalid("bad-number");
        return new(ActivationKind.Dial, new Dictionary<string, string> { ["number"] = target.Value }, source);
    }
}
