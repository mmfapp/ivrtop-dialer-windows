using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using Xunit;

namespace IVRTOP.Dialer.Tests;

public class PhoneNumberNormalizerTests
{
    [Theory]
    [InlineData("050-123-4567", "0501234567", DialTargetKind.PhoneNumber)]
    [InlineData("(050) 123 45 67", "0501234567", DialTargetKind.PhoneNumber)]
    [InlineData("+972 50-123-4567", "+972501234567", DialTargetKind.PhoneNumber)]
    [InlineData("‎050‏-1234567", "0501234567", DialTargetKind.PhoneNumber)] // LRM/RLM from Hebrew text
    [InlineData("*72", "*72", DialTargetKind.FeatureCode)]
    [InlineData("#31#0501234567", "#31#0501234567", DialTargetKind.FeatureCode)]
    [InlineData("101", "101", DialTargetKind.Extension)]
    [InlineData("03-1234567,,12", "031234567,,12", DialTargetKind.PhoneNumber)]
    [InlineData("tel:+972-3-1234567;ext=55", "+97231234567,55", DialTargetKind.PhoneNumber)]
    [InlineData("callto://0501234567", "0501234567", DialTargetKind.PhoneNumber)]
    [InlineData("０５０１２３４５６７", "0501234567", DialTargetKind.PhoneNumber)] // full-width digits
    public void Parse_normalizes_without_breaking_codes(string input, string expected, DialTargetKind kind)
    {
        var t = PhoneNumberNormalizer.Parse(input);
        Assert.Equal(kind, t.Kind);
        Assert.Equal(expected, t.Value);
    }

    [Theory]
    [InlineData("sip:100@pbx.example.com", "sip:100@pbx.example.com")]
    [InlineData("100@pbx.example.com", "sip:100@pbx.example.com")]
    [InlineData("<sip:200@pbx.example.com?Subject=x>", "sip:200@pbx.example.com")] // URI headers stripped
    public void Parse_sip_uri(string input, string expected)
    {
        var t = PhoneNumberNormalizer.Parse(input);
        Assert.Equal(DialTargetKind.SipUri, t.Kind);
        Assert.Equal(expected, t.Value);
    }

    [Theory]
    [InlineData("sip:100@pbx\r\nVia: evil")]
    [InlineData("sip:a b@pbx")]
    [InlineData("abc")]
    [InlineData("")]
    public void Parse_rejects_garbage_and_injection(string input)
    {
        var t = PhoneNumberNormalizer.Parse(input);
        Assert.True(t.Kind is DialTargetKind.Invalid or DialTargetKind.Empty);
    }

    [Theory]
    [InlineData("+972501234567", "0501234567")]
    [InlineData("00972501234567", "0501234567")]
    [InlineData("050-123-4567", "0501234567")]
    [InlineData("+14155550100", "0014155550100")]
    [InlineData("0501234567,,12", "0501234567")]
    public void MatchKey_unifies_formats(string input, string expected) =>
        Assert.Equal(expected, PhoneNumberNormalizer.ToMatchKey(input));

    [Theory]
    [InlineData("+972501234567", DialNumberFormat.IsraeliLocal, "0501234567")]
    [InlineData("0501234567", DialNumberFormat.E164, "+972501234567")]
    [InlineData("*72", DialNumberFormat.E164, "*72")]
    [InlineData("+972501234567,123", DialNumberFormat.IsraeliLocal, "0501234567,123")]
    [InlineData("101", DialNumberFormat.E164, "101")]
    public void ApplyDialFormat(string input, DialNumberFormat f, string expected) =>
        Assert.Equal(expected, PhoneNumberNormalizer.ApplyDialFormat(input, f));

    [Theory]
    [InlineData("0501234567", "050-123-4567")]
    [InlineData("021234567", "02-123-4567")]
    [InlineData("101", "101")]
    public void FormatForDisplay(string input, string expected) =>
        Assert.Equal(expected, PhoneNumberNormalizer.FormatForDisplay(input));
}

public class T9Tests
{
    [Fact]
    public void Encodes_latin_and_hebrew()
    {
        Assert.Equal("5646", T9.Encode("John"));
        Assert.Equal("3335", T9.Encode("אבגי"));   // א ב ג on 3, י on 5
        Assert.Equal("4 4", T9.Encode("מ ם"));      // final mem maps like mem
    }

    [Fact]
    public void Matches_word_starts()
    {
        var enc = T9.Encode("Moshe Cohen");
        Assert.True(T9.Matches(enc, "667"));   // "Mos" = 6 6 7
        Assert.True(T9.Matches(enc, "264"));   // "Coh" = 2 6 4
        Assert.False(T9.Matches(enc, "999"));
    }
}
