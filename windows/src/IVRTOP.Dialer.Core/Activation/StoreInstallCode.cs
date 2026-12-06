using System.Text.Json;
using System.Text.RegularExpressions;

namespace IVRTOP.Dialer.Core.Activation;

/// <summary>
/// Automatic setup after a Microsoft Store install (the Windows counterpart of Google Play's Install Referrer).
/// The setup web page sends the user to the Store with <c>&amp;cid=&lt;code&gt;</c>; the Store hands that campaign ID
/// to the installed MSIX. The app redeems it once at <see cref="RedeemUrl"/> and receives the setup parameters.
/// The code is single-use, valid for 48 hours and is not a password, but it is still never logged.
/// Server approved by the owner for this feature only (exception to CLAUDE.md rule 9).
/// </summary>
public static partial class StoreInstallCode
{
    public const string RedeemUrl = "https://ivr.top/pbx/api/dialer-install/redeem";

    /// <summary>Same limit as a pasted setup link (<see cref="SetupLink.TryParseText"/>).</summary>
    public const int MaxSetupLength = 4096;

    [GeneratedRegex("^[A-Za-z0-9]{24}$")]
    private static partial Regex CodeRegex();

    public static bool IsValidCode(string? code) => code is not null && CodeRegex().IsMatch(code);

    /// <summary>Request body: <c>{"code":"..."}</c>.</summary>
    public static string BuildRequestJson(string code) => JsonSerializer.Serialize(new Dictionary<string, string> { ["code"] = code });

    /// <summary>
    /// Reads <c>customPolicyField1</c> from <c>StoreAppLicense.ExtendedJsonData</c> (the documented fallback
    /// location of the campaign ID). Returns null when it is missing or the JSON is malformed.
    /// </summary>
    public static string? ReadCampaignIdFromLicenseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("customPolicyField1", out var v)
                   && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Parses a 200 response <c>{"ok":true,"setup":"u=..&amp;p=..&amp;name=.."}</c> into validated setup-link parameters
    /// (the same <see cref="SetupLink.ReadParameters"/> / <see cref="SetupLink.TryParse"/> path as a link).
    /// </summary>
    public static bool TryReadSetup(string? json, out IReadOnlyDictionary<string, string> parameters)
    {
        parameters = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(json)) return false;
        string? setup;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True) return false;
            if (!root.TryGetProperty("setup", out var s) || s.ValueKind != JsonValueKind.String) return false;
            setup = s.GetString();
        }
        catch (JsonException) { return false; }

        if (string.IsNullOrWhiteSpace(setup) || setup.Length > MaxSetupLength) return false;
        var p = SetupLink.ReadParameters(setup.Trim());
        if (!SetupLink.TryParse(p, out _, out _)) return false;
        parameters = p;
        return true;
    }
}
