using Masque.Core.Fakes;
using Masque.Core.Tests.TestSupport;
using Masque.Core.Vault;

namespace Masque.Core.Tests.Fakes;

/// <summary>
/// Pins down <see cref="FakeMaker"/>: realistic fakes for a fake copy of a data file. The same real value always gets
/// the same fake (through the fakes vault), key types never share a fake, a fake is never the real value and never a
/// token (so Masque's write path can't turn it back into the real value).
/// </summary>
public class FakeMakerTests
{
    private readonly InMemoryTokenVault _fakeVault = new();
    private readonly InMemoryTokenVault _tokenVault = new();

    private FakeMaker CreateMaker(int seed = 42) =>
        FakeMaker.CreateDefault(_fakeVault, _tokenVault, new SeededRandomSource(seed), TimeProvider.System);

    /// <summary>A second maker over the same fakes vault (a later run, another week) gives the same fake.</summary>
    [Theory]
    [InlineData(SensitiveDataType.Ssn, "123-45-6789")]
    [InlineData(SensitiveDataType.Name, "Pat Smith")]
    [InlineData(SensitiveDataType.Email, "pat@example.com")]
    [InlineData(SensitiveDataType.DateOfBirth, "1980-02-14")]
    [InlineData(SensitiveDataType.City, "Dallas")]
    [InlineData(SensitiveDataType.Zip, "75201")]
    [InlineData(SensitiveDataType.Address, "123 Main St, Dallas, TX 75201")]
    public void MakeFake_SameValueLaterRun_SameFake(SensitiveDataType category, string realValue)
    {
        var first = CreateMaker(seed: 1).MakeFake(category, realValue);
        var later = CreateMaker(seed: 2).MakeFake(category, realValue);

        later.ShouldBe(first);
    }

    /// <summary>Spellings of one SSN share one fake, each written in its own layout.</summary>
    [Fact]
    public void MakeFake_SsnSpellings_ShareDigitsKeepLayout()
    {
        var maker = CreateMaker();

        var dashed = maker.MakeFake(SensitiveDataType.Ssn, "123-45-6789");
        var plain = maker.MakeFake(SensitiveDataType.Ssn, "123456789");

        dashed.ShouldMatch(@"^9\d{2}-\d{2}-\d{4}$");
        plain.ShouldBe(dashed.Replace("-", string.Empty, StringComparison.Ordinal));
    }

    /// <summary>Key types never give two people one fake, even when the random source repeats itself.</summary>
    [Fact]
    public void MakeFake_StoredRuleRepeatsCandidate_SecondValueGetsAnother()
    {
        var rule = new ScriptedFakeRule(SensitiveDataType.Ssn, "900-00-0001", "900-00-0001", "900-00-0002");
        var maker = new FakeMaker(_fakeVault, _tokenVault, new SeededRandomSource(), [rule], []);

        maker.MakeFake(SensitiveDataType.Ssn, "123-45-6789").ShouldBe("900-00-0001");
        maker.MakeFake(SensitiveDataType.Ssn, "987-65-4321").ShouldBe("900-00-0002");
    }

    /// <summary>
    /// A fake that is also a token would be swapped for that token's real value if the fake copy were ever edited
    /// through Masque, putting real data in the copy. Such candidates are skipped.
    /// </summary>
    [Fact]
    public void MakeFake_CandidateIsAToken_IsSkipped()
    {
        _tokenVault.Add(SensitiveDataType.Ssn, "111223333", "900-00-0001");
        var rule = new ScriptedFakeRule(SensitiveDataType.Ssn, "900-00-0001", "900-00-0002");
        var maker = new FakeMaker(_fakeVault, _tokenVault, new SeededRandomSource(), [rule], []);

        maker.MakeFake(SensitiveDataType.Ssn, "123-45-6789").ShouldBe("900-00-0002");
    }

    /// <summary>A candidate equal to the real value is never used.</summary>
    [Fact]
    public void MakeFake_CandidateIsTheRealValue_IsSkipped()
    {
        var rule = new ScriptedFakeRule(SensitiveDataType.Ssn, "123-45-6789", "900-00-0002");
        var maker = new FakeMaker(_fakeVault, _tokenVault, new SeededRandomSource(), [rule], []);

        maker.MakeFake(SensitiveDataType.Ssn, "123-45-6789").ShouldBe("900-00-0002");
    }

    /// <summary>A seeded rule whose first try equals the real value tries again, the same way every run.</summary>
    [Fact]
    public void MakeFake_SeededCandidateIsTheRealValue_RetriesDeterministically()
    {
        var rule = new ScriptedFakeRule(SensitiveDataType.City, "Dallas", "Austin") { Kind = FakeRuleKind.Seeded };
        var maker = new FakeMaker(_fakeVault, _tokenVault, new SeededRandomSource(), [rule], []);

        maker.MakeFake(SensitiveDataType.City, "Dallas").ShouldBe("Austin");
    }

