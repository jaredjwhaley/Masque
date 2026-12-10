using System.Globalization;
using Masque.Core.Fakes;
using Masque.Core.Tests.TestSupport;
using Masque.Core.Vault;

namespace Masque.Core.Tests.Fakes;

/// <summary>
/// Pins down the shape of each type's fake: it must pass the format checks a test system runs on the real value
/// (an SSN looks like an SSN, a date is a real calendar date in the same format), while never being a value that
/// could belong to a real person (SSNs start with 9, card numbers with 0, phones use the fictional 555-01xx block).
/// </summary>
public class FakeRuleTests
{
    private static readonly FakeMaker Maker =
        FakeMaker.CreateDefault(new InMemoryTokenVault(), new InMemoryTokenVault(), new SeededRandomSource(7), TimeProvider.System);

    private static string Fake(SensitiveDataType category, string realValue) => Maker.MakeFake(category, realValue)!;

    /// <summary>SSNs start with 9, which the Social Security Administration never issues, and keep the layout.</summary>
    [Theory]
    [InlineData("123-45-6789", @"^9\d{2}-\d{2}-\d{4}$")]
    [InlineData("123456789", @"^9\d{8}$")]
    [InlineData("123 45 6789", @"^9\d{2} \d{2} \d{4}$")]
    public void Ssn_StartsWithNineKeepsLayout(string realValue, string pattern)
    {
        Fake(SensitiveDataType.Ssn, realValue).ShouldMatch(pattern);
    }

    /// <summary>
    /// Phones use the 555-0100 to 555-0199 block, which is reserved for fiction in every area code, under an area code
    /// a validator accepts (first digit 2-9), in the real value's layout.
    /// </summary>
    [Theory]
    [InlineData("(214) 867-5309", @"^\([2-9]\d{2}\) 555-01\d{2}$")]
    [InlineData("214-867-5309", @"^[2-9]\d{2}-555-01\d{2}$")]
    [InlineData("2148675309", @"^[2-9]\d{2}55501\d{2}$")]
    [InlineData("+1 214 867 5309", @"^\+1 [2-9]\d{2} 555 01\d{2}$")]
    public void Phone_UsesFictionalBlockKeepsLayout(string realValue, string pattern)
    {
        Fake(SensitiveDataType.Phone, realValue).ShouldMatch(pattern);
    }

    /// <summary>Emails use the reserved .invalid domain, so nothing can ever be delivered.</summary>
    [Fact]
    public void Email_UsesInvalidDomain()
    {
        Fake(SensitiveDataType.Email, "pat.smith@example.com").ShouldMatch(@"^[a-z]+\.[a-z]+\d*@example\.invalid$");
    }

    /// <summary>Names keep their word count, letter case and "Last, First" order, and hold letters only.</summary>
    [Theory]
    [InlineData("Pat Smith", @"^[A-Z][a-z'-]+ [A-Z][a-z'-]+$")]
    [InlineData("SMITH, PAT", @"^[A-Z'-]+, [A-Z'-]+$")]
    [InlineData("Pat Q Smith", @"^[A-Z][a-z'-]+ [A-Z] [A-Z][a-z'-]+$")]
    [InlineData("Smith", @"^[A-Z][a-z'-]+$")]
    public void Name_KeepsShape(string realValue, string pattern)
    {
        Fake(SensitiveDataType.Name, realValue).ShouldMatch(pattern);
    }

    /// <summary>A single first name gets a first name, a single surname a surname, from the Census lists.</summary>
    [Fact]
    public void Name_SingleWord_DrawsFromTheMatchingList()
    {
        var firstNameFake = Fake(SensitiveDataType.Name, "Jennifer");
        var surnameFake = Fake(SensitiveDataType.Name, "Hernandez");

        FakeLists.FirstNames.ShouldContain(firstNameFake);
        FakeLists.Surnames.ShouldContain(surnameFake);
    }

    /// <summary>Identifiers keep their length, letter case and punctuation.</summary>
    [Fact]
    public void Identifier_KeepsShape()
    {
        Fake(SensitiveDataType.Identifier, "EMP-00412").ShouldMatch(@"^[A-Z]{3}-\d{5}$");
    }

