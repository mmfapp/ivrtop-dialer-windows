using System.Globalization;
using System.Text;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Core.Phone;

public enum DialTargetKind { Empty, PhoneNumber, Extension, FeatureCode, SipUri, Invalid }

public sealed record DialTarget(DialTargetKind Kind, string Value, string Display);

/// <summary>
/// Normalizes user-entered / pasted / link-provided numbers.
/// Rules:
///  - Strip formatting: spaces, dashes, dots, parentheses, NBSP, and Unicode bidi marks
///    (LRM/RLM/LRE/PDF... which Hebrew text often carries when copied).
///  - Convert non-ASCII digits (Arabic-Indic, full-width) to ASCII.
///  - Preserve '*', '#', leading '+', and ',' / ';' pause characters so PBX feature codes
///    (*72, *8, #31#) and extensions stay intact.
///  - Never alter SIP URIs other than trimming / scheme normalization.
/// </summary>
public static class PhoneNumberNormalizer
{
    private const int MaxLength = 64;

    public static DialTarget Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new(DialTargetKind.Empty, "", "");
        var input = StripInvisible(raw).Trim();

        // tel:/callto:/sip: prefixes (from links or pasted URIs)
        if (input.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)) input = Uri.UnescapeDataString(input[4..]);
        else if (input.StartsWith("callto:", StringComparison.OrdinalIgnoreCase)) input = Uri.UnescapeDataString(input[7..].TrimStart('/'));

        if (input.StartsWith("sip:", StringComparison.OrdinalIgnoreCase) || input.StartsWith("sips:", StringComparison.OrdinalIgnoreCase) || input.Contains('@'))
        {
            return ParseSipUri(input);
        }

        // RFC 3966 parameters (tel:+972...;ext=12) - keep ext as DTMF pause sequence
        string? ext = null;
        var semi = input.IndexOf(";ext=", StringComparison.OrdinalIgnoreCase);
        if (semi >= 0)
        {
            ext = CleanDigits(input[(semi + 5)..], allowPlus: false);
            input = input[..semi];
        }
        else if (input.Contains(';') && !input.TrimEnd().EndsWith(';'))
        {
            var p = input.IndexOf(';');
            if (p > 0 && input[(p + 1)..].Contains('=')) input = input[..p];
        }

        var cleaned = CleanDigits(input, allowPlus: true);
        if (cleaned.Length == 0) return new(DialTargetKind.Invalid, "", input);
        if (cleaned.Length > MaxLength) return new(DialTargetKind.Invalid, "", input);
        if (ext is { Length: > 0 }) cleaned += "," + ext;

        var kind = cleaned[0] is '*' or '#' ? DialTargetKind.FeatureCode
            : cleaned.TrimStart('+').Length <= 6 && !cleaned.StartsWith('+') ? DialTargetKind.Extension
            : DialTargetKind.PhoneNumber;
        return new(kind, cleaned, FormatForDisplay(cleaned));
    }

    /// <summary>Digits-only form used for matching (caller-ID ↔ contacts, block rules, T9).</summary>
    public static string ToMatchKey(string? number, string defaultCountryCode = "972")
    {
        if (string.IsNullOrEmpty(number)) return "";
        var s = CleanDigits(StripInvisible(number), allowPlus: true);
        var comma = s.IndexOfAny([',', ';']);
        if (comma >= 0) s = s[..comma];
        if (s.StartsWith("+" + defaultCountryCode, StringComparison.Ordinal)) s = "0" + s[(1 + defaultCountryCode.Length)..];
        else if (s.StartsWith("00" + defaultCountryCode, StringComparison.Ordinal)) s = "0" + s[(2 + defaultCountryCode.Length)..];
        else if (s.StartsWith('+')) s = "00" + s[1..];
        return s;
    }

    /// <summary>Applies the account dial format just before building the SIP request URI.</summary>
    public static string ApplyDialFormat(string number, DialNumberFormat format, string defaultCountryCode = "972")
    {
        if (format == DialNumberFormat.AsTyped || number.Length == 0 || number[0] is '*' or '#') return number;
        var tail = "";
        var comma = number.IndexOfAny([',', ';']);
        if (comma >= 0) { tail = number[comma..]; number = number[..comma]; }

        if (format == DialNumberFormat.IsraeliLocal)
        {
            if (number.StartsWith("+" + defaultCountryCode, StringComparison.Ordinal)) number = "0" + number[(1 + defaultCountryCode.Length)..];
            else if (number.StartsWith("00" + defaultCountryCode, StringComparison.Ordinal)) number = "0" + number[(2 + defaultCountryCode.Length)..];
        }
        else if (format == DialNumberFormat.E164)
        {
            if (number.StartsWith("00", StringComparison.Ordinal)) number = "+" + number[2..];
            else if (number.StartsWith('0') && number.Length >= 9) number = "+" + defaultCountryCode + number[1..];
        }
        return number + tail;
    }

    /// <summary>Human formatting for Israeli numbers (050-123-4567, 02-123-4567). Others unchanged.</summary>
    public static string FormatForDisplay(string number)
    {
        if (string.IsNullOrEmpty(number)) return "";
        var core = number;
        var tail = "";
        var comma = core.IndexOfAny([',', ';']);
        if (comma >= 0) { tail = core[comma..]; core = core[..comma]; }

        if (core.All(char.IsAsciiDigit))
        {
            if (core.Length == 10 && core.StartsWith("05", StringComparison.Ordinal)) return $"{core[..3]}-{core[3..6]}-{core[6..]}{tail}";
            if (core.Length == 10 && core.StartsWith("07", StringComparison.Ordinal)) return $"{core[..3]}-{core[3..6]}-{core[6..]}{tail}";
            if (core.Length == 9 && core.StartsWith('0')) return $"{core[..2]}-{core[2..5]}-{core[5..]}{tail}";
            if (core.Length == 10 && core.StartsWith("1800", StringComparison.Ordinal)) return $"{core[..4]}-{core[4..7]}-{core[7..]}{tail}";
        }
        if (core.StartsWith("+972", StringComparison.Ordinal) && core.Length == 13) return $"+972 {core[4..6]}-{core[6..9]}-{core[9..]}{tail}";
        return core + tail;
    }

    public static string StripInvisible(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.Format) continue; // LRM, RLM, LRE, RLE, PDF, LRI, RLI, FSI, PDI, ZWJ, ZWNJ, BOM
            sb.Append(ch == ' ' || ch == ' ' ? ' ' : ch);
        }
        return sb.ToString();
    }

    private static string CleanDigits(string s, bool allowPlus)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (char.IsDigit(ch))
            {
                var v = (int)char.GetNumericValue(ch);
                if (v is >= 0 and <= 9) sb.Append((char)('0' + v));
            }
            else if (ch is '*' or '#') sb.Append(ch);
            else if (ch is ',' or ';' && sb.Length > 0) sb.Append(',');
            else if ((ch == '+' || ch == '＋') && allowPlus && sb.Length == 0) sb.Append('+');
            // everything else (spaces, -, ., (, ), letters) is formatting and dropped
        }
        return sb.ToString().TrimEnd(',');
    }

    private static DialTarget ParseSipUri(string input)
    {
        var s = input.Trim().Trim('<', '>');
        if (!s.StartsWith("sip:", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("sips:", StringComparison.OrdinalIgnoreCase))
            s = "sip:" + s;
        // Disallow whitespace / control chars / header injection inside the URI.
        if (s.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '"' or '\\') || s.Length > 256)
            return new(DialTargetKind.Invalid, "", input);
        var at = s.IndexOf('@');
        if (at < 0) return new(DialTargetKind.Invalid, "", input);
        var hostPart = s[(at + 1)..];
        var hostEnd = hostPart.IndexOfAny([';', '?']);
        var host = hostEnd >= 0 ? hostPart[..hostEnd] : hostPart;
        if (host.Length == 0) return new(DialTargetKind.Invalid, "", input);
        // Strip URI headers (?Subject=...) - never let a link inject SIP headers.
        var q = s.IndexOf('?');
        if (q >= 0) s = s[..q];
        return new(DialTargetKind.SipUri, s, s);
    }
}
