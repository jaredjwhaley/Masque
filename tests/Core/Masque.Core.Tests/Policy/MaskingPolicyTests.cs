using Masque.Core.Policy;

namespace Masque.Core.Tests.Policy;

/// <summary>
/// Pins down how a policy decides what a caller may see raw and whether it may write: rules match by user or group,
/// several matches add up, no match falls back to the default, and a request can only narrow what was granted.
/// </summary>
public class MaskingPolicyTests
{
    private static readonly MaskingPolicy Policy = new(
        Rules:
        [
            new AccessRule("hr", Users: [], Groups: ["CONTOSO\\HR"], RawTypes: [SensitiveDataType.Name], CanWrite: true),
            new AccessRule("mailroom", Users: ["contoso\\pat"], Groups: [], RawTypes: [SensitiveDataType.Address], CanWrite: false),
        ],
        Default: AccessGrant.None);

    /// <summary>The locked policy shows nothing sensitive and allows no writes.</summary>
    [Fact]
    public void Locked_GrantsNothing()
    {
        var grant = MaskingPolicy.Locked.GrantFor(new CallerIdentity("anyone", []));

        grant.RawTypes.ShouldBeEmpty();
        grant.CanWrite.ShouldBeFalse();
    }

    /// <summary>A rule naming the caller's group applies.</summary>
    [Fact]
    public void GrantFor_GroupMatch_GetsThatRule()
    {
        var grant = Policy.GrantFor(new CallerIdentity("contoso\\lee", ["CONTOSO\\HR"]));

        grant.RawTypes.ShouldBe([SensitiveDataType.Name]);
        grant.CanWrite.ShouldBeTrue();
    }

    /// <summary>A rule naming the caller applies, ignoring case.</summary>
    [Fact]
    public void GrantFor_UserMatch_IgnoresCase()
    {
        Policy.GrantFor(new CallerIdentity("CONTOSO\\Pat", [])).RawTypes.ShouldBe([SensitiveDataType.Address]);
    }

    /// <summary>Several matching rules add up: raw types are combined, and any rule may allow writes.</summary>
    [Fact]
    public void GrantFor_SeveralMatches_AddUp()
    {
        var grant = Policy.GrantFor(new CallerIdentity("contoso\\pat", ["contoso\\hr"]));

        grant.RawTypes.ShouldBe([SensitiveDataType.Name, SensitiveDataType.Address], ignoreOrder: true);
        grant.CanWrite.ShouldBeTrue();
    }

    /// <summary>A caller no rule names gets the default.</summary>
    [Fact]
    public void GrantFor_NoMatch_GetsTheDefault()
    {
        var policy = Policy with { Default = new AccessGrant([SensitiveDataType.Zip], canWrite: false) };

        policy.GrantFor(new CallerIdentity("someone", [])).RawTypes.ShouldBe([SensitiveDataType.Zip]);
    }

    /// <summary>A request can only narrow a grant: types it adds that weren't granted stay masked.</summary>
    [Fact]
    public void Narrow_KeepsOnlyTypesInBoth()
    {
        var grant = new AccessGrant([SensitiveDataType.Name, SensitiveDataType.Zip], canWrite: true);

        grant.Narrow([SensitiveDataType.Zip, SensitiveDataType.Ssn]).RawTypes.ShouldBe([SensitiveDataType.Zip]);
    }

    /// <summary>No request means no change.</summary>
    [Fact]
    public void Narrow_Null_KeepsTheGrant()
    {
        var grant = new AccessGrant([SensitiveDataType.Name], canWrite: true);

        grant.Narrow(null).ShouldBe(grant);
    }

    /// <summary>Non-sensitive types always show; sensitive ones only when granted.</summary>
    [Fact]
    public void Shows_PassThroughAlways_SensitiveOnlyWhenGranted()
    {
        var grant = new AccessGrant([SensitiveDataType.Name], canWrite: false);

        grant.Shows(SensitiveDataType.Money).ShouldBeTrue();
        grant.Shows(SensitiveDataType.Name).ShouldBeTrue();
        grant.Shows(SensitiveDataType.Ssn).ShouldBeFalse();
    }

    /// <summary>Granting Address shows every address part, since people grant addresses as a whole.</summary>
    [Fact]
    public void Shows_AddressGranted_ShowsItsParts()
    {
        var grant = new AccessGrant([SensitiveDataType.Address], canWrite: false);

        grant.Shows(SensitiveDataType.StreetAddress).ShouldBeTrue();
        grant.Shows(SensitiveDataType.AddressUnit).ShouldBeTrue();
        grant.Shows(SensitiveDataType.City).ShouldBeTrue();
        grant.Shows(SensitiveDataType.County).ShouldBeTrue();
    }

    /// <summary>
    /// ZIP is part of a mailing address, so granting Address shows it too; a caller who sees street and city already
    /// sees a more precise location than the ZIP gives.
    /// </summary>
    [Fact]
    public void Shows_AddressGranted_ShowsZip()
    {
        new AccessGrant([SensitiveDataType.Address], canWrite: false).Shows(SensitiveDataType.Zip).ShouldBeTrue();
    }

