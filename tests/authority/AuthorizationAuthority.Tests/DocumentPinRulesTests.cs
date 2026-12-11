using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Contracts.V1;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>BL-DOCSEC-01 DS-2a (§5.4 "Format"): the pure PIN rules, each refusal with its own reason code, in the documented order.</summary>
public sealed class DocumentPinRulesTests
{
    [Theory]
    [InlineData("482915")]
    [InlineData("730264")]
    [InlineData("5820193")]
    [InlineData("38571946")]
    [InlineData("195728364051")]
    [InlineData("29021999")] // not a date: 1999 is not a leap year, and 2902 is not a year of 1900–2099
    [InlineData("31041999")] // April has 30 days
    public void AcceptablePinsPass(string pin) => Assert.Null(DocumentPinRules.Validate(pin));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567890123")]
    [InlineData("48291a")]
    [InlineData(" 482915")]
    [InlineData("482915\n")]
    [InlineData("４８２９１５")] // full-width digits are not ASCII digits
    [InlineData("٤٨٢٩١٥")] // Arabic-Indic digits
    public void NonDigitsAndWrongLengthsAreFormatRefusals(string? pin) => Assert.Equal(DocumentPinRuleCodes.Format, DocumentPinRules.Validate(pin));

    [Theory]
    [InlineData("000000", DocumentPinRuleCodes.AllSameDigits)]
    [InlineData("777777777777", DocumentPinRuleCodes.AllSameDigits)]
    [InlineData("123456", DocumentPinRuleCodes.SequentialRun)]
    [InlineData("987654", DocumentPinRuleCodes.SequentialRun)]
    [InlineData("890123", DocumentPinRuleCodes.SequentialRun)]
    [InlineData("109876", DocumentPinRuleCodes.SequentialRun)]
    [InlineData("345678901", DocumentPinRuleCodes.SequentialRun)]
    [InlineData("121212", DocumentPinRuleCodes.RepeatedPattern)]
    [InlineData("123123", DocumentPinRuleCodes.RepeatedPattern)]
    [InlineData("1231231", DocumentPinRuleCodes.RepeatedPattern)]
    [InlineData("12341234", DocumentPinRuleCodes.RepeatedPattern)]
    [InlineData("696969", DocumentPinRuleCodes.RepeatedPattern)]
    [InlineData("251299", DocumentPinRuleCodes.DateShaped)] // DDMMYY
    [InlineData("122599", DocumentPinRuleCodes.DateShaped)] // MMDDYY
    [InlineData("991225", DocumentPinRuleCodes.DateShaped)] // YYMMDD
    [InlineData("290201", DocumentPinRuleCodes.DateShaped)] // 29 February with an unknown century
    [InlineData("25121999", DocumentPinRuleCodes.DateShaped)] // DDMMYYYY
    [InlineData("12251999", DocumentPinRuleCodes.DateShaped)] // MMDDYYYY
    [InlineData("19991225", DocumentPinRuleCodes.DateShaped)] // YYYYMMDD
    [InlineData("29022000", DocumentPinRuleCodes.DateShaped)] // a leap day of a leap year
    [InlineData("01012099", DocumentPinRuleCodes.DateShaped)]
    [InlineData("159753", DocumentPinRuleCodes.Common)]
    [InlineData("147258", DocumentPinRuleCodes.Common)]
    [InlineData("314159", DocumentPinRuleCodes.Common)]
    [InlineData("13579246", DocumentPinRuleCodes.Common)]
    [InlineData("52013140", DocumentPinRuleCodes.Common)]
    public void WeakPinsAreRefusedWithTheirOwnReason(string pin, string reason) => Assert.Equal(reason, DocumentPinRules.Validate(pin));

    [Fact]
    public void YearsOutside1900To2099AndImpossibleDaysAreNotDates()
    {
        Assert.Null(DocumentPinRules.Validate("25121899"));
        Assert.Null(DocumentPinRules.Validate("31022010"));
        Assert.False(DocumentPinRules.DateShaped("00131999"));
        Assert.False(DocumentPinRules.DateShaped("1234567"));
    }

    [Fact]
    public void EveryReasonCodeIsDistinctAndListed()
    {
        Assert.Equal(6, DocumentPinRuleCodes.All.Distinct().Count());
        Assert.All(DocumentPinRuleCodes.All, code => Assert.StartsWith("DOCUMENT_PIN_", code, StringComparison.Ordinal));
    }
}
