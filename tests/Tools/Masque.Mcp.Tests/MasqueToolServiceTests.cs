using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Masque.Core.Config;
using Masque.Core;
using Masque.Vault.Tests.TestSupport;
using Microsoft.Data.Sqlite;

namespace Masque.Mcp.Tests;

/// <summary>
/// Pins down what the assistant actually sees through the Masque tools: table and column descriptions, a review
/// gate on new table shapes, masked query results, token filters, per-query narrowing, policy-controlled writes and
/// safe errors. The overriding rule, checked in nearly every test, is that no synthetic real value appears in a
/// reply unless the policy lets the assistant see that type raw.
/// </summary>
public sealed class MasqueToolServiceTests : IDisposable
{
    // Synthetic values only. Each is distinctive so a leak is easy to spot.
    private const string Ssn = "123-45-6789";
    private const string FirstName = "Zebulon";
    private const string Email = "zebulon.quark@example.com";
    private const string Note = "allergic to penicillin";
    private const string PayrollName = "Ana Zed";
    private const string PayrollSsn = "900-11-1111";

    private const string AssistantSeesEmail =
        """{ "default": { "rawTypes": [], "canWrite": false }, "rules": [ { "name": "ai", "users": ["assistant"], "groups": [], "rawTypes": ["Email"], "canWrite": false } ] }""";

    private const string AssistantCanWrite =
        """{ "default": { "rawTypes": [], "canWrite": false }, "rules": [ { "name": "ai", "users": ["assistant"], "groups": [], "rawTypes": [], "canWrite": true } ] }""";

