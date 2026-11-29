using System.Security.Cryptography;
using System.Text;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Infrastructure.Interchange;
using IVRTOP.Dialer.Security;
using IVRTOP.Dialer.Sip;
using IVRTOP.Dialer.Sip.Discovery;
using Xunit;

namespace IVRTOP.Dialer.Tests;

public class InterchangeTests
{
    [Fact]
    public async Task Csv_roundtrip_keeps_hebrew_and_numbers()
    {
        var c = new Contact { FirstName = "משה", LastName = "כהן, הבן", Company = "אהבת ישראל", Phones = [new ContactPhone { Number = "050-1234567", Label = PhoneLabel.Mobile }] };
        using var ms = new MemoryStream();
        await ContactInterchange.ExportCsvAsync([c], ms);
        ms.Position = 0;
        var back = await ContactInterchange.ImportCsvAsync(ms);
        Assert.Single(back);
        Assert.Equal("כהן, הבן", back[0].LastName);
        Assert.Equal("050-1234567", back[0].Phones[0].Number);
    }

    [Theory]
    [InlineData("=HYPERLINK(\"x\")", "'=HYPERLINK(\"\"x\"\")")]
    [InlineData("+972501234567", "+972501234567")]
    [InlineData("@SUM(1)", "'@SUM(1)")]
    public void Csv_escape_neutralizes_formulas(string input, string expectedCore) =>
        Assert.Contains(expectedCore, ContactInterchange.CsvEscape(input));

    [Fact]
    public async Task Vcf_import()
    {
        const string vcf = "BEGIN:VCARD\r\nVERSION:3.0\r\nN:Levi;Dana;;;\r\nFN:Dana Levi\r\nTEL;TYPE=CELL:+972521112233\r\nTEL;TYPE=WORK:03-5551234\r\nORG:Acme\r\nEND:VCARD\r\n";
        var list = await ContactInterchange.ImportVcfAsync(new MemoryStream(Encoding.UTF8.GetBytes(vcf)));
        var c = Assert.Single(list);
        Assert.Equal("Dana", c.FirstName);
        Assert.Equal(2, c.Phones.Count);
        Assert.Equal(PhoneLabel.Mobile, c.Phones[0].Label);
    }
}

public class CryptoTests
{
    [Fact]
    public void Signed_envelope_verifies_and_detects_tampering()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spki = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var verifier = new SignatureVerifier(new Dictionary<string, string> { ["k1"] = spki });
        var payload = Encoding.UTF8.GetBytes("{\"type\":\"ivrtop-profile\"}");
        var sig = Convert.ToBase64String(key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var b64url = Convert.ToBase64String(payload).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var env = new SignedEnvelope("k1", b64url, sig);
        Assert.True(env.TryVerify(verifier, out var json));
        Assert.Contains("ivrtop-profile", json);

        var tampered = env with { Payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"type\":\"evil\"}")).TrimEnd('=') };
        Assert.False(tampered.TryVerify(verifier, out _));
        Assert.False((env with { Kid = "unknown" }).TryVerify(verifier, out _));
    }

    [Fact]
    public void Placeholder_keys_fail_closed() =>
        Assert.False(new SignatureVerifier().Verify("ivrtop-2026-01", [1, 2, 3], "AAAA"));

    [Fact]
    public void Replay_guard_rejects_duplicates_and_stale()
    {
        var g = new ReplayGuard(TimeSpan.FromMinutes(10));
        var now = DateTimeOffset.UtcNow;
        Assert.True(g.TryAccept("n1", now, now));
        Assert.False(g.TryAccept("n1", now, now));
        Assert.False(g.TryAccept("n2", now.AddHours(-1), now));
    }

    [Fact]
    public async Task Dpapi_store_roundtrip_and_files_are_not_plaintext()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ivrtop-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DpapiCredentialStore(dir);
            await store.SetAsync("sip:abc", "Pa$$w0rd-שלום");
            Assert.Equal("Pa$$w0rd-שלום", await store.GetAsync("sip:abc"));
            foreach (var f in Directory.GetFiles(dir))
                Assert.DoesNotContain("Pa$$w0rd", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(f)));
            await store.DeleteAsync("sip:abc");
            Assert.Null(await store.GetAsync("sip:abc"));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class SipTests
{
    [Theory]
    [InlineData("\"Moshe Cohen\" <sip:0501234567@pbx;user=phone>", "Moshe Cohen", "sip:0501234567@pbx;user=phone")]
    [InlineData("<sip:100@pbx>", null, "sip:100@pbx")]
    [InlineData("sip:100@pbx", null, "sip:100@pbx")]
    public void Name_addr_parsing(string input, string? name, string uri)
    {
        var (n, u) = SipUriUtil.ParseNameAddr(input);
        Assert.Equal(name, n);
        Assert.Equal(uri, u);
    }

    [Fact]
    public void Destination_uses_account_domain_transport_and_strips_dtmf_tail()
    {
        var acc = new SipAccount { Username = "100", Domain = "pbx.example.com", Transport = SipTransport.Tls, DialFormat = DialNumberFormat.IsraeliLocal };
        var uri = SipUriUtil.BuildDestination(Core.Phone.PhoneNumberNormalizer.Parse("+972-50-123-4567,,12"), acc, "972");
        Assert.Equal("sip:0501234567@pbx.example.com;transport=tls", uri);
    }

    [Fact]
    public void Account_config_never_downgrades_and_escapes_display_name()
    {
        var acc = new SipAccount { DisplayName = "Office \"Main\"", Username = "100", Domain = "pbx.example.com", Transport = SipTransport.Tls, Srtp = SrtpMode.Mandatory };
        var cfg = SipUriUtil.BuildConfig(acc, "pw", null, "11111111-2222-3333-4444-555555555555");
        Assert.Equal("\"Office \\\"Main\\\"\" <sip:100@pbx.example.com>", cfg.IdUri);
        Assert.Equal("sip:pbx.example.com;transport=tls", cfg.RegistrarUri);
        Assert.True(cfg.SecureSignalingRequired);
    }

    [Theory]
    [InlineData("pbx.example.com", "pbx.example.com", null)]
    [InlineData("pbx.example.com:5080", "pbx.example.com", 5080)]
    [InlineData("sip:pbx.example.com", "pbx.example.com", null)]
    [InlineData("[2001:db8::1]:5061", "2001:db8::1", 5061)]
    public void Host_port_split(string input, string host, int? port)
    {
        var (h, p) = SipAutoDetector.SplitHostPort(input);
        Assert.Equal(host, h);
        Assert.Equal(port, p);
    }
}
