using System.Text.Json.Nodes;
using Masque.Core;
using Masque.Core.Config;
using Masque.Vault.Tests.TestSupport;

namespace Masque.Cli.Tests;

public sealed class MasqueCliTests : IDisposable
{
    // Synthetic values only. Each is distinctive so a leak is easy to spot.
    private const string Ssn = "123-45-6789";
    private const string FirstName = "Zebulon";
    private const string Email = "zebulon.quark@example.com";
    private const string Note = "allergic to penicillin";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "masque-tests", $"{Guid.NewGuid():N}");
    private readonly StringWriter _standardOutput = new();
    private readonly StringWriter _standardError = new();
    private readonly FakeKeyProtector _protector = new("tester");

    public MasqueCliTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string VaultPath => Path.Combine(_folder, "vault.db");

    private string ConfigFolder => Path.Combine(_folder, "configs");

    private string WriteInput(string name, string content)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private string StandardInput(string name = "people.csv") => WriteInput(name,
        "SSN,FirstName,Email,GrossPay,Status,Notes\n" +
        $"{Ssn},{FirstName},{Email},\"1,234.56\",A,{Note}\n" +
        "987-65-4321,Lee,lee@example.org,980.00,T,\n");

    private int Run(params string[] arguments) =>
        MasqueCli.Run([.. arguments, "--vault", VaultPath, "--configs", ConfigFolder], _standardOutput, _standardError, _protector);

    private string AllConsoleText => _standardOutput.ToString() + _standardError.ToString();

    [Fact]
    public void FirstRun_WithoutAccept_ProposesAConfigAndWritesNothing()
    {
        var input = StandardInput();

        Run(input).ShouldBe(ExitCodes.NeedsReview);

        File.Exists(CliOptions.DefaultOutputPath(input)).ShouldBeFalse();
        var config = new ConfigStore(ConfigFolder).Load(SchemaFingerprint.Compute(["SSN", "FirstName", "Email", "GrossPay", "Status", "Notes"]));
        config.ShouldNotBeNull().ReviewedByPerson.ShouldBeFalse();
        _standardOutput.ToString().ShouldContain("SSN");
        _standardOutput.ToString().ShouldContain("--accept");
    }

    [Fact]
    public void Accept_WritesAMaskedCopyWithNoRealValues()
    {
        var input = StandardInput();

        Run(input, "--accept").ShouldBe(ExitCodes.Success);

        var output = File.ReadAllText(CliOptions.DefaultOutputPath(input));
        foreach (var value in new[] { Ssn, FirstName, Email, Note })
        {
            output.ShouldNotContain(value);
        }

        output.ShouldContain("\"1,234.56\"");
        output.ShouldContain("SSN,FirstName,Email,GrossPay,Status,Notes");
    }

    [Fact]
    public void ReviewedShape_RunsWithoutAcceptNextTime()
    {
        Run(StandardInput("one.csv"), "--accept");

        Run(StandardInput("two.csv")).ShouldBe(ExitCodes.Success);
    }

    /// <summary>
    /// The command speaks the config file's language: a config is "proposed" until a person reviews it, then
    /// "reviewed" (the <c>reviewedByPerson</c> flag), never the old word "confirmed".
    /// </summary>
    [Fact]
    public void Output_UsesReviewedWording()
    {
        Run(StandardInput("one.csv"));
        _standardOutput.ToString().ShouldContain(", proposed)");

        Run(StandardInput("one.csv"), "--accept");
        Run(StandardInput("two.csv"));

        _standardOutput.ToString().ShouldContain(", reviewed)");
        _standardOutput.ToString().ShouldContain("reviewedByPerson");
        AllConsoleText.ShouldNotContain("confirm", Case.Insensitive);
        CliOptions.Usage.ShouldNotContain("confirm", Case.Insensitive);
    }

    [Fact]
    public void SameValueInTwoFiles_GetsTheSameToken()
    {
        var first = StandardInput("one.csv");
        var second = WriteInput("other-shape.csv", $"Social Security Number,Dept\n{Ssn},Ops\n");

        Run(first, "--accept");
        Run(second, "--accept");

        var tokenInFirst = File.ReadAllLines(CliOptions.DefaultOutputPath(first))[1].Split(',')[0];
        var tokenInSecond = File.ReadAllLines(CliOptions.DefaultOutputPath(second))[1].Split(',')[0];
        tokenInSecond.ShouldBe(tokenInFirst);
    }

    [Fact]
    public void Console_NeverShowsAValue()
    {
        var input = StandardInput();

        Run(input);
        Run(input, "--accept");

        foreach (var value in new[] { Ssn, FirstName, Email, Note })
        {
            AllConsoleText.ShouldNotContain(value);
        }
    }

    [Fact]
    public void EditedConfig_IsUsedOnAccept()
    {
        var input = WriteInput("edit.csv", "Notes\nkeep me\n");
        Run(input);

        // A person reviews the proposed config and marks the column safe.
        var store = new ConfigStore(ConfigFolder);
        var path = store.PathFor(SchemaFingerprint.Compute(["Notes"]));
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json["columns"]![0]!["category"] = nameof(SensitiveDataType.Safe);
        File.WriteAllText(path, json.ToJsonString());

        Run(input, "--accept").ShouldBe(ExitCodes.Success);

        File.ReadAllText(CliOptions.DefaultOutputPath(input)).ShouldContain("keep me");
    }

    [Fact]
    public void FirstRowLooksLikeData_RefusesWithoutEchoingIt()
    {
        var input = WriteInput("noheader.csv", $"{Ssn},{Email}\n987-65-4321,lee@example.org\n");

        Run(input, "--accept").ShouldBe(ExitCodes.Error);

        _standardError.ToString().ShouldContain("header");
        AllConsoleText.ShouldNotContain(Ssn);
        AllConsoleText.ShouldNotContain(Email);
    }

    [Fact]
    public void MissingFile_IsAnError()
    {
        Run(Path.Combine(_folder, "nope.csv")).ShouldBe(ExitCodes.Error);
    }

    [Fact]
    public void BadArguments_AreAUsageError()
    {
        MasqueCli.Run(["--bogus"], _standardOutput, _standardError, _protector).ShouldBe(ExitCodes.Usage);
        _standardError.ToString().ShouldContain("Usage: masque");
    }

    [Fact]
    public void Help_PrintsUsageAndSucceeds()
    {
        MasqueCli.Run(["--help"], _standardOutput, _standardError, _protector).ShouldBe(ExitCodes.Success);
        _standardOutput.ToString().ShouldContain("Usage: masque");
    }

    /// <summary>
    /// --fake writes people.fake.csv beside the input: sensitive values become realistic fakes (an SSN still looks
    /// like an SSN but starts with 9), amounts are copied as they are, the fakes go to their own vault, and the
    /// console shows counts and paths only.
    /// </summary>
    [Fact]
    public void Fake_WritesAFakeCopyAndPrintsNoValues()
    {
        var input = StandardInput();
        var fakesPath = Path.Combine(_folder, "fakes.db");

        Run(input, "--fake", "--fakes", fakesPath, "--accept").ShouldBe(ExitCodes.Success);

        var copy = File.ReadAllText(Path.Combine(_folder, "people.fake.csv"));
        foreach (var realValue in new[] { Ssn, FirstName, Email, Note, "987-65-4321", "lee@example.org" })
        {
            copy.ShouldNotContain(realValue);
            AllConsoleText.ShouldNotContain(realValue);
        }

        copy.ShouldContain("\"1,234.56\"");
        copy.Split('\n')[1].ShouldMatch(@"^9\d{2}-\d{2}-\d{4},");
        File.Exists(fakesPath).ShouldBeTrue();
        _standardOutput.ToString().ShouldContain("people.fake.csv");
    }

    /// <summary>--fake still stops for review on a new set of columns, and writes nothing.</summary>
    [Fact]
    public void Fake_NewColumns_NeedsReview()
    {
        var input = StandardInput();

        Run(input, "--fake").ShouldBe(ExitCodes.NeedsReview);

        File.Exists(Path.Combine(_folder, "people.fake.csv")).ShouldBeFalse();
    }

    /// <summary>An existing fake copy is never overwritten.</summary>
    [Fact]
    public void Fake_CopyExists_IsAnErrorAndLeavesIt()
    {
        var input = StandardInput();
        var copyPath = WriteInput("people.fake.csv", "keep me\n");

        Run(input, "--fake", "--fakes", Path.Combine(_folder, "fakes.db"), "--accept").ShouldBe(ExitCodes.Error);

        File.ReadAllText(copyPath).ShouldBe("keep me\n");
    }
}
