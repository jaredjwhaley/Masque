namespace Masque.Core.Tests;

/// <summary>
/// Pins down how sensitive types group and which pass through: address parts belong to the Address group, so a policy
/// that grants "Address" covers them all, while state and country (larger than a state) are safe under HIPAA Safe Harbor.
/// </summary>
public class SensitiveDataTypesTests
{
    /// <summary>The address parts, each classified and tokenized on its own but granted together as Address.</summary>
    public static TheoryData<SensitiveDataType> AddressParts =>
    [
        SensitiveDataType.StreetAddress, SensitiveDataType.AddressUnit, SensitiveDataType.City,
        SensitiveDataType.County, SensitiveDataType.State, SensitiveDataType.Country, SensitiveDataType.Zip,
    ];

    /// <summary>Types that belong to no group. A new type must be added here or to a group on purpose.</summary>
    private static readonly SensitiveDataType[] StandaloneTypes =
    [
        SensitiveDataType.Safe, SensitiveDataType.Name, SensitiveDataType.Ssn, SensitiveDataType.DateOfBirth,
        SensitiveDataType.Date, SensitiveDataType.Address, SensitiveDataType.Email,
        SensitiveDataType.Phone, SensitiveDataType.Identifier, SensitiveDataType.Money, SensitiveDataType.Code,
        SensitiveDataType.FreeText, SensitiveDataType.Year, SensitiveDataType.Age, SensitiveDataType.SpecialCategory,
        SensitiveDataType.CreditCard, SensitiveDataType.IpAddress, SensitiveDataType.Url, SensitiveDataType.VehicleId,
        SensitiveDataType.BirthYear, SensitiveDataType.DiagnosisCode, SensitiveDataType.NonPersonalDate,
    ];

    /// <summary>Each address part reports Address as its group.</summary>
    [Theory]
    [MemberData(nameof(AddressParts))]
    public void GroupOf_AddressPart_IsAddress(SensitiveDataType part)
    {
        part.GroupOf().ShouldBe(SensitiveDataType.Address);
    }

    /// <summary>Every type is either standalone or in a group, so a new type can't slip past the grouping decision.</summary>
    [Fact]
    public void EveryType_IsStandaloneOrGrouped()
    {
        var grouped = Enum.GetValues<SensitiveDataType>().Where(type => type.GroupOf() != type);

        Enum.GetValues<SensitiveDataType>().Except(StandaloneTypes).ShouldBe(grouped, ignoreOrder: true);
    }

    /// <summary>State and country are larger than a state's subdivisions, so Safe Harbor lets them pass through.</summary>
    [Theory]
    [InlineData(SensitiveDataType.State)]
    [InlineData(SensitiveDataType.Country)]
    public void IsSensitive_StateOrCountry_IsFalse(SensitiveDataType type)
    {
        type.IsSensitive().ShouldBeFalse();
    }

    /// <summary>Street, unit, city and county are smaller than a state, so Safe Harbor requires masking them.</summary>
    [Theory]
    [InlineData(SensitiveDataType.StreetAddress)]
    [InlineData(SensitiveDataType.AddressUnit)]
    [InlineData(SensitiveDataType.City)]
    [InlineData(SensitiveDataType.County)]
    public void IsSensitive_PartSmallerThanState_IsTrue(SensitiveDataType type)
    {
        type.IsSensitive().ShouldBeTrue();
    }
}
