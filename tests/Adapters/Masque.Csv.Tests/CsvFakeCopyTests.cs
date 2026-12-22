using Masque.Core;
using Masque.Core.Detection;
using Masque.Core.Fakes;
using Masque.Core.Policy;
using Masque.Core.Tables;
using Masque.Core.Vault;

namespace Masque.Csv.Tests;

/// <summary>
/// End to end on a real CSV (synthetic values): the fake copy sits beside the source with the same delimiter, masked
/// columns hold fakes in the same formats, kept columns are byte-for-byte the same, and the source is untouched.
/// </summary>
public sealed class CsvFakeCopyTests : IDisposable
{
    private const string Original = "Name;SSN;Phone;GrossPay\nPat Smith;123-45-6789;(214) 555-1234;1250.00\n";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "masque-tests", $"{Guid.NewGuid():N}");

    public CsvFakeCopyTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Fakes keep the real values' formats; the pay amount and the source file stay exactly as they were.</summary>
    [Fact]
    public void FakeCopy_FakesMaskedColumnsInTheirFormats()
    {
        var path = Path.Combine(_folder, "payroll.csv");
        File.WriteAllText(path, Original);
        var maker = FakeMaker.CreateDefault(new InMemoryTokenVault(), new InMemoryTokenVault(), new CryptoRandomSource(), TimeProvider.System);
        var writer = new FakeCopyWriter(maker, ColumnClassifier.Default);
        SensitiveDataType[] types = [SensitiveDataType.Name, SensitiveDataType.Ssn, SensitiveDataType.Phone, SensitiveDataType.Money];

        var result = writer.Write(CsvFile.Open(path), [types], MaskingRequirements.Strictest, FakeCopyWriter.DefaultCopyPath(path));

        File.ReadAllText(path).ShouldBe(Original);
        var lines = File.ReadAllLines(result.CopyPath);
        lines[0].ShouldBe("Name;SSN;Phone;GrossPay");
        var cells = lines[1].Split(';');
        cells[0].ShouldMatch(@"^[A-Z][A-Za-z'-]+ [A-Z][A-Za-z'-]+$");
        cells[0].ShouldNotBe("Pat Smith");
        cells[1].ShouldMatch(@"^9\d{2}-\d{2}-\d{4}$");
        cells[2].ShouldMatch(@"^\([2-9]\d{2}\) 555-01\d{2}$");
        cells[3].ShouldBe("1250.00");
    }
}
