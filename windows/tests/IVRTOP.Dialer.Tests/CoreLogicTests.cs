using IVRTOP.Dialer.Core.Activation;
using IVRTOP.Dialer.Core.Calls;
using IVRTOP.Dialer.Core.Infrastructure;
using IVRTOP.Dialer.Core.Integrations;
using IVRTOP.Dialer.Core.Policies;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IVRTOP.Dialer.Tests;

public class CallStateMachineTests
{
    private static CallStateMachine New() => new(NullLogger<CallStateMachine>.Instance);

    [Fact]
    public void Outgoing_happy_path()
    {
        var fsm = New();
        var s = fsm.Create(CallDirection.Outgoing, Guid.NewGuid(), "sip:1@x", "1", null);
        Assert.True(fsm.TryFire(s.Id, CallTrigger.Dial));
        Assert.True(fsm.TryFire(s.Id, CallTrigger.Provisional180));
        Assert.Equal(CallState.RemoteRinging, s.State);
        Assert.True(fsm.TryFire(s.Id, CallTrigger.Provisional183));
        Assert.Equal(CallState.EarlyMedia, s.State);
        Assert.True(fsm.TryFire(s.Id, CallTrigger.Confirmed, 200));
        Assert.Equal(CallState.Active, s.State);
        Assert.NotNull(s.AnsweredAt);
        Assert.True(fsm.TryFire(s.Id, CallTrigger.Disconnected, 200));
        Assert.Equal(CallState.Ended, s.State);
        Assert.Equal(CallOutcome.Answered, s.Outcome);
    }

    [Fact]
    public void Invalid_transition_is_rejected_and_state_unchanged()
    {
        var fsm = New();
        var s = fsm.Create(CallDirection.Incoming, Guid.NewGuid(), "sip:1@x", "1", null);
        fsm.TryFire(s.Id, CallTrigger.Incoming);
        Assert.False(fsm.TryFire(s.Id, CallTrigger.HoldLocal)); // cannot hold a ringing call
        Assert.Equal(CallState.IncomingRinging, s.State);
    }

    [Fact]
    public void Hold_and_resume()
    {
        var fsm = New();
        var s = fsm.Create(CallDirection.Outgoing, Guid.NewGuid(), "sip:1@x", "1", null);
        fsm.TryFire(s.Id, CallTrigger.Dial);
        fsm.TryFire(s.Id, CallTrigger.Confirmed);
        Assert.True(fsm.TryFire(s.Id, CallTrigger.HoldLocal));
        Assert.Equal(CallState.LocalHold, s.State);
        Assert.True(fsm.TryFire(s.Id, CallTrigger.ResumeLocal));
        Assert.Equal(CallState.Active, s.State);
    }

    [Theory]
    [InlineData(false, null, CallOutcome.Missed)]
    [InlineData(true, null, CallOutcome.Rejected)]
    [InlineData(false, "Call completed elsewhere | SIP;cause=200;text=\"Call completed elsewhere\"", CallOutcome.AnsweredElsewhere)]
    public void Incoming_outcomes(bool localHangup, string? reason, CallOutcome expected)
    {
        var fsm = New();
        var s = fsm.Create(CallDirection.Incoming, Guid.NewGuid(), "sip:1@x", "1", null);
        fsm.TryFire(s.Id, CallTrigger.Incoming);
        s.HangupRequestedLocally = localHangup;
        s.EndReason = reason;
        fsm.TryFire(s.Id, CallTrigger.Disconnected, 487, reason);
        Assert.Equal(expected, s.Outcome);
    }

    [Theory]
    [InlineData(486, CallOutcome.Busy)]
    [InlineData(480, CallOutcome.NoAnswer)]
    [InlineData(404, CallOutcome.Failed)]
    public void Outgoing_failure_outcomes(int status, CallOutcome expected)
    {
        var fsm = New();
        var s = fsm.Create(CallDirection.Outgoing, Guid.NewGuid(), "sip:1@x", "1", null);
        fsm.TryFire(s.Id, CallTrigger.Dial);
        fsm.TryFire(s.Id, CallTrigger.Disconnected, status);
        Assert.Equal(expected, s.Outcome);
    }

    [Fact]
    public void StateChanged_raised_once_per_transition()
    {
        var fsm = New();
        var count = 0;
        fsm.StateChanged += (_, _) => count++;
        var s = fsm.Create(CallDirection.Outgoing, Guid.NewGuid(), "sip:1@x", "1", null);
        fsm.TryFire(s.Id, CallTrigger.Dial);
        fsm.TryFire(s.Id, CallTrigger.Provisional180);
        fsm.TryFire(s.Id, CallTrigger.Provisional180); // same state → no event
        Assert.Equal(2, count);
    }
}

