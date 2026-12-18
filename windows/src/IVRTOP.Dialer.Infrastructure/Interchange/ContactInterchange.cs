using System.Globalization;
using System.Text;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Infrastructure.Interchange;

/// <summary>CSV (RFC 4180, UTF-8 with BOM for Excel + Hebrew) and vCard 3.0/4.0 import/export.</summary>
public static class ContactInterchange
{
    private static readonly string[] CsvHeader = ["FirstName", "LastName", "Company", "JobTitle", "Email", "Mobile", "Work", "Home", "Extension", "SipUri", "Groups", "Tags", "Favorite", "Notes"];

    // ---------------- CSV ----------------
    public static async Task ExportCsvAsync(IEnumerable<Contact> contacts, Stream output)
    {
        await using var w = new StreamWriter(output, new UTF8Encoding(true), leaveOpen: true);
        await w.WriteLineAsync(string.Join(',', CsvHeader));
        foreach (var c in contacts)
        {
            string Phone(PhoneLabel l) => string.Join(" / ", c.Phones.Where(p => p.Label == l).Select(p => p.Number));
            var row = new[]
            {
                c.FirstName, c.LastName, c.Company ?? "", c.JobTitle ?? "", c.Email ?? "",
                Phone(PhoneLabel.Mobile), Phone(PhoneLabel.Work), Phone(PhoneLabel.Home), Phone(PhoneLabel.Extension),
                c.SipUri ?? "", string.Join(';', c.Groups), string.Join(';', c.Tags), c.IsFavorite ? "1" : "0", c.Notes ?? "",
            };
            await w.WriteLineAsync(string.Join(',', row.Select(CsvEscape)));
        }
    }