    /// <summary>Granting one part (City) never shows ZIP; only the whole Address group or Zip itself does.</summary>
    [Fact]
    public void Shows_CityGranted_DoesNotShowZip()
    {
        new AccessGrant([SensitiveDataType.City], canWrite: false).Shows(SensitiveDataType.Zip).ShouldBeFalse();
    }

    /// <summary>Granting one part shows only that part, not the rest of the address.</summary>
    [Fact]
    public void Shows_PartGranted_DoesNotShowOtherParts()
    {
        var grant = new AccessGrant([SensitiveDataType.City], canWrite: false);

        grant.Shows(SensitiveDataType.City).ShouldBeTrue();
        grant.Shows(SensitiveDataType.StreetAddress).ShouldBeFalse();
        grant.Shows(SensitiveDataType.Address).ShouldBeFalse();
    }

    /// <summary>A request for one part of a granted Address narrows the grant to that part.</summary>
    [Fact]
    public void Narrow_PartOfGrantedGroup_KeepsThePart()
    {
        var grant = new AccessGrant([SensitiveDataType.Address], canWrite: false);

        grant.Narrow([SensitiveDataType.City]).RawTypes.ShouldBe([SensitiveDataType.City]);
    }

    /// <summary>A request for Address on a grant of one part keeps only that part: a request never widens.</summary>
    [Fact]
    public void Narrow_GroupRequestedOnPartGrant_KeepsOnlyThePart()
    {
        var grant = new AccessGrant([SensitiveDataType.City], canWrite: false);

        grant.Narrow([SensitiveDataType.Address]).RawTypes.ShouldBe([SensitiveDataType.City]);
    }

    /// <summary>A grant made without naming standards applies every standard, so nothing is shown by mistake.</summary>
    [Fact]
    public void Grant_NoStandards_AppliesEveryStandard()
    {
        new AccessGrant([], canWrite: false).Standards.ShouldBe(Enum.GetValues<PrivacyStandard>(), ignoreOrder: true);
        AccessGrant.None.Shows(SensitiveDataType.DiagnosisCode).ShouldBeFalse();
    }

    /// <summary>Under HIPAA alone a diagnosis code isn't an identifier, so it shows; race too.</summary>
    [Fact]
    public void Shows_HipaaOnly_ShowsWhatHipaaDoesNotRequireMasked()
    {
        var grant = new AccessGrant([], canWrite: false, [PrivacyStandard.HipaaSafeHarbor]);

        grant.Shows(SensitiveDataType.DiagnosisCode).ShouldBeTrue();
        grant.Shows(SensitiveDataType.SpecialCategory).ShouldBeTrue();
        grant.Shows(SensitiveDataType.Name).ShouldBeFalse();
        grant.Shows(SensitiveDataType.Age).ShouldBeFalse();
    }

    /// <summary>A session or query may add standards (stricter) but never drop the policy's.</summary>
    [Fact]
    public void WithAddedStandards_AddsAndNeverRemoves()
    {
        var grant = new AccessGrant([], canWrite: false, [PrivacyStandard.HipaaSafeHarbor]);

        var stricter = grant.WithAddedStandards([PrivacyStandard.Gdpr]);

        stricter.Standards.ShouldBe([PrivacyStandard.HipaaSafeHarbor, PrivacyStandard.Gdpr], ignoreOrder: true);
        stricter.Shows(SensitiveDataType.DiagnosisCode).ShouldBeFalse();
        grant.WithAddedStandards(null).ShouldBe(grant);
        grant.WithAddedStandards([]).Standards.ShouldBe([PrivacyStandard.HipaaSafeHarbor]);
    }

    /// <summary>Narrowing raw types and combining grants keep the standards.</summary>
    [Fact]
    public void NarrowAndCombine_KeepTheStandards()
    {
        var grant = new AccessGrant([SensitiveDataType.Name], canWrite: false, [PrivacyStandard.PciDss]);

        grant.Narrow([SensitiveDataType.Name]).Standards.ShouldBe([PrivacyStandard.PciDss]);
        AccessGrant.Combine([grant, grant]).Standards.ShouldBe([PrivacyStandard.PciDss]);
    }

    /// <summary>The policy's standards apply to every grant it hands out, from a rule or the default.</summary>
    [Fact]
    public void GrantFor_UsesThePolicyStandards()
    {
        var policy = Policy with { Standards = [PrivacyStandard.HipaaSafeHarbor] };

        policy.GrantFor(new CallerIdentity("CONTOSO\\sam", ["CONTOSO\\HR"])).Standards.ShouldBe([PrivacyStandard.HipaaSafeHarbor]);
        policy.GrantFor(new CallerIdentity("nobody", [])).Standards.ShouldBe([PrivacyStandard.HipaaSafeHarbor]);
        Policy.GrantFor(new CallerIdentity("nobody", [])).Standards.Count.ShouldBe(Enum.GetValues<PrivacyStandard>().Length);
    }

    /// <summary>A fixed identity is what an app or the MCP server uses when it acts as one named caller.</summary>
    [Fact]
    public void FixedCallerIdentityProvider_ReturnsItsIdentity()
    {
        var caller = new FixedCallerIdentityProvider("assistant").Current();

        caller.Name.ShouldBe("assistant");
        caller.Groups.ShouldBeEmpty();
    }
}