public class IncomingPolicyTests
{
    private static IncomingContext Ctx(SipAccount? acc = null, string number = "0501234567", bool anon = false, bool fav = false, int active = 0) =>
        new(acc ?? new SipAccount { Username = "100", Domain = "x" }, number, anon, fav, active, true, DateTimeOffset.UtcNow, TimeZoneInfo.Utc, []);

    [Fact]
    public void Rings_by_default() =>
        Assert.Equal(IncomingDecisionKind.Ring, IncomingCallPolicy.Decide(Ctx(), new AppSettings(), []).Kind);

    [Fact]
    public void Blocks_exact_number_in_any_format()
    {
        var rules = new[] { new BlockRule { Kind = BlockRuleKind.ExactNumber, Pattern = "+972501234567" } };
        Assert.Equal(IncomingDecisionKind.Block, IncomingCallPolicy.Decide(Ctx(number: "0501234567"), new AppSettings(), rules).Kind);
    }

    [Fact]
    public void Blocks_prefix_and_anonymous()
    {
        var rules = new[] { new BlockRule { Kind = BlockRuleKind.Prefix, Pattern = "1700" } };
        Assert.Equal(IncomingDecisionKind.Block, IncomingCallPolicy.Decide(Ctx(number: "1700123456"), new AppSettings(), rules).Kind);
        Assert.Equal(IncomingDecisionKind.Block, IncomingCallPolicy.Decide(Ctx(number: "", anon: true), new AppSettings { BlockAnonymous = true }, []).Kind);
    }

    [Fact]
    public void Dnd_silences_but_favorites_break_through()
    {
        var s = new AppSettings();
        s.Dnd.ManualOn = true;
        Assert.Equal(IncomingDecisionKind.RingSilently, IncomingCallPolicy.Decide(Ctx(), s, []).Kind);
        Assert.Equal(IncomingDecisionKind.Ring, IncomingCallPolicy.Decide(Ctx(fav: true), s, []).Kind);
    }

    [Fact]
    public void Dnd_expires()
    {
        var s = new AppSettings();
        s.Dnd.ManualOn = true;
        s.Dnd.Until = DateTimeOffset.UtcNow.AddMinutes(-1);
        Assert.Equal(IncomingDecisionKind.Ring, IncomingCallPolicy.Decide(Ctx(), s, []).Kind);
    }

    [Fact]
    public void Dnd_voicemail_redirect_requires_voicemail_number()
    {
        var s = new AppSettings();
        s.Dnd.ManualOn = true;
        s.Dnd.Action = DndAction.Voicemail;
        Assert.Equal(IncomingDecisionKind.RingSilently, IncomingCallPolicy.Decide(Ctx(), s, []).Kind);
        var acc = new SipAccount { Username = "100", Domain = "x", VoicemailNumber = "*97" };
        var d = IncomingCallPolicy.Decide(Ctx(acc), s, []);
        Assert.Equal(IncomingDecisionKind.RedirectVoicemail, d.Kind);
        Assert.Equal("*97", d.Target);
    }

    [Fact]
    public void Overnight_schedule_window()
    {
        var sched = new DndSchedule { Enabled = true, Windows = [new DndWindow(DayOfWeek.Friday, new TimeOnly(22, 0), new TimeOnly(7, 0))] };
        var fri23 = new DateTimeOffset(2026, 11, 27, 23, 0, 0, TimeSpan.Zero); // Friday
        var sat06 = new DateTimeOffset(2026, 11, 28, 6, 0, 0, TimeSpan.Zero);
        var sat08 = new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero);
        Assert.True(DndEvaluator.IsInSchedule(sched, fri23));
        Assert.True(DndEvaluator.IsInSchedule(sched, sat06));
        Assert.False(DndEvaluator.IsInSchedule(sched, sat08));
    }

    [Fact]
    public void Busy_when_call_waiting_disabled()
    {
        var s = new AppSettings { CallWaitingEnabled = false };
        Assert.Equal(IncomingDecisionKind.Reject, IncomingCallPolicy.Decide(Ctx(active: 1), s, []).Kind);
    }
}