    public static async Task<List<Contact>> ImportCsvAsync(Stream input)
    {
        using var r = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = await r.ReadToEndAsync();
        var rows = ParseCsv(text);
        if (rows.Count == 0) return [];
        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToArray();
        int Col(params string[] names) => Array.FindIndex(header, h => names.Contains(h));
        int fn = Col("firstname", "first name", "given name", "שם פרטי"), ln = Col("lastname", "last name", "family name", "שם משפחה");
        int name = Col("name", "full name", "שם"), co = Col("company", "organization", "חברה"), jt = Col("jobtitle", "title", "תפקיד");
        int em = Col("email", "e-mail", "e-mail address", "דוא\"ל"), mob = Col("mobile", "mobile phone", "נייד"), work = Col("work", "business phone", "phone", "טלפון");
        int home = Col("home", "home phone"), ext = Col("extension", "שלוחה"), sip = Col("sipuri", "sip"), gr = Col("groups"), tg = Col("tags"), fav = Col("favorite"), no = Col("notes", "הערות");

        var list = new List<Contact>();
        foreach (var row in rows.Skip(1))
        {
            string Get(int i) => i >= 0 && i < row.Length ? row[i].Trim() : "";
            var c = new Contact
            {
                FirstName = Get(fn), LastName = Get(ln), Company = NullIf(Get(co)), JobTitle = NullIf(Get(jt)), Email = NullIf(Get(em)),
                SipUri = NullIf(Get(sip)), Notes = NullIf(Get(no)), IsFavorite = Get(fav) is "1" or "true" or "yes",
                Groups = Get(gr).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                Tags = Get(tg).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                Source = "import-csv",
            };
            if (c.FirstName.Length == 0 && c.LastName.Length == 0 && Get(name) is { Length: > 0 } full)
            {
                var parts = full.Split(' ', 2);
                c.FirstName = parts[0];
                c.LastName = parts.Length > 1 ? parts[1] : "";
            }
            void AddPhones(int col, PhoneLabel label)
            {
                foreach (var n in Get(col).Split(['/', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    c.Phones.Add(new ContactPhone { Number = n, Label = label });
            }
            AddPhones(mob, PhoneLabel.Mobile); AddPhones(work, PhoneLabel.Work); AddPhones(home, PhoneLabel.Home); AddPhones(ext, PhoneLabel.Extension);
            if (c.DisplayName.Length > 0) list.Add(c);
        }
        return list;
    }

    // ---------------- vCard ----------------
    public static async Task ExportVcfAsync(IEnumerable<Contact> contacts, Stream output)
    {
        await using var w = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\r\n" };
        foreach (var c in contacts)
        {
            await w.WriteLineAsync("BEGIN:VCARD");
            await w.WriteLineAsync("VERSION:3.0");
            await w.WriteLineAsync($"N:{V(c.LastName)};{V(c.FirstName)};;;");
            await w.WriteLineAsync($"FN:{V(c.DisplayName)}");
            if (c.Company is { } co) await w.WriteLineAsync($"ORG:{V(co)}");
            if (c.JobTitle is { } jt) await w.WriteLineAsync($"TITLE:{V(jt)}");
            if (c.Email is { } em) await w.WriteLineAsync($"EMAIL;TYPE=INTERNET:{V(em)}");
            foreach (var p in c.Phones)
            {
                var type = p.Label switch { PhoneLabel.Mobile => "CELL", PhoneLabel.Home => "HOME", PhoneLabel.Fax => "FAX", _ => "WORK" };
                await w.WriteLineAsync($"TEL;TYPE={type}:{V(p.Number)}");
            }
            if (c.SipUri is { } sip) await w.WriteLineAsync($"IMPP:{V(sip.StartsWith("sip:", StringComparison.OrdinalIgnoreCase) ? sip : "sip:" + sip)}");
            if (c.Notes is { } n) await w.WriteLineAsync($"NOTE:{V(n)}");
            if (c.Groups.Count > 0) await w.WriteLineAsync($"CATEGORIES:{string.Join(',', c.Groups.Select(V))}");
            await w.WriteLineAsync("END:VCARD");
        }
    }

    public static async Task<List<Contact>> ImportVcfAsync(Stream input)
    {
        using var r = new StreamReader(input, Encoding.UTF8, true);
        var raw = await r.ReadToEndAsync();
        // Unfold continuation lines (RFC 6350 §3.2)
        var text = raw.Replace("\r\n ", "").Replace("\r\n\t", "").Replace("\n ", "").Replace("\n\t", "");
        var list = new List<Contact>();
        Contact? cur = null;
        foreach (var line in text.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (line.Equals("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase)) { cur = new Contact { Source = "import-vcf" }; continue; }
            if (line.Equals("END:VCARD", StringComparison.OrdinalIgnoreCase)) { if (cur is { DisplayName.Length: > 0 }) list.Add(cur); cur = null; continue; }
            if (cur is null) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].ToUpperInvariant();
            var value = Unescape(line[(colon + 1)..]);
            var prop = key.Split(';')[0];
            switch (prop)
            {
                case "N":
                    var n = value.Split(';');
                    cur.LastName = n.ElementAtOrDefault(0) ?? "";
                    cur.FirstName = n.ElementAtOrDefault(1) ?? "";
                    break;
                case "FN" when cur.FirstName.Length == 0 && cur.LastName.Length == 0:
                    var parts = value.Split(' ', 2);
                    cur.FirstName = parts[0]; cur.LastName = parts.ElementAtOrDefault(1) ?? "";
                    break;
                case "ORG": cur.Company = value.Split(';')[0]; break;
                case "TITLE": cur.JobTitle = value; break;
                case "EMAIL": cur.Email ??= value; break;
                case "NOTE": cur.Notes = value; break;
                case "CATEGORIES": cur.Groups = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(); break;
                case "IMPP" or "X-SIP" when value.StartsWith("sip:", StringComparison.OrdinalIgnoreCase): cur.SipUri = value; break;
                case "TEL":
                    var label = key.Contains("CELL") ? PhoneLabel.Mobile : key.Contains("HOME") ? PhoneLabel.Home : key.Contains("FAX") ? PhoneLabel.Fax : PhoneLabel.Work;
                    cur.Phones.Add(new ContactPhone { Number = value.Replace("tel:", "", StringComparison.OrdinalIgnoreCase), Label = label });
                    break;
            }
        }
        return list;
    }

    // ---------------- call history CSV ----------------
    public static async Task ExportHistoryCsvAsync(IEnumerable<CallRecord> records, Func<Guid, string> accountName, Stream output)
    {
        await using var w = new StreamWriter(output, new UTF8Encoding(true), leaveOpen: true);
        await w.WriteLineAsync("Date,Time,Direction,Outcome,Number,Name,DurationSeconds,Account,SipStatus,EndReason");
        foreach (var r in records)
        {
            var local = r.StartedAt.ToLocalTime();
            var row = new[]
            {
                local.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), local.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                r.Direction.ToString(), r.Outcome.ToString(), r.RemoteNumber, r.RemoteDisplayName ?? "",
                ((int)r.Duration.TotalSeconds).ToString(CultureInfo.InvariantCulture), accountName(r.AccountId),
                r.SipStatusCode.ToString(CultureInfo.InvariantCulture), r.EndReason ?? "",
            };
            await w.WriteLineAsync(string.Join(',', row.Select(CsvEscape)));
        }
    }

    // ---------------- helpers ----------------
    internal static string CsvEscape(string s)
    {
        // Neutralize spreadsheet formula injection (=, +, -, @) - except plain phone numbers like +972...
        if (s.Length > 0 && s[0] is '=' or '@' or '\t' or '\r' || (s.Length > 1 && s[0] is '-' or '+' && !s.Skip(1).All(ch => char.IsDigit(ch) || ch is ' ' or '-')))
            s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    internal static List<string[]> ParseCsv(string text)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') inQuotes = false;
                else field.Append(ch);
            }
            else if (ch == '"') inQuotes = true;
            else if (ch == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (ch == '\n' || ch == '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                if (row.Any(f => f.Length > 0)) rows.Add(row.ToArray());
                row.Clear();
            }
            else field.Append(ch);
        }
        row.Add(field.ToString());
        if (row.Any(f => f.Length > 0)) rows.Add(row.ToArray());
        return rows;
    }

    private static string V(string s) => s.Replace("\\", "\\\\").Replace(",", "\\,").Replace(";", "\\;").Replace("\n", "\\n");
    private static string Unescape(string s) => s.Replace("\\n", "\n").Replace("\\N", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");
    private static string? NullIf(string s) => s.Length == 0 ? null : s;
}
