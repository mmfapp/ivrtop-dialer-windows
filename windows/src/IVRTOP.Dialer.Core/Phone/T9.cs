using System.Text;

namespace IVRTOP.Dialer.Core.Phone;

/// <summary>
/// T9 mapping for Latin and Hebrew (Israeli keypad layout):
/// 2: ABC דהו · 3: DEF אבג · 4: GHI מנ · 5: JKL יכל · 6: MNO זחט · 7: PQRS רשת · 8: TUV צק · 9: WXYZ סעפ
/// Final forms (ך ם ן ף ץ) map like their regular letters.
/// </summary>
public static class T9
{
    // Lazy: static initializers run in textual order and Build() needs KeyLetters (declared below).
    private static readonly Lazy<Dictionary<char, char>> LazyMap = new(Build);
    private static Dictionary<char, char> Map => LazyMap.Value;

    public static readonly IReadOnlyDictionary<char, (string Latin, string Hebrew)> KeyLetters = new Dictionary<char, (string, string)>
    {
        ['1'] = ("", ""),
        ['2'] = ("ABC", "דהו"),
        ['3'] = ("DEF", "אבג"),
        ['4'] = ("GHI", "מנ"),
        ['5'] = ("JKL", "יכל"),
        ['6'] = ("MNO", "זחט"),
        ['7'] = ("PQRS", "רשת"),
        ['8'] = ("TUV", "צק"),
        ['9'] = ("WXYZ", "סעפ"),
        ['0'] = ("+", ""),
    };

    private static Dictionary<char, char> Build()
    {
        var d = new Dictionary<char, char>();
        foreach (var (key, (latin, hebrew)) in KeyLetters)
        {
            foreach (var c in latin) { d[c] = key; d[char.ToLowerInvariant(c)] = key; }
            foreach (var c in hebrew) d[c] = key;
        }
        d['ך'] = '5'; d['ם'] = '4'; d['ן'] = '4'; d['ף'] = '9'; d['ץ'] = '8';
        for (var c = '0'; c <= '9'; c++) d[c] = c;
        return d;
    }

    /// <summary>Encodes a name into its T9 digit string. Word boundaries become spaces.</summary>
    public static string Encode(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (Map.TryGetValue(ch, out var d)) sb.Append(d);
            else if (char.IsWhiteSpace(ch) || ch is '-' or '\'' or '"' or '.') { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); }
        }
        return sb.ToString().Trim();
    }

    /// <summary>
    /// True when <paramref name="digits"/> matches the start of the full name, or the start of any word in it.
    /// </summary>
    public static bool Matches(string encodedName, string digits)
    {
        if (digits.Length == 0) return false;
        var compact = encodedName.Replace(" ", "");
        if (compact.StartsWith(digits, StringComparison.Ordinal)) return true;
        foreach (var word in encodedName.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (word.StartsWith(digits, StringComparison.Ordinal)) return true;
        return false;
    }
}
