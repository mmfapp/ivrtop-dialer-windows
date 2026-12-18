using System.Text.Json;
using IVRTOP.Dialer.Core.Activation;
using IVRTOP.Dialer.Core.Infrastructure;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Core.Policies;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Infrastructure.Interchange;
using Xunit;

namespace IVRTOP.Dialer.Tests;

/// <summary>
/// Runs contracts/test-vectors/*.json: the same files the Swift tests (mac/Packages/IVRTOPCore) run,
/// so the Windows and Mac apps read links, numbers and log redaction the same way.
/// Every case is checked and all mismatches are reported together.
/// </summary>
public class SharedVectorsTests
{
    private static JsonElement Load(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "contracts", "test-vectors"))) dir = dir.Parent;
        Assert.NotNull(dir);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "contracts", "test-vectors", name)));
        return doc.RootElement.Clone();
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static void Check(List<string> failures, string what, object? expected, object? actual)
    {
        if (!Equals(expected, actual)) failures.Add($"{what}: expected <{expected}> got <{actual}>");
    }

    [Fact]
    public void Setup_links()
    {
        var failures = new List<string>();
        foreach (var c in Load("setup-links.json").GetProperty("cases").EnumerateArray())
        {
            var text = Str(c, "text");
            var ok = SetupLink.TryParseText(text, out var list, out var error);
            if (Str(c, "error") is { } expectedError)
            {
                Check(failures, $"[{text}] ok", false, ok);
                Check(failures, $"[{text}] error", expectedError, error);
                continue;
            }
            Check(failures, $"[{text}] ok ({error})", true, ok);
            var exp = c.GetProperty("accounts").EnumerateArray().ToArray();
            Check(failures, $"[{text}] count", exp.Length, list.Count);
            for (var i = 0; i < Math.Min(exp.Length, list.Count); i++)
            {
                var e = exp[i];
                var a = list[i];
                var p = $"[{text}] #{i + 1}";
                Check(failures, p + " domain", Str(e, "domain"), a.Domain);
                Check(failures, p + " user", Str(e, "user"), a.Username);
                Check(failures, p + " pass", Str(e, "pass"), a.Password);
                Check(failures, p + " auth", Str(e, "auth"), a.AuthUsername);
                Check(failures, p + " name", Str(e, "name"), a.DisplayName);
                Check(failures, p + " transport", Str(e, "transport") ?? "auto", a.Transport.ToString().ToLowerInvariant());
                Check(failures, p + " port", Int(e, "port"), a.Port);
                Check(failures, p + " proxy", Str(e, "proxy"), a.OutboundProxy);
            }
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void Activation()
    {
        var failures = new List<string>();
        foreach (var c in Load("activation.json").GetProperty("cases").EnumerateArray())
        {
            var uri = Str(c, "uri");
            var r = ActivationParser.FromUri(uri);
            Check(failures, $"[{uri}] kind", Str(c, "kind"), r.Kind.ToString());
            if (Str(c, "number") is { } number) Check(failures, $"[{uri}] number", number, r.Get("number"));
            if (Str(c, "reason") is { } reason) Check(failures, $"[{uri}] reason", reason, r.Get("reason"));
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void Phone_numbers()
    {
        var failures = new List<string>();
        var root = Load("phone-numbers.json");
        foreach (var c in root.GetProperty("parse").EnumerateArray())
        {
            var input = Str(c, "input");
            var t = PhoneNumberNormalizer.Parse(input);
            Check(failures, $"parse [{input}] kind", Str(c, "kind"), t.Kind.ToString());
            Check(failures, $"parse [{input}] value", Str(c, "value"), t.Value);
        }
        foreach (var c in root.GetProperty("matchKey").EnumerateArray())
            Check(failures, $"matchKey [{Str(c, "input")}]", Str(c, "value"), PhoneNumberNormalizer.ToMatchKey(Str(c, "input")));
        foreach (var c in root.GetProperty("dialFormat").EnumerateArray())
        {
            var format = Enum.Parse<DialNumberFormat>(Str(c, "format")!);
            Check(failures, $"dialFormat [{Str(c, "input")}] {format}", Str(c, "value"), PhoneNumberNormalizer.ApplyDialFormat(Str(c, "input")!, format));
        }
        foreach (var c in root.GetProperty("display").EnumerateArray())
            Check(failures, $"display [{Str(c, "input")}]", Str(c, "value"), PhoneNumberNormalizer.FormatForDisplay(Str(c, "input")!));
        Assert.Empty(failures);
    }

    [Fact]
    public void Message_account()
    {
        var failures = new List<string>();
        foreach (var c in Load("message-account.json").GetProperty("cases").EnumerateArray())
        {
            var header = Str(c, "header");
            Check(failures, $"[{header}] own {Str(c, "own")}", Str(c, "number"), MessageAccount.VoicemailNumber(header, Str(c, "own")));
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void Redaction()
    {
        var failures = new List<string>();
        foreach (var c in Load("redaction.json").GetProperty("cases").EnumerateArray())
        {
            var input = Str(c, "input")!;
            var r = LogRedactor.Redact(input);
            if (!r.Contains("[REDACTED]")) failures.Add($"[{input}] nothing redacted");
            foreach (var s in c.GetProperty("secrets").EnumerateArray())
                if (r.Contains(s.GetString()!)) failures.Add($"[{input}] still contains {s.GetString()}: {r}");
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void Incoming_policy()
    {
        var failures = new List<string>();
        foreach (var c in Load("incoming-policy.json").GetProperty("cases").EnumerateArray())
        {
            var name = Str(c, "name");
            bool Bool(JsonElement e, string key, bool def) =>
                e.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : def;
            DateTimeOffset Time(string s) => DateTimeOffset.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

            var account = new SipAccount { Username = "101", Domain = "pbx.example.com" };
            if (c.TryGetProperty("account", out var a))
            {
                account.AcceptIncoming = Bool(a, "acceptIncoming", true);
                account.Dnd = Bool(a, "dnd", false);
                account.VoicemailNumber = Str(a, "voicemail");
            }
            var settings = new AppSettings
            {
                DefaultCountryCode = "972", BlockAnonymous = Bool(c, "blockAnonymous", false),
                CallWaitingEnabled = Bool(c, "callWaiting", true),   // the policy reads it from the settings, not the context
            };
            if (Str(c, "blockMode") is { } mode) settings.BlockMode = Enum.Parse<BlockListMode>(mode);
            if (c.TryGetProperty("dnd", out var d))
            {
                settings.Dnd.ManualOn = Bool(d, "manualOn", false);
                if (Str(d, "until") is { } until) settings.Dnd.Until = Time(until);
                if (Str(d, "action") is { } action) settings.Dnd.Action = Enum.Parse<DndAction>(action);
                settings.Dnd.ForwardTo = Str(d, "forwardTo");
                settings.Dnd.AllowFavorites = Bool(d, "allowFavorites", true);
                settings.Dnd.RepeatCallerMinutes = Int(d, "repeatCallerMinutes") ?? 0;
                if (d.TryGetProperty("schedule", out var s))
                {
                    settings.Dnd.Schedule.Enabled = Bool(s, "enabled", false);
                    foreach (var w in s.GetProperty("windows").EnumerateArray())
                        settings.Dnd.Schedule.Windows.Add(new DndWindow(Enum.Parse<DayOfWeek>(Str(w, "day")!),
                            TimeOnly.Parse(Str(w, "from")!, System.Globalization.CultureInfo.InvariantCulture),
                            TimeOnly.Parse(Str(w, "to")!, System.Globalization.CultureInfo.InvariantCulture)));
                }
            }
            var rules = new List<BlockRule>();
            if (c.TryGetProperty("rules", out var rs))
                foreach (var r in rs.EnumerateArray())
                    rules.Add(new BlockRule { Kind = Enum.Parse<BlockRuleKind>(Str(r, "kind")!), Pattern = Str(r, "pattern") ?? "", IsAllow = Bool(r, "allow", false) });
            var recent = c.TryGetProperty("recent", out var rec) ? rec.EnumerateArray().Select(x => Time(x.GetString()!)).ToArray() : [];
            var tzOffset = TimeSpan.FromMinutes(Int(c, "tzOffsetMinutes") ?? 120);
            var tz = TimeZoneInfo.CreateCustomTimeZone("vector", tzOffset, "vector", "vector");

            var ctx = new IncomingContext(account, Str(c, "number") ?? "", Bool(c, "anonymous", false), Bool(c, "favorite", false),
                Int(c, "activeCalls") ?? 0, Bool(c, "callWaiting", true), Time(Str(c, "now") ?? "2026-12-07T12:00:00+02:00"), tz, recent);
            var decision = IncomingCallPolicy.Decide(ctx, settings, rules);
            var e = c.GetProperty("expect");
            Check(failures, $"[{name}] kind", Str(e, "kind"), decision.Kind.ToString());
            Check(failures, $"[{name}] reason", Str(e, "reason"), decision.Reason);
            Check(failures, $"[{name}] target", Str(e, "target"), decision.Target);
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void T9_search()
    {
        var v = Load("t9.json");
        var failures = new List<string>();
        foreach (var c in v.GetProperty("encode").EnumerateArray())
            Check(failures, $"encode [{Str(c, "text")}]", Str(c, "t9"), T9.Encode(Str(c, "text")!));
        foreach (var c in v.GetProperty("matches").EnumerateArray())
            Check(failures, $"matches [{Str(c, "name")}] [{Str(c, "digits")}]", c.GetProperty("match").GetBoolean(),
                T9.Matches(T9.Encode(Str(c, "name")!), Str(c, "digits")!));
        Assert.Empty(failures);
    }

    // ---------------- contact import / export ----------------

    /// <summary>A contact as the vectors write it: only the fields both apps have.</summary>
    private static string Describe(Contact c) =>
        $"{c.FirstName}|{c.LastName}|{c.Company ?? "∅"}|{c.Email ?? "∅"}|{c.Notes ?? "∅"}|{(c.IsFavorite ? 1 : 0)}|" +
        string.Join(";", c.Phones.Select(p => $"{p.Label}={p.Number}"));

    private static Contact VectorContact(JsonElement e)
    {
        var c = new Contact
        {
            FirstName = Str(e, "first") ?? "", LastName = Str(e, "last") ?? "", Company = Str(e, "company"), Email = Str(e, "email"),
            Notes = Str(e, "notes"), IsFavorite = e.TryGetProperty("favorite", out var f) && f.GetBoolean(),
        };
        foreach (var p in e.GetProperty("phones").EnumerateArray())
            c.Phones.Add(new ContactPhone { Label = Enum.Parse<PhoneLabel>(Str(p, "label")!), Number = Str(p, "number")! });
        return c;
    }

    private static string Show(string s) => s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");

    [Fact]
    public async Task Interchange()
    {
        var v = Load("interchange.json");
        var failures = new List<string>();

        foreach (var c in v.GetProperty("csvEscape").EnumerateArray())
            Check(failures, $"csvEscape [{Show(Str(c, "input")!)}]", Show(Str(c, "output")!), Show(ContactInterchange.CsvEscape(Str(c, "input")!)));

        foreach (var c in v.GetProperty("parseCsv").EnumerateArray())
        {
            var expected = string.Join(" | ", c.GetProperty("rows").EnumerateArray().Select(r => string.Join(",", r.EnumerateArray().Select(x => "[" + Show(x.GetString()!) + "]"))));
            var actual = string.Join(" | ", ContactInterchange.ParseCsv(Str(c, "text")!).Select(r => string.Join(",", r.Select(x => "[" + Show(x) + "]"))));
            Check(failures, $"parseCsv [{Show(Str(c, "text")!)}]", expected, actual);
        }

        foreach (var (section, csv) in new[] { ("importCsv", true), ("importVcf", false) })
            foreach (var c in v.GetProperty(section).EnumerateArray())
            {
                using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Str(c, "text")!));
                var list = csv ? await ContactInterchange.ImportCsvAsync(input) : await ContactInterchange.ImportVcfAsync(input);
                var expected = c.GetProperty("contacts").EnumerateArray().Select(VectorContact).Select(Describe).ToList();
                Check(failures, $"{section} [{Str(c, "name")}] count", expected.Count, list.Count);
                for (var i = 0; i < Math.Min(expected.Count, list.Count); i++)
                    Check(failures, $"{section} [{Str(c, "name")}] #{i}", Show(expected[i]), Show(Describe(list[i])));
            }

        foreach (var (section, csv) in new[] { ("exportCsv", true), ("exportVcf", false) })
            foreach (var c in v.GetProperty(section).EnumerateArray())
            {
                var contacts = c.GetProperty("contacts").EnumerateArray().Select(VectorContact).ToList();
                using var output = new MemoryStream();
                if (csv) await ContactInterchange.ExportCsvAsync(contacts, output); else await ContactInterchange.ExportVcfAsync(contacts, output);
                var bytes = output.ToArray();
                var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                Check(failures, $"{section} [{Str(c, "name")}] BOM", csv, bom);
                var text = System.Text.Encoding.UTF8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
                Check(failures, $"{section} [{Str(c, "name")}] text", Show(Str(c, "text")!), Show(text));
            }

        Assert.Empty(failures);
    }

    [Fact]
    public void Caller_id()
    {
        var failures = new List<string>();
        var v = Load("caller-id.json");
        Check(failures, "maxNumbers", Int(v, "maxNumbers"), CallerIdRules.MaxNumbers);
        foreach (var c in v.GetProperty("normalize").EnumerateArray())
            Check(failures, $"normalize [{Str(c, "input")}]", Str(c, "expected"), CallerIdRules.Normalize(Str(c, "input")));
        foreach (var c in v.GetProperty("parseList").EnumerateArray())
        {
            var numbers = CallerIdRules.ParseList(Str(c, "input"), out var invalid);
            Check(failures, $"parseList [{Str(c, "input")}] numbers", string.Join("|", c.GetProperty("numbers").EnumerateArray().Select(x => x.GetString())), string.Join("|", numbers));
            Check(failures, $"parseList [{Str(c, "input")}] invalid", string.Join("|", c.GetProperty("invalid").EnumerateArray().Select(x => x.GetString())), string.Join("|", invalid));
        }
        foreach (var c in v.GetProperty("preferredIdentity").EnumerateArray())
        {
            var a = new SipAccount
            {
                Username = "101", Domain = Str(c, "domain")!, OutgoingCallerId = Str(c, "chosen"),
                AllowedCallerIds = c.GetProperty("allowed").EnumerateArray().Select(x => x.GetString()!).ToList(),
            };
            Check(failures, $"preferredIdentity {Str(c, "domain")} {Str(c, "chosen")}", Str(c, "expected"), CallerIdRules.PreferredIdentity(a));
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void Contact_photo()
    {
        var failures = new List<string>();
        var v = Load("contact-photo.json");
        Check(failures, "size", Int(v, "size"), ContactPhotoRules.Size);
        Check(failures, "maxFileBytes", v.GetProperty("maxFileBytes").GetInt64(), ContactPhotoRules.MaxFileBytes);
        Check(failures, "maxPixels", v.GetProperty("maxPixels").GetInt64(), ContactPhotoRules.MaxPixels);
        Check(failures, "maxAspect", Int(v, "maxAspect"), ContactPhotoRules.MaxAspect);
        foreach (var c in v.GetProperty("scaledSize").EnumerateArray())
        {
            var (w, h) = ContactPhotoRules.ScaledSize((uint)Int(c, "width")!.Value, (uint)Int(c, "height")!.Value);
            Check(failures, $"scaledSize {Int(c, "width")}x{Int(c, "height")}", $"{Int(c, "expectedWidth")}x{Int(c, "expectedHeight")}", $"{w}x{h}");
        }
        foreach (var c in v.GetProperty("acceptable").EnumerateArray())
            Check(failures, $"acceptable {Int(c, "width")}x{Int(c, "height")}", c.GetProperty("expected").GetBoolean(),
                  ContactPhotoRules.IsAcceptable((uint)Int(c, "width")!.Value, (uint)Int(c, "height")!.Value));
        foreach (var c in v.GetProperty("centerSquare").EnumerateArray())
        {
            var (x, y, side) = ContactPhotoRules.CenterSquare(Int(c, "width")!.Value, Int(c, "height")!.Value);
            Check(failures, $"centerSquare {Int(c, "width")}x{Int(c, "height")}", $"{Int(c, "x")},{Int(c, "y")},{Int(c, "side")}", $"{x},{y},{side}");
        }
        foreach (var c in v.GetProperty("storedName").EnumerateArray())
            Check(failures, $"storedName [{Str(c, "name")}]", c.GetProperty("expected").GetBoolean(), ContactPhotoRules.IsStoredFileName(Str(c, "name")));
        Assert.Empty(failures);
    }
}