    /// <summary>Card numbers pass the Luhn check but start with 0, which no payment network issues.</summary>
    [Theory]
    [InlineData("4111 1111 1111 1111", @"^0\d{3} \d{4} \d{4} \d{4}$")]
    [InlineData("4111111111111111", @"^0\d{15}$")]
    public void CreditCard_LuhnValidNeverIssued(string realValue, string pattern)
    {
        var fake = Fake(SensitiveDataType.CreditCard, realValue);

        fake.ShouldMatch(pattern);
        PassesLuhn(fake.Replace(" ", string.Empty, StringComparison.Ordinal)).ShouldBeTrue();
    }

    /// <summary>VINs have 17 characters and a valid check digit, with a first character no region is assigned.</summary>
    [Fact]
    public void VehicleId_HasValidCheckDigit()
    {
        var fake = Fake(SensitiveDataType.VehicleId, "1HGCM82633A004352");

        fake.ShouldMatch("^0[A-HJ-NPR-Z0-9]{16}$");
        fake[8].ShouldBe(VinCheckDigit(fake));
    }

    /// <summary>IP addresses come from ranges reserved for testing and documentation, never routed on the internet.</summary>
    [Theory]
    [InlineData("10.1.2.3", @"^198\.1[89]\.\d{1,3}\.\d{1,3}$")]
    [InlineData("2600:1f18::1", "^2001:db8:")]
    public void IpAddress_UsesReservedRanges(string realValue, string pattern)
    {
        Fake(SensitiveDataType.IpAddress, realValue).ShouldMatch(pattern);
    }

    /// <summary>URLs keep their scheme and point to the reserved .invalid domain.</summary>
    [Fact]
    public void Url_UsesInvalidDomain()
    {
        Fake(SensitiveDataType.Url, "https://pat.example.com/profile").ShouldMatch(@"^https://[a-z]+\.example\.invalid/[a-z0-9]+$");
    }

    /// <summary>Street addresses look like a house number, a street name and a suffix.</summary>
    [Fact]
    public void StreetAddress_LooksLikeAStreet()
    {
        Fake(SensitiveDataType.StreetAddress, "123 Main St").ShouldMatch(@"^\d{2,5} [A-Z][a-z]+( [A-Z][a-z]+)? (St|Ave|Rd|Dr|Ln|Blvd|Ct|Way|Pl)$");
    }

    /// <summary>Units keep their word and letter suffix; only the number changes.</summary>
    [Theory]
    [InlineData("Apt 4B", @"^Apt \d{1,3}[A-Z]$")]
    [InlineData("Suite 210", @"^Suite \d{1,3}$")]
    [InlineData("#12", @"^#\d{1,3}$")]
    public void AddressUnit_KeepsWord(string realValue, string pattern)
    {
        Fake(SensitiveDataType.AddressUnit, realValue).ShouldMatch(pattern);
    }

    /// <summary>Cities are real US city names (Census), never the real value's own city.</summary>
    [Fact]
    public void City_IsAnotherCensusCity()
    {
        var fake = Fake(SensitiveDataType.City, "Dallas");

        FakeLists.Cities.ShouldContain(fake);
        fake.ShouldNotBe("Dallas");
    }

    /// <summary>Counties keep the word "County" when the real value had it.</summary>
    [Theory]
    [InlineData("Dallas County", @"^[A-Z][a-z]+ County$")]
    [InlineData("Dallas", @"^[A-Z][a-z]+$")]
    public void County_KeepsSuffix(string realValue, string pattern)
    {
        Fake(SensitiveDataType.County, realValue).ShouldMatch(pattern);
    }

    /// <summary>
    /// ZIPs keep the 3-digit prefix Safe Harbor allows and get new last digits; a small-population prefix becomes 000.
    /// </summary>
    [Theory]
    [InlineData("75201", @"^752\d{2}$")]
    [InlineData("75201-1234", @"^752\d{2}-\d{4}$")]
    [InlineData("03601", @"^000\d{2}$")]
    public void Zip_KeepsSafeHarborPrefix(string realValue, string pattern)
    {
        Fake(SensitiveDataType.Zip, realValue).ShouldMatch(pattern);
    }

    /// <summary>
    /// Personal dates keep the year (Safe Harbor allows it) and the real value's format; month and day are new and
    /// always a real calendar date.
    /// </summary>
    [Theory]
    [InlineData("1980-02-14", "yyyy-MM-dd")]
    [InlineData("02/14/1980", "MM/dd/yyyy")]
    [InlineData("2/4/1980", "M/d/yyyy")]
    [InlineData("2/14/80", "M/d/yy")]
    [InlineData("1980-02-14 00:00:00", "yyyy-MM-dd HH:mm:ss")]
    public void DateOfBirth_KeepsYearAndFormat(string realValue, string format)
    {
        var fake = Fake(SensitiveDataType.DateOfBirth, realValue);

        DateTime.TryParseExact(fake, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var fakeDate).ShouldBeTrue(fake);
        DateTime.ParseExact(realValue, format, CultureInfo.InvariantCulture).Year.ShouldBe(fakeDate.Year);
    }

