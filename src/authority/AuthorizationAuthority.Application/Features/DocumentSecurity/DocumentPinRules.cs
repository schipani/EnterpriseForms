using AuthorizationAuthority.Contracts.V1;

namespace AuthorizationAuthority.Application.Features.DocumentSecurity;

/// <summary>
/// BL-DOCSEC-01 DS-2a (§5.4 "Format"): the pure PIN rules. Digits only, 6 to 12 digits; refused, each with its own reason code: all digits
/// the same; an ascending or descending run (including runs that wrap, 890123); a repeated short pattern (121212, 123123); a date shape
/// (6 digits: DDMMYY, MMDDYY, YYMMDD; 8 digits: DDMMYYYY, MMDDYYYY, YYYYMMDD with years 1900–2099); a built-in blocklist of frequent 6- and
/// 8-digit PINs. No I/O and no allocation of the PIN beyond the caller's string; nothing is logged.
/// </summary>
public static class DocumentPinRules
{
    public const int MinimumLength = 6;
    public const int MaximumLength = 12;

    /// <summary>
    /// Frequent 6- and 8-digit PINs that the structural rules below do not already refuse (published frequency lists of human-chosen PINs,
    /// for example Wang et al., ASIA CCS 2017, and Markert et al., IEEE S&amp;P 2020, plus keypad and "love" patterns). Values the structural
    /// rules refuse (all same, runs, repeats, dates) are listed too where they are among the most frequent, so the list stays meaningful on its own.
    /// </summary>
    private static readonly HashSet<string> Blocklist = new(StringComparer.Ordinal)
    {
        // 6 digits
        "123456", "654321", "111111", "000000", "123123", "121212", "112233", "123321", "666666", "696969", "159753", "292513", "131313",
        "123654", "789456", "777777", "888888", "999999", "222222", "555555", "007007", "520520", "520131", "147258", "147852", "159357",
        "963852", "258258", "456456", "102030", "147369", "789789", "111222", "101010", "202020", "252525", "112358", "123789", "321321",
        "445566", "147147", "159159", "741852", "852456", "987654", "456789", "135790", "246810", "135246", "100200", "110110", "120120",
        "142536", "741963", "357159", "951753", "852963", "258456", "369258", "963741", "321654", "456123", "987456", "123987", "102938",
        "121314", "131415", "232323", "343434", "454545", "565656", "676767", "787878", "898989", "909090", "123012", "246802", "135791",
        "314159", "271828", "199999", "100000", "200000", "123000", "111000", "112211", "122112", "778899", "998877", "223344", "334455",
        "556677", "667788", "001122", "010203", "040506", "070809", "123412", "124578", "125478", "456852", "654123", "789123", "789654",
        // 8 digits
        "12345678", "11111111", "88888888", "87654321", "00000000", "12341234", "66666666", "11223344", "12121212", "99999999", "11112222",
        "12344321", "13141314", "22222222", "12312312", "12345679", "25802580", "14725836", "13579246", "24682468", "10203040", "11235813",
        "31415926", "52013140", "88889999", "12348765", "14789632", "15935728", "74108520", "96385274", "12369874", "98765432", "23456789",
        "01234567", "11221122", "12211221", "10101010", "20202020", "12301230", "11001100", "12131415", "21212121", "13131313", "33333333",
        "44444444", "55555555", "77777777", "12345612", "11223355", "52013145", "52052052", "14141414", "19191919", "11110000", "00001111",
    };

    /// <summary>The reason code the PIN is refused with, or null when it satisfies every rule.</summary>
    public static string? Validate(string? pin)
    {
        if (pin is null || pin.Length is < MinimumLength or > MaximumLength)
        {
            return DocumentPinRuleCodes.Format;
        }

        foreach (var c in pin)
        {
            if (c is < '0' or > '9')
            {
                return DocumentPinRuleCodes.Format;
            }
        }

        if (AllSame(pin))
        {
            return DocumentPinRuleCodes.AllSameDigits;
        }

        if (SequentialRun(pin))
        {
            return DocumentPinRuleCodes.SequentialRun;
        }

        if (RepeatedPattern(pin))
        {
            return DocumentPinRuleCodes.RepeatedPattern;
        }

        if (DateShaped(pin))
        {
            return DocumentPinRuleCodes.DateShaped;
        }

        return Blocklist.Contains(pin) ? DocumentPinRuleCodes.Common : null;
    }

    /// <summary>Every digit equal.</summary>
    public static bool AllSame(string digits)
    {
        for (var i = 1; i < digits.Length; i++)
        {
            if (digits[i] != digits[0])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Each digit is the previous plus one, or each is the previous minus one, modulo 10 (so 890123 and 109876 are runs).</summary>
    public static bool SequentialRun(string digits)
    {
        bool Run(int step)
        {
            for (var i = 1; i < digits.Length; i++)
            {
                if ((digits[i - 1] - '0' + step + 10) % 10 != digits[i] - '0')
                {
                    return false;
                }
            }

            return true;
        }

        return Run(1) || Run(-1);
    }

    /// <summary>The PIN repeats a pattern of at most half its length (121212, 123123, 1212121, 12341234).</summary>
    public static bool RepeatedPattern(string digits)
    {
        for (var period = 1; period <= digits.Length / 2; period++)
        {
            var periodic = true;
            for (var i = period; i < digits.Length && periodic; i++)
            {
                periodic = digits[i] == digits[i - period];
            }

            if (periodic)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>6 digits: DDMMYY, MMDDYY or YYMMDD (any two-digit year); 8 digits: DDMMYYYY, MMDDYYYY or YYYYMMDD with a year of 1900–2099.</summary>
    public static bool DateShaped(string digits)
    {
        static int Two(string s, int at) => ((s[at] - '0') * 10) + (s[at + 1] - '0');
        static int Four(string s, int at) => (Two(s, at) * 100) + Two(s, at + 2);

        if (digits.Length == 6)
        {
            // A two-digit year is any value 00–99; February 29 is accepted for every two-digit year (the century is unknown).
            return ValidDay(Two(digits, 0), Two(digits, 2), null)
                   || ValidDay(Two(digits, 2), Two(digits, 0), null)
                   || ValidDay(Two(digits, 4), Two(digits, 2), null);
        }

        if (digits.Length == 8)
        {
            var trailingYear = Four(digits, 4);
            var leadingYear = Four(digits, 0);
            return (trailingYear is >= 1900 and <= 2099 && (ValidDay(Two(digits, 0), Two(digits, 2), trailingYear) || ValidDay(Two(digits, 2), Two(digits, 0), trailingYear)))
                   || (leadingYear is >= 1900 and <= 2099 && ValidDay(Two(digits, 6), Two(digits, 4), leadingYear));
        }

        return false;
    }

    private static bool ValidDay(int day, int month, int? year)
    {
        if (month is < 1 or > 12 || day < 1)
        {
            return false;
        }

        var maximum = month switch
        {
            2 => year is { } y && !DateTime.IsLeapYear(y) ? 28 : 29,
            4 or 6 or 9 or 11 => 30,
            _ => 31,
        };
        return day <= maximum;
    }
}