    private static readonly string[] RealValues = [Ssn, FirstName, Email, Note, "987-65-4321", "Lee", "lee@example.org"];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "masque-tests", $"{Guid.NewGuid():N}");
    private readonly string _data;
    private readonly string _policyPath;
    private readonly MasqueToolService _service;

    public MasqueToolServiceTests()
    {
        _data = Path.Combine(_folder, "data");
        Directory.CreateDirectory(_data);
        _policyPath = Path.Combine(_folder, "policy.json");
        _service = NewService();
    }

    public void Dispose()
    {
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>Builds a service over this test's folder. The policy is read when the gate is built.</summary>
    private MasqueToolService NewService() => MasqueToolService.Create(
        configFolder: Path.Combine(_folder, "configs"),
        vaultPath: Path.Combine(_folder, "vault.db"),
        sourcesPath: Path.Combine(_folder, "sources.json"),
        keyProtector: new FakeKeyProtector("tester"),
        policyPath: _policyPath,
        machinePolicyPath: Path.Combine(_folder, "no-machine-policy.json"));

    /// <summary>Writes the user's policy file and builds a second service that reads it.</summary>
    private MasqueToolService ServiceWithPolicy(string json)
    {
        File.WriteAllText(_policyPath, json);
        return NewService();
    }

    private string PeopleCsv()
    {
        var path = Path.Combine(_data, "people.csv");
        File.WriteAllText(path,
            "PersonId,FirstName,SSN,Email,GrossPay,Status,Notes\n" +
            $"1,{FirstName},{Ssn},{Email},\"1,234.56\",A,{Note}\n" +
            "2,Lee,987-65-4321,lee@example.org,980.00,T,\n");
        return path;
    }

    private string VisitsWorkbook()
    {
        var path = Path.Combine(_data, "visits.xlsx");
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Visits");
        sheet.Cell("A1").Value = "PersonId";
        sheet.Cell("B1").Value = "VisitDate";
        sheet.Cell("A2").Value = 1;
        sheet.Cell("B2").Value = new DateTime(2026, 1, 5);
        sheet.Cell("A3").Value = 1;
        sheet.Cell("B3").Value = new DateTime(2026, 2, 9);
        workbook.SaveAs(path);
        return path;
    }

    /// <summary>
    /// A payroll-shaped workbook (synthetic values) with one "Export" sheet: names, SSNs, a PayDate column of real
    /// dates shown as mm/dd/yyyy, and hours.
    /// </summary>
    private string PayrollWorkbook()
    {
        var path = Path.Combine(_data, "export.xlsx");
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Export");
        sheet.Cell("A1").Value = "EmployeeName";
        sheet.Cell("B1").Value = "Ssn";
        sheet.Cell("C1").Value = "PayDate";
        sheet.Cell("D1").Value = "Hours";
        (string Name, string Ssn, int Hours)[] rows = [(PayrollName, PayrollSsn, 40), ("Bo Yen", "900-22-2222", 32), ("Cy Xu", "900-33-3333", 38)];
        for (var rowIndex = 0; rowIndex < rows.Length; rowIndex++)
        {
            sheet.Cell(rowIndex + 2, 1).Value = rows[rowIndex].Name;
            sheet.Cell(rowIndex + 2, 2).Value = rows[rowIndex].Ssn;
            sheet.Cell(rowIndex + 2, 3).Value = new DateTime(2026, 11, 20);
            sheet.Cell(rowIndex + 2, 4).Value = rows[rowIndex].Hours;
        }

        sheet.Range("C2:C4").Style.NumberFormat.Format = "mm/dd/yyyy";
        workbook.SaveAs(path);
        return path;
    }

    /// <summary>
    /// Checks a reply holds none of the payroll workbook's personal values. Pay dates are left out: they pass through
    /// as non-personal dates, and a query may show them.
    /// </summary>
    private static void ShouldHoldNoPayrollValues(ToolReply reply)
    {
        foreach (var value in new[] { PayrollName, PayrollSsn, "Bo Yen", "900-22-2222" })
        {
            reply.Text.ShouldNotContain(value, Case.Insensitive);
        }
    }

    /// <summary>A SQLite database named "clinic" in sources.json, with one synthetic patient.</summary>
    private void ClinicSource()
    {
        var databasePath = Path.Combine(_data, "clinic.db");
        using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=false"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "CREATE TABLE patients (Mrn TEXT, FirstName TEXT, Email TEXT, Visits INTEGER); " +
                $"INSERT INTO patients VALUES ('A1', '{FirstName}', '{Email}', 3);";
            command.ExecuteNonQuery();
        }

        File.WriteAllText(Path.Combine(_folder, "sources.json"), JsonSerializer.Serialize(new
        {
            sources = new Dictionary<string, object> { ["clinic"] = new { type = "sqlite", path = databasePath } },
        }));
    }

    /// <summary>
    /// Marks every config file reviewed, standing in for the person who reviews them, after applying their
    /// corrections: each override sets the category of the column with that header.
    /// </summary>
    private void ReviewAllConfigs(params (string Header, SensitiveDataType Category)[] overrides)
    {
        foreach (var file in Directory.GetFiles(Path.Combine(_folder, "configs"), "*.json"))
        {
            var json = JsonNode.Parse(File.ReadAllText(file))!;
            foreach (var column in json["columns"]!.AsArray())
            {
                var header = column!["header"]!.GetValue<string>();
                foreach (var (overrideHeader, category) in overrides.Where(entry => entry.Header.Equals(header, StringComparison.OrdinalIgnoreCase)))
                {
                    column["category"] = category.ToString();
                }
            }

            json["reviewedByPerson"] = true;
            File.WriteAllText(file, json.ToJsonString());
        }
    }

    /// <summary>Describes a source and marks its configs reviewed (with any corrections), so queries return rows.</summary>
    private void Reviewed(MasqueToolService service, string source, params (string Header, SensitiveDataType Category)[] overrides)
    {
        service.Describe(source);
        ReviewAllConfigs(overrides);
    }

    /// <summary>The last Markdown table row of a reply.</summary>
    private static string LastRow(ToolReply reply) => reply.Text.Split('\n').Last(line => line.StartsWith('|')).Trim();

    private static void ShouldHoldNoRealValues(ToolReply reply)
    {
        foreach (var value in RealValues)
        {
            reply.Text.ShouldNotContain(value, Case.Insensitive);
        }
    }

    /// <summary>Describing a CSV lists its table, columns and proposed categories, and asks for review, with no values.</summary>
    [Fact]
    public void Describe_Csv_ListsColumnsAndCategoriesWithoutValues()
    {
        var reply = _service.Describe(PeopleCsv());

        reply.IsError.ShouldBeFalse();
        reply.Text.ShouldContain("people");
        reply.Text.ShouldContain("SSN");
        reply.Text.ShouldContain("needs review");
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>A query on a table nobody has reviewed returns review instructions, not rows.</summary>
    [Fact]
    public void Query_BeforeReview_ReturnsReviewInstructionsOnly()
    {
        var reply = _service.Query(PeopleCsv(), "SELECT * FROM people", 50);

        reply.IsError.ShouldBeFalse();
        reply.Text.ShouldContain("review");
        reply.Text.ShouldContain(".json");
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>After review, the query returns masked rows; amounts and codes stay readable.</summary>
    [Fact]
    public void Query_AfterReview_ReturnsMaskedRows()
    {
        var path = PeopleCsv();
        Reviewed(_service, path);

        var reply = _service.Query(path, "SELECT FirstName, SSN, Email, GrossPay, Status, Notes FROM people", 50);

        reply.IsError.ShouldBeFalse();
        reply.Text.ShouldContain("1234.56");
        reply.Text.ShouldContain("| A ");
        reply.Text.ShouldContain("2 rows");
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>Aggregates come back readable: computed numbers pass through.</summary>
    [Fact]
    public void Query_Aggregates_AreReadable()
    {
        var path = PeopleCsv();
        Reviewed(_service, path);

        var reply = _service.Query(path, "SELECT Status, COUNT(*) AS people_count, SUM(GrossPay) AS total_pay FROM people GROUP BY Status ORDER BY Status", 50);

        reply.Text.ShouldContain("| A | 1 | 1234.56 |");
        reply.Text.ShouldContain("| T | 1 | 980 |");
    }

    /// <summary>The same real value gets the same token in every call, so results can be compared across queries.</summary>
    [Fact]
    public void Query_TokensAreStableAcrossCalls()
    {
        var path = PeopleCsv();
        Reviewed(_service, path);

        var first = _service.Query(path, "SELECT SSN FROM people WHERE PersonId = 1", 5);
        var second = _service.Query(path, "SELECT SSN AS again FROM people WHERE PersonId = 1", 5);

        LastRow(first).ShouldBe(LastRow(second));
    }

    /// <summary>An Excel workbook's sheets are tables; dates are masked.</summary>
    [Fact]
    public void Query_ExcelWorkbook_QueriesSheets()
    {
        var path = VisitsWorkbook();
        Reviewed(_service, path);

        var reply = _service.Query(path, "SELECT PersonId, VisitDate FROM Visits", 10);

        reply.IsError.ShouldBeFalse();
        reply.Text.ShouldNotContain("2026-01-05");
        reply.Text.ShouldContain("2 rows");
    }

    /// <summary>A folder is one source whose files are tables, so CSV and Excel files can be joined.</summary>
    [Fact]
    public void Query_Folder_JoinsAcrossFiles()
    {
        PeopleCsv();
        VisitsWorkbook();
        Reviewed(_service, _data);

        var reply = _service.Query(_data,
            "SELECT p.FirstName, COUNT(*) AS visit_count FROM people p JOIN visits v ON v.PersonId = p.PersonId GROUP BY p.FirstName", 10);

        reply.IsError.ShouldBeFalse();
        reply.Text.ShouldContain("| 2 |");
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>A named source from sources.json is opened by name, so connection details never pass through the assistant.</summary>
    [Fact]
    public void Query_NamedSource_UsesSourcesFile()
    {
        ClinicSource();
        Reviewed(_service, "clinic");

        var reply = _service.Query("clinic", "SELECT FirstName FROM patients", 10);

        reply.IsError.ShouldBeFalse();
        reply.Text.ShouldContain("1 row");
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>masque_query only reads; a write sent to it points the assistant at masque_execute and nothing runs.</summary>
    [Fact]
    public void Query_Write_PointsToExecute()
    {
        var reply = _service.Query(PeopleCsv(), $"DELETE FROM people WHERE SSN = '{Ssn}'", 10);

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("masque_execute");
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>A token the assistant was shown can be used in an = filter: Masque swaps it for the real value.</summary>
    [Fact]
    public void Query_TokenFilter_FindsTheRow()
    {
        var path = PeopleCsv();
        Reviewed(_service, path);
        var token = LastRow(_service.Query(path, "SELECT SSN FROM people WHERE PersonId = 1", 5)).Trim('|', ' ');

        var reply = _service.Query(path, $"SELECT PersonId FROM people WHERE SSN = '{token}'", 5);

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("1 row", customMessage: $"token '{token}'");
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>Sorting by a masked column would reveal its order, so it is refused without showing values.</summary>
    [Fact]
    public void Query_OrderByMaskedColumn_IsRefused()
    {
        var path = PeopleCsv();
        Reviewed(_service, path);

        var reply = _service.Query(path, "SELECT PersonId FROM people ORDER BY SSN", 5);

        reply.IsError.ShouldBeTrue();
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>A type the policy lets the assistant see comes back raw.</summary>
    [Fact]
    public void Query_PolicyAllowsType_ShowsItRaw()
    {
        ClinicSource();
        using var service = ServiceWithPolicy(AssistantSeesEmail);
        Reviewed(service, "clinic");

        service.Query("clinic", "SELECT Email FROM patients", 5).Text.ShouldContain(Email);
    }

    /// <summary>allowTypes narrows the policy for one query: a type left out of the list is masked again.</summary>
    [Fact]
    public void Query_AllowTypes_NarrowsThePolicy()
    {
        ClinicSource();
        using var service = ServiceWithPolicy(AssistantSeesEmail);
        Reviewed(service, "clinic");

        var reply = service.Query("clinic", "SELECT Email FROM patients", 5, ["Ssn"]);

        reply.IsError.ShouldBeFalse();
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>allowTypes never widens: asking for a type the policy doesn't grant still gets it masked.</summary>
    [Fact]
    public void Query_AllowTypes_CannotWiden()
    {
        ClinicSource();
        Reviewed(_service, "clinic");

        var reply = _service.Query("clinic", "SELECT FirstName, Email FROM patients", 5, ["Email", "Name"]);

        reply.IsError.ShouldBeFalse();
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>
    /// Under a PCI DSS-only policy an email address isn't protected, so it comes back raw; adding GDPR for one query
    /// masks it again.
    /// </summary>
    [Fact]
    public void Query_Standards_AddToThePolicy()
    {
        ClinicSource();
        using var service = ServiceWithPolicy("""{ "standards": ["PciDss"], "default": { "rawTypes": [], "canWrite": false } }""");
        Reviewed(service, "clinic");

        service.Query("clinic", "SELECT Email FROM patients", 5).Text.ShouldContain(Email);
        var stricterReply = service.Query("clinic", "SELECT Email FROM patients", 5, standards: ["Gdpr"]);

        stricterReply.IsError.ShouldBeFalse();
        ShouldHoldNoRealValues(stricterReply);
    }

    /// <summary>An unknown standard is an error, so a typo can't quietly leave data under fewer rules than asked.</summary>
    [Fact]
    public void Query_UnknownStandard_IsAnError()
    {
        var reply = _service.Query(PeopleCsv(), "SELECT PersonId FROM people", 5, standards: ["Hipa"]);

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("Hipa");
    }

    /// <summary>An unknown name in allowTypes is an error, so a typo isn't silently ignored.</summary>
    [Fact]
    public void Query_UnknownAllowType_IsAnError()
    {
        var reply = _service.Query(PeopleCsv(), "SELECT PersonId FROM people", 5, ["Emial"]);

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("Emial");
    }

    /// <summary>With no policy file the assistant is locked: writes are refused and nothing changes.</summary>
    [Fact]
    public void Execute_LockedPolicy_IsRefused()
    {
        ClinicSource();
        Reviewed(_service, "clinic");

        var reply = _service.Execute("clinic", "DELETE FROM patients");

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("may not write");
        _service.Query("clinic", "SELECT COUNT(*) AS patient_count FROM patients", 5).Text.ShouldContain("| 1 |");
    }

    /// <summary>
    /// When the policy lets the assistant write, a write runs and reports the rows changed, never data. Visits holds
    /// bare numbers, which no detector recognizes, so it is proposed as free text (fail closed); the reviewer marks it
    /// Safe, as a person would.
    /// </summary>
    [Fact]
    public void Execute_PolicyAllowsWrites_Runs()
    {
        ClinicSource();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, "clinic", ("Visits", SensitiveDataType.Safe));

        var reply = service.Execute("clinic", "UPDATE patients SET Visits = Visits + 1");

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("1 row changed");
        ShouldHoldNoRealValues(reply);
        service.Query("clinic", "SELECT SUM(Visits) AS total_visits FROM patients", 5).Text.ShouldContain("| 4 |");
    }

    /// <summary>
    /// Masque only prevents exposure, so with write access the assistant may set a masked column to a value it
    /// supplies; the reply reports the count, never data.
    /// </summary>
    [Fact]
    public void Execute_UpdateOfMaskedColumnWithSuppliedValue_Runs()
    {
        ClinicSource();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, "clinic");

        var reply = service.Execute("clinic", "UPDATE patients SET Email = 'x@example.net'");

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("1 row changed");
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>Copying a masked column into a readable one is still refused: that would expose it.</summary>
    [Fact]
    public void Execute_CopyOfMaskedColumn_IsRefused()
    {
        ClinicSource();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, "clinic", ("Visits", SensitiveDataType.Safe));

        var reply = service.Execute("clinic", "UPDATE patients SET Visits = Email");

        reply.IsError.ShouldBeTrue();
        ShouldHoldNoRealValues(reply);
    }

    /// <summary>
    /// A write to a CSV source is saved back to the file; the reply gives the count and names the backup of the
    /// previous version, never data.
    /// </summary>
    [Fact]
    public void Execute_OnCsv_SavesTheFileWithABackup()
    {
        var path = PeopleCsv();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);

        var reply = service.Execute(path, "UPDATE people SET Status = 'X' WHERE PersonId = 2");

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("1 row changed");
        reply.Text.ShouldContain(".masque-backup.csv");
        ShouldHoldNoRealValues(reply);
        File.ReadAllLines(path)[2].ShouldEndWith(",980.00,X,");
        Directory.GetFiles(_data, "people.*.masque-backup.csv").ShouldHaveSingleItem();
    }

    /// <summary>A token written to a masked CSV column is saved to the file as the real value it stands for.</summary>
    [Fact]
    public void Execute_TokenWrittenToCsv_SavesTheRealValue()
    {
        var path = PeopleCsv();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);
        var token = LastRow(service.Query(path, "SELECT Email FROM people WHERE PersonId = 2", 5)).Trim('|', ' ');

        var reply = service.Execute(path, $"UPDATE people SET Email = '{token}' WHERE PersonId = 1");

        reply.IsError.ShouldBeFalse(reply.Text);
        ShouldHoldNoRealValues(reply);
        File.ReadAllLines(path)[1].ShouldContain(",lee@example.org,");
    }

    /// <summary>A write to an Excel source is saved to the workbook.</summary>
    [Fact]
    public void Execute_OnWorkbook_SavesTheWorkbook()
    {
        var path = VisitsWorkbook();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);

        var reply = service.Execute(path, "DELETE FROM Visits WHERE VisitDate = '2026-01-05'");

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("1 row changed");
        using var workbook = new XLWorkbook(path);
        workbook.Worksheet("Visits").Cell("B2").GetDateTime().ShouldBe(new DateTime(2026, 2, 9));
        workbook.Worksheet("Visits").Cell("A3").IsEmpty().ShouldBeTrue();
    }

    /// <summary>A write that changes nothing leaves the file alone and makes no backup.</summary>
    [Fact]
    public void Execute_OnCsvChangingNothing_LeavesTheFile()
    {
        var path = PeopleCsv();
        var before = File.ReadAllText(path);
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);

        var reply = service.Execute(path, "DELETE FROM people WHERE PersonId = 99");

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("0 rows changed");
        reply.Text.ShouldNotContain("backup");
        File.ReadAllText(path).ShouldBe(before);
        Directory.GetFiles(_data).ShouldHaveSingleItem();
    }

    /// <summary>
    /// The weekly payroll job end to end: PayDate passes through as a non-personal date, and an UPDATE may set it to
    /// a date the assistant supplies; with saveAs the change goes to a new workbook beside the source, which is left byte for
    /// byte as it was. The reply gives the row count and the copy's name, and no value from the file.
    /// </summary>
    [Fact]
    public void Execute_SaveAs_SetsPayDateOnACopy()
    {
        var path = PayrollWorkbook();
        var before = File.ReadAllBytes(path);
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);
        var payDateQuery = service.Query(path, "SELECT EmployeeName, Ssn, PayDate FROM Export", 5);
        ShouldHoldNoPayrollValues(payDateQuery);
        payDateQuery.Text.ShouldContain("2026-11-20");

        var reply = service.Execute(path, "UPDATE Export SET PayDate = '2026-11-27'", saveAs: "export-2026-11-27.xlsx");

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("3 rows changed");
        reply.Text.ShouldContain("export-2026-11-27.xlsx");
        reply.Text.ShouldContain("export.xlsx was not changed");
        reply.Text.ShouldNotContain("backup");
        ShouldHoldNoPayrollValues(reply);
        File.ReadAllBytes(path).ShouldBe(before);
        using var workbook = new XLWorkbook(Path.Combine(_data, "export-2026-11-27.xlsx"));
        var sheet = workbook.Worksheet("Export");
        for (var row = 2; row <= 4; row++)
        {
            sheet.Cell(row, 3).GetDateTime().ShouldBe(new DateTime(2026, 11, 27));
            sheet.Cell(row, 3).Style.NumberFormat.Format.ShouldBe("mm/dd/yyyy");
        }

        sheet.Cell("A2").GetText().ShouldBe(PayrollName);
    }

    /// <summary>
    /// The 2026-11-30 bug end to end: a payroll workbook with a Premium column whose stored numbers carry float noise
    /// (55.379999999999995, under a 2-decimal format). Setting PayDate on every row with saveAs leaves every other
    /// cell of the copy exactly as stored in the source: value, type and style.
    /// </summary>
    [Fact]
    public void Execute_SaveAs_KeepsEveryOtherCellExactly()
    {
        var path = PayrollWorkbook();
        using (var workbook = new XLWorkbook(path))
        {
            var sheet = workbook.Worksheet("Export");
            sheet.Cell("E1").Value = "Premium";
            sheet.Range("E2:E4").Value = 55.38;
            sheet.Range("E2:E4").Style.NumberFormat.Format = "0.00";
            workbook.Save();
        }

        // ClosedXML can't store the noise itself (that is the bug), so it goes into the sheet XML directly.
        using (var document = SpreadsheetDocument.Open(path, isEditable: true))
        {
            foreach (var cell in document.WorkbookPart!.WorksheetParts.Single().Worksheet.Descendants<Cell>()
                .Where(cell => cell.CellReference!.Value!.StartsWith('E') && cell.CellReference.Value != "E1"))
            {
                cell.CellValue = new CellValue("55.379999999999995");
            }
        }

        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);

        var reply = service.Execute(path, "UPDATE Export SET PayDate = '2026-11-30'", saveAs: "export-2026-11-30.xlsx");

        reply.IsError.ShouldBeFalse(reply.Text);
        var before = RawCells(path);
        var after = RawCells(Path.Combine(_data, "export-2026-11-30.xlsx"));
        foreach (var (reference, xml) in before.Where(cell => !cell.Key.StartsWith('C')))
        {
            after[reference].ShouldBe(xml, $"cell {reference}");
        }
    }

    /// <summary>Every cell of a one-sheet workbook as its raw XML (stored value, type and style index), by reference.</summary>
    private static Dictionary<string, string> RawCells(string path)
    {
        using var document = SpreadsheetDocument.Open(path, isEditable: false);
        return document.WorkbookPart!.WorksheetParts.Single().Worksheet.Descendants<Cell>()
            .ToDictionary(cell => cell.CellReference!.Value!, cell => cell.OuterXml);
    }

    /// <summary>A WHERE filter on a masked column works with a token the assistant was shown: only that row changes.</summary>
    [Fact]
    public void Execute_TokenFilterOnWorkbook_UpdatesOnlyThatRow()
    {
        var path = PayrollWorkbook();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);
        var token = LastRow(service.Query(path, "SELECT Ssn FROM Export WHERE Hours = 32", 5)).Trim('|', ' ');

        var reply = service.Execute(path, $"UPDATE Export SET PayDate = '2026-11-27' WHERE Ssn = '{token}'", saveAs: "copy.xlsx");

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("1 row changed");
        ShouldHoldNoPayrollValues(reply);
        using var workbook = new XLWorkbook(Path.Combine(_data, "copy.xlsx"));
        var sheet = workbook.Worksheet("Export");
        sheet.Cell("C2").GetDateTime().ShouldBe(new DateTime(2026, 11, 20));
        sheet.Cell("C3").GetDateTime().ShouldBe(new DateTime(2026, 11, 27));
        sheet.Cell("C4").GetDateTime().ShouldBe(new DateTime(2026, 11, 20));
    }

    /// <summary>A statement that changes no rows writes no copy, and the reply says why.</summary>
    [Fact]
    public void Execute_SaveAsChangingNothing_WritesNoCopy()
    {
        var path = PayrollWorkbook();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);

        var reply = service.Execute(path, "UPDATE Export SET PayDate = '2026-11-27' WHERE Hours = 99", saveAs: "copy.xlsx");

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("0 rows changed");
        reply.Text.ShouldContain("no copy");
        Directory.GetFiles(_data).ShouldHaveSingleItem();
    }

    /// <summary>A copy outside the source's folder is refused through the tool, and nothing is written anywhere.</summary>
    [Fact]
    public void Execute_SaveAsOtherFolder_IsRefused()
    {
        var path = PayrollWorkbook();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);
        var outside = Path.Combine(_folder, "copy.xlsx");

        var reply = service.Execute(path, "UPDATE Export SET PayDate = '2026-11-27'", saveAs: outside);

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("same folder");
        ShouldHoldNoPayrollValues(reply);
        File.Exists(outside).ShouldBeFalse();
    }

    /// <summary>saveAs is for one CSV or Excel file; on a database it is refused before anything runs.</summary>
    [Fact]
    public void Execute_SaveAsOnDatabase_IsRefused()
    {
        ClinicSource();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, "clinic", ("Visits", SensitiveDataType.Safe));

        var reply = service.Execute("clinic", "UPDATE patients SET Visits = 4", saveAs: "copy.db");

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("saveAs");
        LastRow(service.Query("clinic", "SELECT Visits FROM patients", 5)).ShouldBe("| 3 |");
    }

    /// <summary>saveAs on a folder holding several files is refused, since one copy name can't stand for several files.</summary>
    [Fact]
    public void Execute_SaveAsOnFolderOfSeveralFiles_IsRefused()
    {
        var people = PeopleCsv();
        VisitsWorkbook();
        var before = File.ReadAllText(people);
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, _data);

        var reply = service.Execute(_data, "UPDATE people SET Status = 'X'", saveAs: "copy.csv");

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("saveAs");
        ShouldHoldNoRealValues(reply);
        File.ReadAllText(people).ShouldBe(before);
        Directory.GetFiles(_data).Length.ShouldBe(2);
    }

    /// <summary>Masque's own backups in a folder are not loaded as tables, so they never show up or get queried.</summary>
    [Fact]
    public void Describe_Folder_SkipsMasqueBackups()
    {
        PeopleCsv();
        File.Copy(Path.Combine(_data, "people.csv"), Path.Combine(_data, "people.20261124-153000.masque-backup.csv"));

        var reply = _service.Describe(_data);

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldNotContain("20261124");
        reply.Text.ShouldNotContain("masque_backup", Case.Insensitive);
    }

    /// <summary>masque_execute doesn't read; a SELECT sent to it points the assistant at masque_query.</summary>
    [Fact]
    public void Execute_Select_PointsToQuery()
    {
        var reply = _service.Execute(PeopleCsv(), "SELECT * FROM people");

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("masque_query");
    }

    /// <summary>An unknown source is a clear error that lists what a source can be.</summary>
    [Fact]
    public void Describe_UnknownSource_IsAClearError()
    {
        var reply = _service.Describe(Path.Combine(_folder, "missing.csv"));

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("source");
    }

    /// <summary>A query mistake comes back as an error the assistant can act on.</summary>
    [Fact]
    public void Query_Mistake_ReturnsReadableError()
    {
        var path = PeopleCsv();
        Reviewed(_service, path);

        var reply = _service.Query(path, "SELECT nope FROM people", 10);

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("nope");
    }

    /// <summary>
    /// A fake copy of a reviewed CSV: the copy sits beside the source as people.fake.csv with every sensitive value
    /// replaced by a fake and the pay amounts kept; the source is unchanged; the reply gives the copy's name and
    /// counts, never a value. No write permission is needed, since the source is never changed.
    /// </summary>
    [Fact]
    public void FakeCopy_ReviewedFile_WritesTheCopyAndRepliesWithCountsOnly()
    {
        var path = PeopleCsv();
        var before = File.ReadAllText(path);
        Reviewed(_service, path);

        var reply = _service.FakeCopy(path);

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("people.fake.csv");
        reply.Text.ShouldContain("2 rows");
        ShouldHoldNoRealValues(reply);
        File.ReadAllText(path).ShouldBe(before);
        var copy = File.ReadAllText(Path.Combine(_data, "people.fake.csv"));
        foreach (var realValue in RealValues)
        {
            copy.ShouldNotContain(realValue, Case.Insensitive);
        }

        copy.ShouldContain("\"1,234.56\"");
        copy.ShouldContain("980.00");
    }

    /// <summary>The fakes live in their own vault file, never in the token vault.</summary>
    [Fact]
    public void FakeCopy_KeepsFakesInTheirOwnVault()
    {
        var path = PeopleCsv();
        Reviewed(_service, path);

        _service.FakeCopy(path);

        File.Exists(Path.Combine(_folder, "fakes.db")).ShouldBeTrue();
    }

    /// <summary>A file whose config no person has reviewed gets the review prompt and no copy.</summary>
    [Fact]
    public void FakeCopy_UnreviewedFile_AsksForReviewAndWritesNothing()
    {
        var path = PeopleCsv();

        var reply = _service.FakeCopy(path);

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("No copy written");
        ShouldHoldNoRealValues(reply);
        File.Exists(Path.Combine(_data, "people.fake.csv")).ShouldBeFalse();
    }

    /// <summary>A copy that already exists is never overwritten.</summary>
    [Fact]
    public void FakeCopy_CopyExists_IsRefused()
    {
        var path = PeopleCsv();
        Reviewed(_service, path);
        _service.FakeCopy(path);
        var firstCopy = File.ReadAllText(Path.Combine(_data, "people.fake.csv"));

        var reply = _service.FakeCopy(path);

        reply.IsError.ShouldBeTrue();
        File.ReadAllText(Path.Combine(_data, "people.fake.csv")).ShouldBe(firstCopy);
    }

    /// <summary>The copy's name can be chosen; it must keep the source's extension.</summary>
    [Fact]
    public void FakeCopy_NamedCopy_UsesTheName()
    {
        var path = PeopleCsv();
        Reviewed(_service, path);

        var reply = _service.FakeCopy(path, "people-uat.csv");

        reply.IsError.ShouldBeFalse(reply.Text);
        File.Exists(Path.Combine(_data, "people-uat.csv")).ShouldBeTrue();
    }

    /// <summary>Databases and folders are refused: a fake copy is of one CSV or Excel file.</summary>
    [Fact]
    public void FakeCopy_DatabaseSource_IsRefused()
    {
        ClinicSource();

        var reply = _service.FakeCopy("clinic");

        reply.IsError.ShouldBeTrue();
        ShouldHoldNoRealValues(reply);
    }

    private const string AddCheckDate = "ALTER TABLE Export ADD COLUMN CheckDate DEFAULT '2026-12-25'";

    /// <summary>
    /// Adding a column with saveAs writes true dates to a copy, leaves the source alone, and replies with counts and
    /// files only. The copy's config carries the reviewed categories over but waits for a person.
    /// </summary>
    [Fact]
    public void Execute_AddColumn_SaveAs_WritesACopyThatAwaitsReview()
    {
        var path = PayrollWorkbook();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path, ("Hours", SensitiveDataType.Safe));
        var before = File.ReadAllBytes(path);

        var reply = service.Execute(path, AddCheckDate, saveAs: "copy.xlsx");

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("3 rows");
        reply.Text.ShouldContain("copy.xlsx");
        reply.Text.ShouldNotContain("2026-12-25");
        ShouldHoldNoPayrollValues(reply);
        File.ReadAllBytes(path).ShouldBe(before);
        var copy = Path.Combine(_data, "copy.xlsx");
        using (var workbook = new XLWorkbook(copy))
        {
            workbook.Worksheet("Export").Cell("E4").GetDateTime().ShouldBe(new DateTime(2026, 12, 25));
        }

        var waiting = service.Query(copy, "SELECT Hours, CheckDate FROM Export", 10);
        waiting.Text.ShouldContain("No rows returned");
        waiting.Text.ShouldContain("NEW, please check");
        waiting.Text.ShouldContain("carried over");

        ReviewAllConfigs();
        LastRow(service.Query(copy, "SELECT Hours, CheckDate FROM Export", 10)).ShouldBe("| 38 | 2026-12-25 |");
    }

    /// <summary>Without saveAs a CSV is replaced and its previous version kept beside it.</summary>
    [Fact]
    public void Execute_AddColumn_OnCsv_SavesWithABackup()
    {
        var path = PeopleCsv();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);
        var before = File.ReadAllText(path);

        var reply = service.Execute(path, "ALTER TABLE people ADD COLUMN CheckDate DEFAULT '2026-12-25'");

        reply.IsError.ShouldBeFalse(reply.Text);
        ShouldHoldNoRealValues(reply);
        File.ReadAllLines(path)[0].ShouldEndWith(",Notes,CheckDate");
        File.ReadAllLines(path)[2].ShouldEndWith(",2026-12-25");
        Directory.GetFiles(_data).Single(file => file != path).ShouldSatisfyAllConditions(backup => File.ReadAllText(backup).ShouldBe(before));
    }

    /// <summary>When the new headers already have a reviewed config, it is used and no new review is asked for.</summary>
    [Fact]
    public void Execute_AddColumn_HeadersAlreadyReviewed_NeedsNoReview()
    {
        var path = PayrollWorkbook();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);
        service.Execute(path, AddCheckDate, saveAs: "first.xlsx");
        ReviewAllConfigs();

        var reply = service.Execute(path, AddCheckDate, saveAs: "second.xlsx");

        reply.Text.ShouldContain("already reviewed");
        reply.Text.ShouldNotContain("reviewedByPerson");
    }

    /// <summary>
    /// Refused with nothing saved and no new config: a policy without writes, a header the table has (ignoring case,
    /// spaces and punctuation), a header that looks like data, an unknown table, and databases.
    /// </summary>
    [Theory]
    [InlineData(false, "ALTER TABLE Export ADD COLUMN CheckDate DEFAULT '2026-12-25'", "may not write")]
    [InlineData(true, "ALTER TABLE Export ADD COLUMN \" pay date \" DEFAULT '2026-12-25'", "already has a column")]
    [InlineData(true, "ALTER TABLE Export ADD COLUMN \"900-44-4444\" DEFAULT '2026-12-25'", "looks like data")]
    [InlineData(true, "ALTER TABLE Missing ADD COLUMN CheckDate DEFAULT '2026-12-25'", "Missing")]
    [InlineData(true, "ALTER TABLE Export DROP COLUMN Hours", "ADD COLUMN")]
    public void Execute_AddColumn_NotAllowed_ChangesNothing(bool canWrite, string sql, string expected)
    {
        var path = PayrollWorkbook();
        Reviewed(_service, path);
        using var service = canWrite ? ServiceWithPolicy(AssistantCanWrite) : NewService();
        var before = File.ReadAllBytes(path);
        var configs = Directory.GetFiles(Path.Combine(_folder, "configs")).Length;

        var reply = service.Execute(path, sql);

        reply.IsError.ShouldBeTrue(reply.Text);
        reply.Text.ShouldContain(expected);
        reply.Text.ShouldNotContain("2026-12-25");
        reply.Text.ShouldNotContain("900-44-4444");
        File.ReadAllBytes(path).ShouldBe(before);
        Directory.GetFiles(_data).ShouldHaveSingleItem();
        Directory.GetFiles(Path.Combine(_folder, "configs")).Length.ShouldBe(configs);
    }

    /// <summary>A token as the value is refused: it would be stored as a fake, in a column with no reviewed type yet.</summary>
    [Fact]
    public void Execute_AddColumn_TokenValue_IsRefused()
    {
        var path = PayrollWorkbook();
        using var service = ServiceWithPolicy(AssistantCanWrite);
        Reviewed(service, path);
        var token = LastRow(service.Query(path, "SELECT Ssn FROM Export", 10)).Trim('|', ' ');

        var reply = service.Execute(path, $"ALTER TABLE Export ADD COLUMN Ssn2 DEFAULT '{token}'");

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("token");
        reply.Text.ShouldNotContain(token);
        Directory.GetFiles(_data).ShouldHaveSingleItem();
    }

    /// <summary>The table's current config must be reviewed first, and databases are left to their own tools.</summary>
    [Fact]
    public void Execute_AddColumn_UnreviewedOrDatabase_ChangesNothing()
    {
        var path = PayrollWorkbook();
        ClinicSource();
        using var service = ServiceWithPolicy(AssistantCanWrite);

        service.Execute(path, AddCheckDate).Text.ShouldContain("not yet been told");
        Directory.GetFiles(_data, "export*").ShouldHaveSingleItem();

        var reply = service.Execute("clinic", "ALTER TABLE patients ADD COLUMN CheckDate DEFAULT NULL");
        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("CSV or Excel");
    }

    /// <summary>masque_query points an ALTER to masque_execute instead of running it.</summary>
    [Fact]
    public void Query_AddColumn_PointsToExecute()
    {
        var reply = _service.Query(PayrollWorkbook(), AddCheckDate, 10);

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("masque_execute");
    }

    private const string NextFirstName = "Beatriz";

    /// <summary>A CSV with no header row (made-up values). The first row is a person like any other.</summary>
    private string NoHeaderCsv(string name = "roster 2026-12-18.csv", string firstRow = "Maria,Lopez,900-12-3456,38.5", string? folder = null)
    {
        var path = Path.Combine(Directory.CreateDirectory(folder ?? _data).FullName, name);
        File.WriteAllText(path, $"{firstRow}\n{NextFirstName},Nguyen,900-12-3457,40\nMaria,Garcia,900-12-3458,12.25\n");
        return path;
    }

    /// <summary>
    /// Answers the open first-row questions (only the one about <paramref name="fileName"/> when given) and marks them
    /// reviewed, standing in for the person.
    /// </summary>
    private void AnswerFirstRow(string answer, string fileName = "")
    {
        foreach (var file in Directory.GetFiles(Path.Combine(_folder, "configs"), "*.json"))
        {
            var json = JsonNode.Parse(File.ReadAllText(file))!;
            if (json["firstRow"]?.GetValue<string>() == "Unanswered"
                && json["firstRowFile"]!.GetValue<string>().StartsWith(fileName, StringComparison.Ordinal))
            {
                json["firstRow"] = answer;
                json["reviewedByPerson"] = true;
                File.WriteAllText(file, json.ToJsonString());
            }
        }
    }

    /// <summary>The name a CSV file's table has in SQL: anything but letters and digits becomes an underscore.</summary>
    private static string SqlTable(string path) =>
        string.Concat(Path.GetFileNameWithoutExtension(path).Select(character => char.IsLetterOrDigit(character) ? character : '_'));

    /// <summary>Everything Masque saved in the config folder, file names included.</summary>
    private string SavedConfigs() => string.Join('\n', Directory.GetFiles(Path.Combine(_folder, "configs")).Select(file => file + File.ReadAllText(file)));

    /// <summary>
    /// A first row that may be data is neither shown nor saved: columns are named by position and the person is asked.
    /// Covers names, places, addresses, numbers, values repeated below, and rows with no header Masque knows.
    /// </summary>
    [Theory]
    [InlineData("Maria,Lopez,Notes,Code")]
    [InlineData("Lopez,Status,Notes,Code")]
    [InlineData("\"Lopez, Maria\",Status,Notes,Code")]
    [InlineData("Name,Springfield,Notes,Code")]
    [InlineData("Name,12 Oak Street,Notes,Code")]
    [InlineData("Name,Status,A10017,Code")]
    [InlineData("Name,Status,Notes,38.5")]
    [InlineData("Name,Status,Notes,\"$1,500.00\"")]
    [InlineData("Name,Status,900-12-3456,Code")]
    [InlineData("Name,Nguyen,Notes,Code")]
    [InlineData("Zorbex,Quill,Blenk,Frume")]
    public void Describe_FirstRowMayBeData_AsksWithoutShowingIt(string firstRow)
    {
        var reply = _service.Describe(NoHeaderCsv(firstRow: firstRow));

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("Column1");
        reply.Text.ShouldContain("Column4");
        reply.Text.ShouldContain("\"firstRow\"");
        foreach (var text in new[] { reply.Text, SavedConfigs() })
        {
            foreach (var value in new[] { "Maria", "Lopez", "Springfield", "Oak", "A10017", "38.5", "1,500", "900-12", "Nguyen", "Zorbex" })
            {
                text.ShouldNotContain(value, Case.Insensitive);
            }
        }
    }

    /// <summary>Until the question is answered no rows come back, even if the config is marked reviewed.</summary>
    [Fact]
    public void Query_FirstRowUnanswered_ReturnsNoRows()
    {
        var path = NoHeaderCsv();
        _service.Describe(path);
        ReviewAllConfigs();

        var reply = _service.Query(path, "SELECT Column4 FROM roster_2026_12_18", 10);

        reply.Text.ShouldContain("No rows returned");
        reply.Text.ShouldNotContain("38.5");
    }

    /// <summary>
    /// Answered "Data": the first row is counted and masked like the others, a filter on its token finds it, and next
    /// week's file (same name but for its digits) needs no new review.
    /// </summary>
    [Fact]
    public void Query_FirstRowIsData_CountsAndMasksIt_ThenAppliesToNextWeek()
    {
        _service.Describe(NoHeaderCsv());
        AnswerFirstRow("Data");

        foreach (var name in new[] { "roster 2026-12-18.csv", "roster 2026-12-25.csv" })
        {
            var table = SqlTable(name);
            var path = NoHeaderCsv(name);
            LastRow(_service.Query(path, $"SELECT COUNT(*) AS n FROM {table}", 10)).ShouldBe("| 3 |");

            var first = _service.Query(path, $"SELECT Column1 FROM {table} LIMIT 1", 10);
            first.IsError.ShouldBeFalse(first.Text);
            first.Text.ShouldNotContain("Maria");
            var token = LastRow(first).Trim('|', ' ');
            LastRow(_service.Query(path, $"SELECT COUNT(*) AS n FROM {table} WHERE Column1 = '{token}'", 10)).ShouldBe("| 2 |");
        }

        _service.Describe(NoHeaderCsv()).Text.ShouldContain("no header row");
    }

    /// <summary>Without headers two files can look alike, so another folder, name, width or kind of column asks again.</summary>
    [Theory]
    [InlineData("other folder")]
    [InlineData("other name")]
    [InlineData("extra column")]
    [InlineData("columns moved")]
    public void Query_FirstRowIsData_DoesNotApplyToADifferentLayout(string difference)
    {
        _service.Describe(NoHeaderCsv());
        AnswerFirstRow("Data");

        var path = difference switch
        {
            "other folder" => NoHeaderCsv(folder: Path.Combine(_data, "second")),
            "other name" => NoHeaderCsv("payroll 2026-12-18.csv"),
            _ => NoHeaderCsv("roster 2026-12-25.csv"),
        };
        if (difference == "extra column")
        {
            File.WriteAllText(path, "Maria,Lopez,900-12-3456,38.5,1\nBo,Nguyen,900-12-3457,40,1\n");
        }
        else if (difference == "columns moved")
        {
            File.WriteAllText(path, "900-12-3456,Maria,Lopez,38.5\n900-12-3457,Bo,Nguyen,40\n");
        }

        var reply = _service.Query(path, $"SELECT * FROM {SqlTable(path)}", 10);

        reply.Text.ShouldContain("No rows returned");
        reply.Text.ShouldContain("\"firstRow\"");
        reply.Text.ShouldNotContain("Maria");
    }

    /// <summary>
    /// Answered "Headers": the names are shown and get the usual review. Files with those headers aren't asked about
    /// again, but a file whose first row differs is, even with the same name pattern.
    /// </summary>
    [Fact]
    public void Describe_FirstRowIsHeaders_ShowsThem_ForThoseHeadersOnly()
    {
        const string odd = "Zorbex,Quill,Blenk,Frume";
        var path = NoHeaderCsv(firstRow: odd);
        _service.Describe(path);
        AnswerFirstRow("Headers");

        var nextWeek = NoHeaderCsv("roster 2026-12-25.csv");
        _service.Describe(nextWeek).Text.ShouldNotContain("Maria");

        var reply = _service.Describe(path);
        reply.Text.ShouldContain("Zorbex");
        reply.Text.ShouldContain("needs review");
        reply.Text.ShouldNotContain("\"firstRow\"");

        _service.Describe(NoHeaderCsv("elsewhere.csv", odd)).Text.ShouldContain("Zorbex");
        _service.Describe(nextWeek).Text.ShouldNotContain("Maria");
    }

    /// <summary>
    /// Next week's file looks the same but for its date, yet a "Headers" answer says nothing about its first row. Here the
    /// answer was a mistake, and it must not spread: the new file is asked about, with nothing shown.
    /// </summary>
    [Fact]
    public void Describe_HeadersAnsweredForAnotherFile_AsksAgain()
    {
        _service.Describe(NoHeaderCsv());
        AnswerFirstRow("Headers");

        var reply = _service.Describe(NoHeaderCsv("roster 2026-12-25.csv", "Ana,Smith,900-12-3459,12"));

        reply.Text.ShouldContain("\"firstRow\"");
        reply.Text.ShouldNotContain("Smith");
        Directory.GetFiles(Path.Combine(_folder, "configs")).ShouldHaveSingleItem();
        SavedConfigs().ShouldContain("Unanswered");
    }

    /// <summary>A "Headers" answer is about the file as it was: once its content changes, Masque asks again.</summary>
    [Fact]
    public void Describe_FirstRowIsHeaders_FileChangedSince_AsksAgain()
    {
        var path = NoHeaderCsv(firstRow: "Zorbex,Quill,Blenk,Frume");
        _service.Describe(path);
        AnswerFirstRow("Headers");
        NoHeaderCsv();
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        var reply = _service.Describe(path);

        reply.Text.ShouldNotContain("Maria");
        reply.Text.ShouldContain("\"firstRow\"");
    }

    /// <summary>Headers a person already reviewed are not asked about, however unusual.</summary>
    [Fact]
    public void Describe_HeadersReviewedBefore_AsksNothing()
    {
        string[] headers = ["Zorbex", "Quill", "Blenk", "Frume"];
        new ConfigStore(Path.Combine(_folder, "configs")).Save(new MaskConfig(SchemaFingerprint.Compute(headers), ReviewedByPerson: true,
            [.. headers.Select(header => new ColumnRule(header, SensitiveDataType.FreeText, "checked"))]));

        _service.Describe(NoHeaderCsv(firstRow: string.Join(',', headers))).Text.ShouldContain("Zorbex  ");
    }

    /// <summary>A write to a CSV without headers can change its first row, and the saved file still has no header row.</summary>
    [Fact]
    public void Execute_NoHeaderCsv_SavesWithoutAHeaderRow()
    {
        var path = NoHeaderCsv("roster.csv");
        using var service = ServiceWithPolicy(AssistantCanWrite);
        service.Describe(path);
        AnswerFirstRow("Data");

        var reply = service.Execute(path, "UPDATE roster SET Column4 = 41 WHERE Column3 = '900-12-3456'");

        reply.Text.ShouldContain("1 row changed");
        File.ReadAllText(path).ShouldBe($"Maria,Lopez,900-12-3456,41\n{NextFirstName},Nguyen,900-12-3457,40\nMaria,Garcia,900-12-3458,12.25\n");
    }

    /// <summary>A column can't be added where there is no header row to name it in.</summary>
    [Fact]
    public void Execute_AddColumn_NoHeaderRow_IsRefused()
    {
        var path = NoHeaderCsv("roster.csv");
        using var service = ServiceWithPolicy(AssistantCanWrite);
        service.Describe(path);
        AnswerFirstRow("Data");

        var reply = service.Execute(path, "ALTER TABLE roster ADD COLUMN PayDate DEFAULT '2026-12-25'");

        reply.IsError.ShouldBeTrue();
        reply.Text.ShouldContain("no header row");
        Directory.GetFiles(_data).ShouldHaveSingleItem();
    }

    /// <summary>A fake copy of a file without headers fakes the first row too.</summary>
    [Fact]
    public void FakeCopy_NoHeaderCsv_FakesTheFirstRow()
    {
        var path = NoHeaderCsv("roster.csv");
        _service.Describe(path);
        AnswerFirstRow("Data");

        var reply = _service.FakeCopy(path);

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("3 rows");
        var copy = File.ReadAllText(Path.Combine(_data, "roster.fake.csv"));
        copy.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(3);

        // Whole cells are compared, because a fake such as "Mariam" may contain the real name.
        copy.Split('\n')[0].Split(',').ShouldNotContain("Maria");
        copy.ShouldNotContain("900-12-3456");
    }

    /// <summary>
    /// Each sheet of a workbook gets its own answer: one has headers and one doesn't. Saving a change to the first row
    /// of the sheet without headers keeps both as they were.
    /// </summary>
    [Fact]
    public void Execute_WorkbookWithOneNoHeaderSheet_ChangesItsFirstRow()
    {
        var path = PayrollWorkbook();
        using (var workbook = new XLWorkbook(path))
        {
            var sheet = workbook.AddWorksheet("Raw");
            sheet.Cell("B2").Value = "Maria";
            sheet.Cell("C2").Value = 38.5;
            sheet.Cell("B3").Value = NextFirstName;
            sheet.Cell("C3").Value = 40;
            sheet.Cell("D3").Value = "late";
            workbook.Save();
        }

        using var service = ServiceWithPolicy(AssistantCanWrite);
        var described = service.Describe(path);
        described.Text.ShouldContain("EmployeeName");
        described.Text.ShouldContain("Column3");
        described.Text.ShouldNotContain("Maria");
        ReviewAllConfigs();
        AnswerFirstRow("Data");

        var reply = service.Execute(path, "UPDATE Raw SET Column2 = 1 WHERE Column1 = 'Maria'", saveAs: "copy.xlsx");

        reply.IsError.ShouldBeFalse(reply.Text);
        reply.Text.ShouldContain("1 row changed");
        using var copy = new XLWorkbook(Path.Combine(_data, "copy.xlsx"));
        copy.Worksheet("Raw").Cell("C2").GetDouble().ShouldBe(1);
        copy.Worksheet("Raw").Cell("B2").GetString().ShouldBe("Maria");
        copy.Worksheet("Export").Cell("A1").GetString().ShouldBe("EmployeeName");
    }

    /// <summary>In a folder, a file without headers is asked about while the others work as usual.</summary>
    [Fact]
    public void Describe_FolderWithANoHeaderFile_AsksAboutThatFileOnly()
    {
        PeopleCsv();
        NoHeaderCsv("roster.csv");

        var reply = _service.Describe(_data);

        reply.Text.ShouldContain("PersonId");
        reply.Text.ShouldContain("Column1");
        reply.Text.ShouldNotContain("Maria");
        ShouldHoldNoRealValues(reply);
    }
}