    /// <summary>A date's time of day is kept with its format; only month and day change.</summary>
    [Fact]
    public void Date_WithTime_KeepsTime()
    {
        Fake(SensitiveDataType.Date, "2019-03-04T08:15:00").ShouldMatch(@"^2019-\d{2}-\d{2}T08:15:00$");
    }

    /// <summary>A value in a date column that isn't a date is replaced by a placeholder, not kept.</summary>
    [Fact]
    public void Date_NotADate_IsPlaceholder()
    {
        Fake(SensitiveDataType.Date, "unknown").ShouldMatch(@"^\[DATE-[0-9A-F]{8}\]$");
    }

    /// <summary>Ages up to 89 stay (Safe Harbor keeps them); 90 and over become 90, a number a validator accepts.</summary>
    [Theory]
    [InlineData("45", "45")]
    [InlineData("89", "89")]
    [InlineData("93", "90")]
    public void Age_GroupsNinetyAndOver(string realValue, string expected)
    {
        Fake(SensitiveDataType.Age, realValue).ShouldBe(expected);
    }

    /// <summary>Birth years pointing to an age of 90 or more become the latest such year; later years stay.</summary>
    [Fact]
    public void BirthYear_GroupsOldYears()
    {
        var latestGroupedYear = DateTime.UtcNow.Year - 90;

        Fake(SensitiveDataType.BirthYear, "1980").ShouldBe("1980");
        Fake(SensitiveDataType.BirthYear, "1920").ShouldBe(latestGroupedYear.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Diagnosis codes become a common, harmless ICD-10 code of the same shape.</summary>
    [Fact]
    public void DiagnosisCode_IsIcd10Shaped()
    {
        Fake(SensitiveDataType.DiagnosisCode, "E11.9").ShouldMatch(@"^[A-Z]\d{2}(\.\d{1,4})?$");
    }

    /// <summary>Free text is replaced whole by neutral sample text; none of the real words remain.</summary>
    [Fact]
    public void FreeText_ReplacedWhole()
    {
        var fake = Fake(SensitiveDataType.FreeText, "Called Pat about the claim");

        fake.ShouldStartWith("Sample text ");
        fake.ShouldNotContain("Pat");
    }

    /// <summary>
    /// Seeded fakes (dates, cities, ZIP digits) are computed from a stored seed, so a change to how they are computed
    /// would silently change every fake made before. These pins make such a change deliberate.
    /// </summary>
    [Fact]
    public void SeededRules_FixedSeed_FixedFake()
    {
        var random = new FakeRandom("0123456789ABCDEF0123456789ABCDEF");

        random.Next(1000).ShouldBe(new FakeRandom("0123456789ABCDEF0123456789ABCDEF").Next(1000));
        new FakeRandom("seed-a").Next(int.MaxValue).ShouldNotBe(new FakeRandom("seed-b").Next(int.MaxValue));
        new FakeRandom("pinned").Next(1_000_000).ShouldBe(PinnedFakeRandomValue);
    }

    /// <summary>The first draw of <c>new FakeRandom("pinned").Next(1_000_000)</c>; changing it changes every seeded fake.</summary>
    private const int PinnedFakeRandomValue = 539128;

    private static bool PassesLuhn(string digits)
    {
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var digit = digits[digits.Length - 1 - i] - '0';
            if (i % 2 == 1)
            {
                digit *= 2;
                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            sum += digit;
        }

        return sum % 10 == 0;
    }

    private static char VinCheckDigit(string vin)
    {
        const string Transliteration = "0123456789.ABCDEFGH..JKLMN.P.R..STUVWXYZ";
        int[] weights = [8, 7, 6, 5, 4, 3, 2, 10, 0, 9, 8, 7, 6, 5, 4, 3, 2];
        var sum = 0;
        for (var i = 0; i < 17; i++)
        {
            var character = vin[i];
            var value = char.IsAsciiDigit(character) ? character - '0' : Transliteration.IndexOf(character, StringComparison.Ordinal) % 10;
            sum += value * weights[i];
        }

        var remainder = sum % 11;
        return remainder == 10 ? 'X' : (char)('0' + remainder);
    }
}
