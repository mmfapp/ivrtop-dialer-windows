using System.Text.Json;
using IVRTOP.Dialer.Core.Activation;
using IVRTOP.Dialer.Core.Infrastructure;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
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
}