    /// <summary>A real value that is equal to a fake already given to another value is still faked, not passed.</summary>
    [Theory]
    [InlineData(SensitiveDataType.Ssn, "123-45-6789")]
    [InlineData(SensitiveDataType.Phone, "(214) 555-0134")]
    [InlineData(SensitiveDataType.Name, "SMITH, PAT")]
    [InlineData(SensitiveDataType.Email, "Pat.Smith@Example.com")]
    [InlineData(SensitiveDataType.Identifier, "EMP-00412")]
    [InlineData(SensitiveDataType.CreditCard, "4111 1111 1111 1111")]
    [InlineData(SensitiveDataType.VehicleId, "1HGCM82633A004352")]
    [InlineData(SensitiveDataType.IpAddress, "10.1.2.3")]
    [InlineData(SensitiveDataType.Url, "https://pat.example.com/profile")]
    [InlineData(SensitiveDataType.StreetAddress, "123 Main St")]
    [InlineData(SensitiveDataType.AddressUnit, "Apt 4B")]
    [InlineData(SensitiveDataType.City, "Dallas")]
    [InlineData(SensitiveDataType.County, "Dallas County")]
    [InlineData(SensitiveDataType.Zip, "75201")]
    [InlineData(SensitiveDataType.Date, "2019-03-04")]
    [InlineData(SensitiveDataType.DateOfBirth, "2/14/1980")]
    [InlineData(SensitiveDataType.DiagnosisCode, "E11.9")]
    [InlineData(SensitiveDataType.SpecialCategory, "Hispanic")]
    [InlineData(SensitiveDataType.FreeText, "Called Pat about the claim")]
    [InlineData(SensitiveDataType.Address, "123 Main St, Dallas, TX 75201")]
    public void MakeFake_EveryMaskedType_IsNeverTheRealValue(SensitiveDataType category, string realValue)
    {
        var fake = CreateMaker().MakeFake(category, realValue);

        fake.ShouldNotBeNullOrWhiteSpace();
        fake.Trim().Equals(realValue.Trim(), StringComparison.OrdinalIgnoreCase).ShouldBeFalse();
    }

    /// <summary>Blank cells stay blank: there is nothing to hide.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MakeFake_Blank_ReturnedUnchanged(string? realValue)
    {
        CreateMaker().MakeFake(SensitiveDataType.Ssn, realValue).ShouldBe(realValue);
    }

    /// <summary>A type with no fake rule gets a placeholder rather than its real value (fail closed).</summary>
    [Fact]
    public void MakeFake_TypeWithoutRule_IsPlaceholder()
    {
        var maker = new FakeMaker(_fakeVault, _tokenVault, new SeededRandomSource(), [], []);

        maker.MakeFake(SensitiveDataType.Ssn, "123-45-6789").ShouldMatch(@"^\[SSN-[0-9A-F]{8}\]$");
    }

    /// <summary>The fakes vault holds the fakes; the token vault is only read, so querying is unaffected.</summary>
    [Fact]
    public void MakeFake_WritesOnlyToTheFakesVault()
    {
        CreateMaker().MakeFake(SensitiveDataType.Ssn, "123-45-6789");

        _fakeVault.TryGetToken(SensitiveDataType.Ssn, "123456789", out _).ShouldBeTrue();
        _tokenVault.TryGetToken(SensitiveDataType.Ssn, "123456789", out _).ShouldBeFalse();
    }

    /// <summary>A whole address keeps its layout and state; street, city and ZIP are faked part by part.</summary>
    [Fact]
    public void MakeFake_WholeAddress_FakesEachPartKeepsState()
    {
        var fake = CreateMaker().MakeFake(SensitiveDataType.Address, "123 Main St, Apt 4B, Dallas, TX 75201-1234");

        fake.ShouldMatch(@"^\d+ [A-Za-z ]+, Apt \d+[A-Z], [A-Za-z .'-]+, TX 752\d{2}-\d{4}$");
        fake.ShouldNotContain("Main");
        fake.ShouldNotContain("Dallas");
    }

    /// <summary>The address's city gets the same fake as the same city in its own City column, so they still agree.</summary>
    [Fact]
    public void MakeFake_WholeAddressCity_MatchesCityColumnFake()
    {
        var maker = CreateMaker();
        var cityFake = maker.MakeFake(SensitiveDataType.City, "Dallas");

        maker.MakeFake(SensitiveDataType.Address, "123 Main St, Dallas, TX 75201").ShouldContain($", {cityFake}, TX ");
    }

    /// <summary>An address that can't be split is replaced whole by a made-up address, never kept.</summary>
    [Fact]
    public void MakeFake_UnsplittableAddress_IsReplacedWhole()
    {
        var fake = CreateMaker().MakeFake(SensitiveDataType.Address, "behind the old mill on Route 9");

        fake.ShouldMatch(@"^\d+ [A-Za-z ]+, [A-Za-z .'-]+$");
    }
}
