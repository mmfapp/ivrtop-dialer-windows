using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using Xunit;

namespace IVRTOP.Dialer.Tests;

public class CallerIdRulesTests
{
    [Theory]
    [InlineData("035551234", "035551234")]
    [InlineData(" 03-555 1234 ", "035551234")]
    [InlineData("+972 (3) 555.1234", "+97235551234")]
    [InlineData("1", null)]                                 // too short
    [InlineData("123456789012345678901", null)]             // too long
    [InlineData("03555x1234", null)]
    [InlineData("035551234>", null)]                        // could break out of <sip:...>
    [InlineData("035551234@evil", null)]
    [InlineData("0355\r\n51234", null)]
    [InlineData("++97235551234", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Normalizes_numbers(string? input, string? expected) => Assert.Equal(expected, CallerIdRules.Normalize(input));

    [Fact]
    public void Parses_the_editor_list()
    {
        var r = CallerIdRules.ParseList("035551234, 03-555-1234;0722223333\nabc\r\n+972501234567,,", out var bad);
        Assert.Equal(["035551234", "0722223333", "+972501234567"], r);
        Assert.Equal(["abc"], bad);
    }

    [Fact]
    public void List_is_capped()
    {
        var text = string.Join(",", Enumerable.Range(0, 30).Select(i => "0500000" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(CallerIdRules.MaxNumbers, CallerIdRules.ParseList(text, out var bad).Count);
        Assert.Empty(bad);
    }

    private static SipAccount Account(string? chosen, params string[] allowed) =>
        new() { Username = "101", Domain = "sip.ivr.top", AllowedCallerIds = [.. allowed], OutgoingCallerId = chosen };

    [Fact]
    public void Header_only_for_an_allowed_choice()
    {
        Assert.Equal("<sip:035551234@sip.ivr.top>", CallerIdRules.PreferredIdentity(Account("035551234", "035551234", "0722223333")));
        Assert.Equal("<sip:035551234@sip.ivr.top>", CallerIdRules.PreferredIdentity(Account("03-555-1234", "035551234")));
        Assert.Null(CallerIdRules.PreferredIdentity(Account(null, "035551234")));               // PBX default
        Assert.Null(CallerIdRules.PreferredIdentity(Account("0509999999", "035551234")));       // removed from the list
        Assert.Null(CallerIdRules.PreferredIdentity(Account("035551234")));                     // no list
    }

    [Theory]
    [InlineData("sip.ivr.top:5061", "<sip:035551234@sip.ivr.top:5061>")]
    [InlineData("10.0.0.5", "<sip:035551234@10.0.0.5>")]
    [InlineData("evil.com>;x=1", null)]
    [InlineData("a b", null)]
    public void Header_needs_a_plain_domain(string domain, string? expected)
    {
        var a = Account("035551234", "035551234");
        a.Domain = domain;
        Assert.Equal(expected, CallerIdRules.PreferredIdentity(a));
    }

    [Fact]
    public void Hand_edited_allowed_list_is_cleaned()
    {
        var a = Account(null, "03-555-1234", "035551234", "junk>", "0722223333");
        Assert.Equal(["035551234", "0722223333"], CallerIdRules.Allowed(a));
    }
}