public class ActivationParserTests
{
    [Fact]
    public void Web_setup_link_user_and_pass_only_uses_default_domain()
    {
        var r = ActivationParser.FromUri("https://ivr.top/dialer/windows?user=101&pass=S3cr%26t!");
        Assert.Equal(ActivationKind.Setup, r.Kind);
        Assert.True(SetupLink.TryParse(r.Parameters, out var list, out _));
        var d = Assert.Single(list);
        Assert.Equal(SetupLink.DefaultDomain, d.Domain);
        Assert.Equal("101", d.Username);
        Assert.Equal("S3cr&t!", d.Password);
        Assert.Equal(SipTransport.Auto, d.Transport);
        Assert.DoesNotContain("S3cr", d.ToString());
    }

    [Fact]
    public void App_scheme_link_with_all_fields()
    {
        var r = ActivationParser.FromUri("ivrtop-dialer://setup?domain=pbx.example.com&user=101&pass=x&name=%D7%9E%D7%A9%D7%A8%D7%93&transport=tls&port=5061");
        Assert.Equal(ActivationKind.Setup, r.Kind);
        Assert.True(SetupLink.TryParse(r.Parameters, out var list, out _));
        var d = Assert.Single(list);
        Assert.Equal("pbx.example.com", d.Domain);
        Assert.Equal("משרד", d.DisplayName);
        Assert.Equal(SipTransport.Tls, d.Transport);
        Assert.Equal(5061, d.Port);
    }

    [Fact]
    public void Several_accounts_in_one_link()
    {
        Assert.True(SetupLink.TryParseText("https://ivr.top/dialer/windows?user=101&pass=a&user2=102&pass2=b&user3=103&pass3=c&domain3=other.example.com", out var list, out _));
        Assert.Equal(3, list.Count);
        Assert.Equal(new[] { "101", "102", "103" }, list.Select(x => x.Username));
        Assert.Equal(SetupLink.DefaultDomain, list[1].Domain);
        Assert.Equal("other.example.com", list[2].Domain);
        Assert.Equal("b", list[1].Password);
    }

    [Fact]
    public void Extra_accounts_inherit_first_domain()
    {
        Assert.True(SetupLink.TryParseText("https://ivr.top/dialer/windows?domain=pbx.example.com&user=101&pass=a&user2=102&pass2=b", out var list, out _));
        Assert.All(list, x => Assert.Equal("pbx.example.com", x.Domain));
    }

    [Fact]
    public void Duplicate_account_in_link_is_ignored()
    {
        Assert.True(SetupLink.TryParseText("https://ivr.top/dialer/windows?user=101&pass=a&user2=101&pass2=a", out var list, out _));
        Assert.Single(list);
    }

    [Theory]
    [InlineData("https://ivr.top/dialer/windows?user=101")]                                     // no password
    [InlineData("https://ivr.top/dialer/windows?pass=x")]                                       // no user
    [InlineData("https://ivr.top/dialer/windows?user=101&pass=a&user2=102")]                    // 2nd account without password
    [InlineData("https://evil.example.com/dialer/windows?user=101&pass=x")]                        // other host
    [InlineData("https://ivr.top/other?user=101&pass=x")]                               // other path
    [InlineData("http://ivr.top/dialer/windows?user=101&pass=x")]                               // not https
    [InlineData("ivrtop-dialer://setup?domain=bad host&user=101&pass=x")]
    [InlineData("ivrtop-dialer://setup?user=10%3C1&pass=x")]                               // '<' in user
    [InlineData("ivrtop-dialer://setup?user=101&pass=x&port=70000")]
    [InlineData("ivrtop-dialer://setup?user=101&pass=x&transport=carrier-pigeon")]
    [InlineData("ivrtop-dialer://call?number=0501234567&pass=x")]                          // credentials only allowed on setup
    [InlineData("ivrtop-dialer://format-disk")]
    [InlineData("javascript:alert(1)")]
    public void Rejects_bad_links(string uri) => Assert.Equal(ActivationKind.Invalid, ActivationParser.FromUri(uri).Kind);

    [Theory]
    [InlineData("https://ivr.top/dialer/windows#user=101&pass=secret", "101", null)]
    [InlineData("https://www.ivr.top/dialer/windows/?user=101&pass=secret&domain=pbx.example.com:5080", "101", 5080)]
    [InlineData("ivrtop-dialer://setup?u=200&p=secret", "200", null)]
    [InlineData("user=101&pass=secret", "101", null)]
    public void Pasted_links_are_understood(string text, string user, int? port)
    {
        Assert.True(SetupLink.TryParseText(text, out var list, out _));
        var d = Assert.Single(list);
        Assert.Equal(user, d.Username);
        Assert.Equal("secret", d.Password);
        Assert.Equal(port, d.Port);
    }

    [Fact]
    public void Link_maps_to_account()
    {
        Assert.True(SetupLink.TryParseText("https://ivr.top/dialer/windows?user=0501234567&pass=x&transport=tls", out var list, out _));
        var a = SetupLink.ToAccount(list[0]);
        Assert.Equal(SipTransport.Tls, a.Transport);
        Assert.Equal(SrtpMode.Optional, a.Srtp);
        Assert.Equal("0501234567", a.PhoneNumber);
        Assert.Equal(SetupLink.DefaultDomain, a.Domain);
    }

    [Theory]
    [InlineData("tel:050-123-4567", "0501234567")]
    [InlineData("sip:100@pbx.example.com", "sip:100@pbx.example.com")]
    [InlineData("callto:+972501234567", "+972501234567")]
    [InlineData("ivrtop-dialer://call?number=0501234567", "0501234567")]
    public void Dial_links_prefill_only(string uri, string number)
    {
        var r = ActivationParser.FromUri(uri);
        Assert.Equal(ActivationKind.Dial, r.Kind);
        Assert.Equal(number, r.Get("number"));
    }

    [Fact]
    public void Command_line_background_and_uri()
    {
        Assert.Equal(ActivationKind.Background, ActivationParser.FromCommandLine(["--background"]).Kind);
        Assert.Equal(ActivationKind.Dial, ActivationParser.FromCommandLine(["--uri", "tel:101"]).Kind);
        // Unpackaged launch: Windows passes the exe path; it must not be parsed as a "c:" URI.
        Assert.Equal(ActivationKind.OpenMain, ActivationParser.FromCommandLine([@"C:\Program Files\IVRTOP\IVRTOP.Dialer.exe"]).Kind);
        Assert.Equal(ActivationKind.Setup, ActivationParser.FromCommandLine([@"C:\x\IVRTOP.Dialer.exe", "--uri", "ivrtop-dialer://setup?user=101&pass=x"]).Kind);
    }
}

public class SecurityHelpersTests
{
    [Theory]
    [InlineData("Authorization: Digest username=\"100\", response=\"abc123\"", "abc123")]
    [InlineData("{\"password\":\"s3cret!\"}", "s3cret!")]
    [InlineData("https://dialer.ivr.top/setup?token=ABCDEF0123456789", "ABCDEF0123456789")]
    [InlineData("https://ivr.top/dialer/windows?user=1&pass=TopSecret99", "TopSecret99")]
    [InlineData("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:WVNfX19zZW1jdGwgKCkgewkyMjA7fQp9CnVubGVz", "WVNfX19zZW1jdGwgKCkgewkyMjA7fQp9CnVubGVz")]
    [InlineData("Bearer eyJhbGciOi.payload.sig", "eyJhbGciOi")]
    public void Redactor_removes_secrets(string input, string secret)
    {
        var r = LogRedactor.Redact(input);
        Assert.DoesNotContain(secret, r);
        Assert.Contains("[REDACTED]", r);
    }

    [Fact]
    public void Url_template_expands_and_encodes()
    {
        var u = UrlTemplate.Expand("https://crm.example.com/s?p={caller}&n={name}", new Dictionary<string, string?> { ["caller"] = "+972501234567", ["name"] = "משה כהן" }, ["crm.example.com"]);
        Assert.NotNull(u);
        Assert.Contains("%2B972501234567", u!.AbsoluteUri);
    }

    [Theory]
    [InlineData("http://crm.example.com/{caller}")]
    [InlineData("https://evil.example.com/{caller}")]
    [InlineData("https://crm.example.com/{password}")]
    [InlineData("https://user:pw@crm.example.com/{caller}")]
    public void Url_template_rejects_unsafe(string template) =>
        Assert.False(UrlTemplate.Validate(template, ["crm.example.com"], out _));

    [Fact]
    public void Wildcard_hosts() => Assert.True(UrlTemplate.IsHostAllowed("a.ivr.top", ["*.ivr.top"]));

    [Fact]
    public void Backoff_grows_and_caps()
    {
        var b = new ExponentialBackoff(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(5), new Random(1));
        var delays = Enumerable.Range(0, 12).Select(_ => b.Next()).ToArray();
        Assert.True(delays[0] >= TimeSpan.FromSeconds(1) && delays[0] <= TimeSpan.FromSeconds(2));
        Assert.All(delays, d => Assert.True(d <= TimeSpan.FromMinutes(5)));
        Assert.True(delays[^1] >= TimeSpan.FromMinutes(2.5));
    }

    [Fact]
    public void Mos_estimate_reasonable()
    {
        Assert.True(CallQuality.EstimateMosX10(20, 2, 0) >= 42);
        Assert.True(CallQuality.EstimateMosX10(400, 40, 10) < 30);
    }
}

public class StoreInstallCodeTests
{
    [Theory]
    [InlineData("AbCdEfGhIjKlMnOpQrStUv12", true)]
    [InlineData("AbCdEfGhIjKlMnOpQrStUv1", false)]    // 23
    [InlineData("AbCdEfGhIjKlMnOpQrStUv123", false)]  // 25
    [InlineData("AbCdEfGhIjKlMnOpQrStUv1-", false)]
    [InlineData("AbCdEfGhIjKlMnOpQrStUv1 ", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Code_must_be_24_ascii_letters_or_digits(string? code, bool valid) =>
        Assert.Equal(valid, StoreInstallCode.IsValidCode(code));

    [Fact]
    public void Code_rejects_non_ascii_letters_and_digits() =>
        Assert.False(StoreInstallCode.IsValidCode("אבגדהוזחטיכלמנסעפצקרשתאב"));

    [Fact]
    public void Request_body_is_json_with_code() =>
        Assert.Equal("{\"code\":\"AbCdEfGhIjKlMnOpQrStUv12\"}", StoreInstallCode.BuildRequestJson("AbCdEfGhIjKlMnOpQrStUv12"));

    [Fact]
    public void License_json_custom_policy_field()
    {
        Assert.Equal("AbCdEfGhIjKlMnOpQrStUv12", StoreInstallCode.ReadCampaignIdFromLicenseJson("{\"customPolicyField1\":\"AbCdEfGhIjKlMnOpQrStUv12\",\"other\":1}"));
        Assert.Null(StoreInstallCode.ReadCampaignIdFromLicenseJson("{\"other\":1}"));
        Assert.Null(StoreInstallCode.ReadCampaignIdFromLicenseJson("{\"customPolicyField1\":5}"));
        Assert.Null(StoreInstallCode.ReadCampaignIdFromLicenseJson("not json"));
        Assert.Null(StoreInstallCode.ReadCampaignIdFromLicenseJson(""));
        Assert.Null(StoreInstallCode.ReadCampaignIdFromLicenseJson(null));
    }

    [Fact]
    public void Redeem_answer_with_setup_parses_like_a_link()
    {
        Assert.True(StoreInstallCode.TryReadSetup("{\"ok\":true,\"setup\":\"u=101&p=S3cr%26t!&name=%D7%9E%D7%A9%D7%A8%D7%93\"}", out var p));
        Assert.True(SetupLink.TryParse(p, out var list, out _));
        var d = Assert.Single(list);
        Assert.Equal(SetupLink.DefaultDomain, d.Domain);
        Assert.Equal("101", d.Username);
        Assert.Equal("S3cr&t!", d.Password);
        Assert.Equal("משרד", d.DisplayName);
    }

    [Theory]
    [InlineData("{\"ok\":false,\"setup\":\"u=101&p=x\"}")]
    [InlineData("{\"ok\":\"true\",\"setup\":\"u=101&p=x\"}")]
    [InlineData("{\"ok\":true}")]
    [InlineData("{\"ok\":true,\"setup\":\"\"}")]
    [InlineData("{\"ok\":true,\"setup\":\"u=101\"}")]               // no password
    [InlineData("{\"ok\":true,\"setup\":\"u=1 01&p=x\"}")]          // bad user
    [InlineData("{\"ok\":true,\"setup\":\"u=101&p=x&d=bad_host!\"}")] // bad domain
    [InlineData("[1,2]")]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData(null)]
    public void Redeem_answer_without_valid_setup_is_rejected(string? json) =>
        Assert.False(StoreInstallCode.TryReadSetup(json, out _));

    [Fact]
    public void Redeem_answer_with_oversized_setup_is_rejected() =>
        Assert.False(StoreInstallCode.TryReadSetup("{\"ok\":true,\"setup\":\"u=101&p=x&name=" + new string('a', StoreInstallCode.MaxSetupLength) + "\"}", out _));

    [Fact]
    public void Store_link_cid_is_redacted_in_logs() =>
        Assert.DoesNotContain("AbCdEfGhIjKlMnOpQrStUv12", LogRedactor.Redact("https://apps.microsoft.com/detail/x?cid=AbCdEfGhIjKlMnOpQrStUv12"));
}
