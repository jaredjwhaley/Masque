# Masque

Masque is a local layer between people or AI assistants and sensitive data. It replaces PII (personally identifiable information) and PHI (protected health information) with consistent fake values, called tokens, before anyone sees them. The same real value always becomes the same token, so joins, counts and "is this the same person?" still work. Real values never leave your machine.

> **Status:** early (0.1.0), Windows first. Three ways in:
> - the `masque` command masks CSV files;
> - the `Masque.Data` and `Masque.EntityFrameworkCore` libraries mask query results inside a .NET app (ADO.NET, Dapper, EF Core);
> - the `masque-mcp` server lets an AI assistant query CSV, Excel, SQLite and SQL Server tables and see only masked results.

> **Not a compliance certification.** Masque lowers the risk of exposing data; it does not by itself make data "de-identified" under HIPAA or any other law. Detection of free text is best-effort. Before you use it on real data, confirm with your compliance team that your organization allows tokenized data to reach your AI vendor.

## The rule

Masque sees everything; the caller (a person or an AI) never sees a sensitive value it isn't allowed to see. Masque prevents exposure, not change: whoever drives the assistant may read the raw data themselves, so writes are fine when the policy allows them.

- **Reads:** sensitive columns come back as tokens, unless the caller's policy shows that type raw.
- **Inserts and updates** may set a sensitive column to a single value the caller supplies (a quoted value, a number, `NULL` or a named parameter), if the policy allows writes.
- **Tokens written back** stand for their real value: a token written as the whole value of a sensitive column of its type is stored as the real value it stands for. A token written anywhere else (another column, inside an expression, an `INSERT` without a column list) is refused, since it would be stored as a fake.
- **Deletes:** allowed, if the policy allows writes.
- **Copying** a sensitive column into another column (`INSERT ... SELECT`, `SET Notes = SSN`) is refused, since it would launder the value into a readable column.

Which columns are sensitive is decided once per table shape, in a config a person reviews (see [Table configs](#table-configs)), never by the code that runs the query.

## Mask a CSV file

```bash
masque people.csv
```

The first time Masque sees a set of columns, it proposes a category for each one, saves the proposal as a config and stops (exit code 2):

```
Columns in people.csv (shape ab38dfa71c868656, proposed):
  EmployeeID    Identifier   header "EmployeeID" suggests Identifier
  First Name    Name         header "First Name" suggests Name
  SSN           Ssn          header "SSN" suggests Ssn
  GrossPay      Money        header "GrossPay" suggests Money
  Notes         FreeText     no header or value pattern matched; masked as free text
```

Edit any category in the config file it names, then mark it reviewed:

```bash
masque people.csv --accept
```

It writes `people.masque.csv`. Files with the same columns run without stopping from then on. Masque never prints a data value, only headers, categories, paths and counts, so its output is safe for an AI assistant to read.

| Option | Default |
| --- | --- |
| `--out <path>` | `<file>.masque.csv` |
| `--accept` | Mark the proposed config as reviewed |
| `--fake` | Write a fake copy (`<file>.fake.csv`) instead; see [Fake copies](#fake-copies) |
| `--fakes <path>` | `%LOCALAPPDATA%\Masque\fakes.db` (the fakes vault, with `--fake`) |
| `--vault <path>` | `%LOCALAPPDATA%\Masque\vault.db` |
| `--configs <dir>` | `%LOCALAPPDATA%\Masque\configs` |

Exit codes: 0 done, 1 error, 2 review needed, 64 bad arguments.

## Fake copies

A masked copy holds tokens, which are built to be recognized (`[ADDRESS-1A2B3C4D]`, or an SSN-shaped token that Masque's write path turns back into the real value). A test or UAT system needs something else: a file that looks real and passes its format checks, with no real person in it. `masque people.csv --fake` (or the `masque_fake_copy` MCP tool, which also takes Excel workbooks) writes `people.fake.csv` beside the source:

- Every value the privacy standards require masked becomes a realistic fake: names from the Census lists, `9xx` SSNs, phones in the fictional `555-0100` to `555-0199` block under a real area code, `first.last@example.invalid` emails, Luhn-valid card numbers starting with 0, VINs with a valid check digit, and streets, cities and counties from made-up and public lists. Birth dates and other personal dates keep the year and get a new month and day. ZIP codes keep their first three digits (`000` for small areas), and ages of 90 and over become `90`. A whole address is split into its parts, each faked on its own, with the state kept.
- Everything else is copied exactly: amounts, codes, pay dates. A value in a kept column that looks sensitive (an SSN in a code column) is replaced by sample text anyway. In Excel, numbers stay numbers and dates stay dates.
- The same real value always gets the same fake, in every file and every week, so joins between copies and repeat runs line up. Two people may share a fake name, as real people do, so join on an ID and never on a name alone. The fakes are kept in their own encrypted vault (`fakes.db`), apart from the tokens, so no fake can be traced to a token. A fake is never equal to a token either, so Masque's write path can't turn one back into real data.
- The source is never changed and an existing copy is never overwritten. The file's config must be reviewed first, as for a masked copy. Only the copy's path and counts are printed.

The CLI fakes every type any standard masks. The MCP tool follows the policy's standards for the `assistant` caller, but not its raw grants: those decide what one person sees, and a copy is made for other people and systems. The tool needs no write permission, since it never changes the source; keep it behind the approval prompt like `masque_execute`.

### Install from source

```bash
dotnet pack src/Tools/Masque.Cli -o nupkg
dotnet tool install --global Masque --add-source nupkg
```

## Use it in a .NET app

### ADO.NET and Dapper

`Masque.Data` wraps any ADO.NET connection (decorators around `DbConnection`, `DbCommand` and `DbDataReader`). Code written against `DbConnection`, including Dapper, works unchanged and gets masked results.

```csharp
using var gate = MasqueGate.Create(new MasqueOptions { Dialects = { new SqliteDialect() } });
using var connection = new SqliteConnection("Data Source=clinic.db").WithMasque(gate);

var people = connection.Query<Person>("SELECT Id, FullName, Ssn FROM People"); // FullName and Ssn are tokens
```

With dependency injection, register one gate for the application and wrap each connection with it:

```csharp
services.AddMasque(o => o.Dialects.Add(new SqlServerDialect()));
// later: var connection = rawConnection.WithMasque(gate);
```

A **dialect** tells Masque about one kind of database: how to list its tables, how to trace a result column back to its table column, and how to guard the connection. `SqliteDialect` (in `Masque.Sqlite`) and `SqlServerDialect` (in `Masque.SqlServer`) ship today.

### EF Core

`Masque.EntityFrameworkCore` registers Masque as EF Core interceptors (hooks EF Core calls before it runs a command, opens a connection or saves):

```csharp
options.UseSqlite(connectionString).UseMasque(gate);
```

- LINQ and raw SQL results come back with sensitive properties holding tokens.
- A token you were shown works in a filter: `db.People.Where(p => p.Ssn == token)` finds the real row.
- Queries that would reveal masked values are refused with `QueryRejectedException`, such as sorting by a masked column.
- `SaveChanges` follows the same write rule as SQL, if the policy allows writes: any property may be saved with a value you supply. A loaded entity holds tokens in masked properties, so each token being saved into a masked column of its type is stored as its real value (`context.Update(entity)` leaves the masked columns as they were), and the entity gets the token back once the save ends. A token saved anywhere else is refused.
- `ExecuteUpdate` and `ExecuteDelete` get the same checks as any SQL.
- Migrations and `EnsureCreated` don't run through a Masque context (schema changes are refused); run them on a plain context.

### Narrowing what one query sees

A caller's policy sets the most they may see raw. Code can only narrow it, never widen it:

- per connection or context: `WithMasque(gate, allowRaw: [SensitiveDataType.Email])`, `UseMasque(gate, allowRaw: [...])`;
- per command: `MaskingDbCommand.AllowedRawTypes`;
- per query, in the SQL itself: a `-- masque: allow Email` comment, which is what EF Core's `TagWith("masque: allow Email")` writes.

## Access policies

A policy file says, for each caller, which sensitive types they see raw and whether they may write. The caller is the signed-in Windows user and their groups (the MCP server uses the caller name `assistant`).

```json
{ "default": { "rawTypes": [], "canWrite": false },
  "rules": [ { "name": "hr", "users": [], "groups": ["CONTOSO\\HR"], "rawTypes": ["Name"], "canWrite": true } ] }
```

**Groups:** `"Address"` in `rawTypes` grants the whole address: `StreetAddress`, `AddressUnit`, `City`, `County`, `State`, `Country` and `Zip`. Name a single part (`"City"`) to grant only that part. `State` and `Country` are never masked: HIPAA Safe Harbor only removes places smaller than a state. Since 2026-12-07, a policy granting `Address` also shows ZIP codes raw.

Masque reads the machine-wide file an administrator controls (`%ProgramData%\Masque\policy.json`) if it exists, else the user's own (`policy.json` in the Masque folder), else applies a locked policy: nothing raw, no writes. A file that can't be read stops Masque rather than being guessed at.

## Table configs

Each table shape (its set of column headers) gets a config file in the configs folder, listing every column's category and why. Masque proposes one the first time it sees a shape, from the headers and a sample of values; nothing is returned from that table until a person reviews it and sets `"reviewedByPerson": true` (or runs `masque --accept` for a CSV file). Anything the detectors can't place is masked as free text ("fail closed"). A guess the detectors aren't sure of says so in its reason ("low confidence, please check: ..."), so the review starts with those columns.

**Privacy standards:** a policy file's `"standards"` list (`HipaaSafeHarbor`, `PciDss`, `Gdpr`) says which laws the data falls under; Masque masks what any of them requires and keeps the rest. Leaving it out applies all of them. A connection (`WithMasque(gate, additionalStandards: [...])`), an EF Core context, a command (`AdditionalStandards`) or an MCP query (`standards`) may add standards, never remove them. Under HIPAA alone, diagnosis codes and race pass; GDPR masks them. Birth years 90+ years back are grouped ("1936 or earlier").

Values HIPAA Safe Harbor lets stay pass through unmasked: states, countries, years (`Year`), dates that aren't about a person such as pay, check and period dates (`NonPersonalDate`, found by header; hire, birth and service dates stay `Date`), short codes, money, and ages up to 89 (`Age`; 90 and over become `90+`). Race, ethnicity, religion and similar GDPR special categories are masked (`SpecialCategory`). Card numbers (Luhn check), VINs (check digit), IP addresses and URLs are recognized by their values; person names and US cities by public-domain Census lists.

### Files without a header row

Column names are shown freely, so a first row that is really data must never be taken for headers. Masque asks when any first-row cell looks like a name, place, address, number, ID or other personal data, or appears again further down its column, or when it recognizes none of the names. The row is then neither shown nor saved: columns appear as `Column1`, `Column2` and so on, and the config has a question only you should answer. Look at the file yourself, then set `firstRow`:

- `"Data"`: there is no header row. The first row is masked and counted like any other, and saved, masked and fake copies have no header row either. Check the categories and set `reviewedByPerson` as usual. A column can't be added to such a file.
- `"Headers"`: the names are real headers. Masque shows them and proposes their config for the usual review.

"Data" also covers later files in the same folder whose name differs only in its digits (such as a date) and whose columns have the same number and detected types; anything else is asked about again. Headers you have already reviewed are never questioned. The check isn't perfect: a first row passes if one value reads like a header and nothing else stands out, so look at the column names when you review.

## Query tables through an assistant

`masque-mcp` is an MCP (Model Context Protocol) server: a local program an AI assistant calls as a tool. It runs every call through the same gate as the libraries, as the caller `assistant`.

| Tool | What it does |
| --- | --- |
| `masque_describe(source)` | Lists tables, columns and each column's category. No values. Proposes a config for any new table shape. |
| `masque_query(source, sql, maxRows, allowTypes)` | Runs one `SELECT` (or `WITH ... SELECT`) and returns the rows masked. `allowTypes` can narrow, never widen, what the policy shows raw. At most 1,000 rows. |
| `masque_execute(source, sql, saveAs?)` | Runs one `INSERT`, `UPDATE` or `DELETE` on any source, or [adds a column](#adding-a-column) to a CSV or Excel file, if the policy lets the assistant write. CSV and Excel changes are saved to the file with a backup, or with `saveAs` to a new file beside a single source file, which is then left unchanged. Returns a row count and the files saved, never data. |

| `masque_fake_copy(source, copyName?)` | Writes a [fake copy](#fake-copies) of one reviewed CSV or Excel file beside it (`<name>.fake.<ext>` by default). Returns the copy's path and counts per type, never data. |

Keep `masque_execute` and `masque_fake_copy` behind your assistant's approval prompt (in Claude Code, a permission rule that asks before each call), so a person sees every write.

A **source** is a CSV/TSV file, an Excel workbook (each sheet is a table), a SQLite database, a folder of CSV and Excel files (each file is a table, so they can be joined), or a name from `sources.json` (for SQL Server, so connection strings never pass through the assistant):

```json
{ "sources": {
    "hr":     { "type": "sqlServer", "connectionString": "Server=.;Database=Hr;Integrated Security=true;TrustServerCertificate=true" },
    "clinic": { "type": "sqlite",    "path": "C:\\data\\clinic.db" },
    "drops":  { "type": "file",      "path": "C:\\data\\drops" } } }
```

### Adding a column

`masque_execute` can add a column at the end of a CSV or Excel table, holding one value in every data row:

```sql
ALTER TABLE Sheet1 ADD COLUMN PayDate DEFAULT '2026-12-25'
```

- The value is one quoted text, a number or `NULL` (the header alone). No expressions, no copying from other columns, and no tokens. In Excel, `yyyy-MM-dd` text becomes a true date.
- The table's config must already be reviewed, and the policy must let the caller write. Without `saveAs`, the previous version is kept beside the file.
- A new column means new headers, so the saved file needs its own reviewed config. Masque proposes one with the reviewed categories carried over and the new column marked `NEW, please check`. It is never marked reviewed for you.
- Refused, with nothing saved: a header the table already has (capitals, spaces and punctuation don't count), and Excel sheets with formulas anywhere in the workbook, charts, pivot tables, *Format as Table*, or anything in or right beside the new column.

CSV and Excel tables are loaded into a private in-memory SQLite database for each call, so one SQL dialect covers every file type. `masque_query` gets a read-only copy. `masque_execute` runs the write on a writable copy, works out which cells and rows changed, and saves just those changes back to each file it touched, keeping the previous version beside it as `<name>.<date-time>.masque-backup.<ext>` (the data file's own extension, so tools that protect data files by extension protect backups too; folder scans skip them). With `saveAs`, the changes go to a new file in the same folder as the source instead: it must not exist yet and keeps the source's extension, the source is not touched, and no backup is made. The same-folder rule keeps the copy as protected as the source. An ISO date (`2026-11-27`) written into an Excel date column is stored as a date in that column's format. Saving is refused, leaving the file as it was, when the file changed on disk since it was read, is open in another program, or can't be saved safely (see the limits below).

**Register it with Claude Code** (build first: `dotnet build src/Tools/Masque.Mcp -c Release`):

```bash
claude mcp add masque --scope user -e MASQUE_HOME=C:\Users\you\.masque -- dotnet <repo>/src/Tools/Masque.Mcp/bin/Release/net10.0/Masque.Mcp.dll
```

Set `MASQUE_HOME` to the same folder for the `masque` CLI too (a user environment variable), so both share one vault, one set of configs and one policy. Packaged apps such as Claude Desktop on Windows redirect `%LOCALAPPDATA%` to a private folder, so without it they would get a separate vault and different tokens.

## How a query is checked and masked

1. **Check.** The SQL is parsed before it runs. Masque accepts one `SELECT`, `INSERT`, `UPDATE` or `DELETE` (optionally after `WITH`), or the one `ALTER TABLE` form that [adds a column](#adding-a-column) to a file, and refuses other schema changes, procedures, `ATTACH`, `SELECT INTO`, set operators (`UNION` and the like) and `OUTPUT`/`RETURNING`. On a masked column it refuses anything that would reveal the value: sorting, `LIKE`, ranges, functions other than `COUNT`, arithmetic, comparison with an unmasked column, setting it to anything but a single supplied value, and copying into another table or column.
2. **Token filters.** A token compared with a masked column (`WHERE Ssn = '912-34-5678'`, as text or as a parameter) is swapped for the real value before the query runs, in every spelling Masque has seen it stored (`123-45-6789`, `123 45 6789`), so lookups and joins across sources line up.
3. **Run.** The database's own guard backs up the check: on SQLite, an authorizer refuses schema changes, `ATTACH` and any write Masque didn't allow. On SQL Server, use a login with least privilege (`DENY UPDATE` on sensitive columns).
4. **Mask.** The database reports, for each result column, the table column it came from (its *lineage*). That column's reviewed category decides the masking, so renaming a column in the query (`SELECT SSN AS x`) changes nothing. A computed column (an aggregate or expression) has no lineage: numbers are shown and text is masked. A readable column whose values look sensitive (an SSN in a "Status" column) is masked anyway.
5. **Errors.** Database errors that could quote a value are replaced with a safe message.

**Known limits.**
- A computed expression deliberately disguised as an amount (`SSN_number + 0 AS total`) can pass through; Masque guards against accidents, not a hostile query writer.
- A token filter matches only spellings Masque has already shown. Positional `?` parameters aren't swapped.
- Tokens are recognized only as a whole written value; a token inside longer text (`'Call <token> today'`) is stored as written. When a token was seen in several spellings, the first in ordinal order is written. A real value that happens to equal a token of the same type is treated as that token.
- SQL Server write checks rely on the token-level SQL check and database permissions; a full T-SQL parser (ScriptDom) is planned.
- Excel number formats are ignored (a ZIP stored as a number loses its leading zero), and a title row above the header isn't detected. Files are reloaded on every call.
- Saving to CSV keeps the delimiter, byte order mark, line endings and the text of every unchanged cell, but rewrites quoting where a field needs it, drops blank lines, and writes UTF-8.
- Changes are saved only to `.xlsx` workbooks without charts or pivot tables (the Excel library might drop those); `.xls`, `.xlsb` and `.xlsm` are refused. A cell holding a formula is never overwritten. New rows go right below the table and deleted rows are removed from the table's columns only; dates written as `yyyy-MM-dd` into a date column are stored as dates, other text as text. An `UPDATE` rewrites only the changed cells in the file, so every other cell keeps its exact stored value, type and format. Adding or deleting rows goes through the Excel library, which rounds numbers to 15 significant digits, so it is refused for a workbook holding a number with more digits than that (float noise such as `55.379999999999995`). Every Excel save is read back and checked against the intended tables before it is written.

## Token formats

| Category | Example token | Why it's safe |
| --- | --- | --- |
| SSN | `912-34-5678` | Numbers starting with 9 are never issued |
| Email | `user123456@example.invalid` | `.invalid` is a reserved domain |
| Phone | `012-345-6789` | North American area codes never start with 0 |
| Name | `Avery Brooks` | Drawn from a made-up name list |
| Identifier | `AB-1234` becomes `QX-8051` | Same length, case and punctuation |
| ZIP | `75201` becomes `752**` | HIPAA Safe Harbor: 3 digits; small areas become `000**` |
| Money, codes | unchanged | Calculations must still reproduce |
| Anything else | `[ADDRESS-1A2B3C4D]` | Redacted until a specific rule exists |

## The vault

The vault is a local SQLite file (`Masque.Vault`). No real value in it is readable:

| Column | Holds | Purpose |
| --- | --- | --- |
| `value_index` | HMAC-SHA256 of the value, under the vault's own key | Finds a value without storing it; can't be reversed or guessed without the key |
| `value_cipher` | The value encrypted with AES-GCM, bound to its row | Lets `reveal` recover the real value |
| `token` | The fake value | What the caller sees |

Values are stored normalized (an SSN as its digits). Each spelling seen in the data is kept in a `spellings` table, indexed and encrypted the same way and bound to its token, so token filters can match how the data is actually stored.

Each vault makes its own random 256-bit key and stores it wrapped by the OS secret store, so only the user who made the vault can open it. Windows uses DPAPI; macOS Keychain and Linux libsecret are planned. Tokens themselves are random, never derived from the real value. A size-limited in-memory cache sits in front of the vault.

```csharp
using var vault = SqliteTokenVault.Open(path, KeyProtectors.ForCurrentPlatform());
var tokenizer = Tokenizer.CreateDefault(vault, CryptoRandomSource.Shared);
tokenizer.Tokenize(SensitiveDataType.Ssn, "123-45-6789"); // same token every run
```

## Build and test

Requires the .NET 10 SDK.

```bash
dotnet build Masque.slnx
dotnet test Masque.slnx
```

## Layout

```
src/Core/Masque.Core/                        Masque.Core: types, detectors, configs, policy, SQL check, tokenizer, fakes, vault contract
src/Core/Masque.Vault/                       Masque.Vault: encrypted SQLite vault, OS key protection
src/Core/Masque.Data/                        Masque.Data: the gate and ADO.NET decorators, dialect contract, DI registration
src/Adapters/Masque.Csv/                     Masque.Csv: CSV sampling and masked copies (CsvHelper)
src/Adapters/Masque.Excel/                   Masque.Excel: workbook sheets as tables (ExcelDataReader)
src/Adapters/Masque.Sqlite/                  Masque.Sqlite: SQLite dialect; hosts CSV/Excel tables in memory
src/Adapters/Masque.SqlServer/               Masque.SqlServer: SQL Server dialect
src/Adapters/Masque.EntityFrameworkCore/     Masque.EntityFrameworkCore: UseMasque interceptors for EF Core
src/Tools/Masque.Cli/                        Masque.Cli: the `masque` command (packs as a dotnet tool)
src/Tools/Masque.Mcp/                        Masque.Mcp: the `masque-mcp` MCP server (packs as a dotnet tool)
tests/<same sections>/<project>.Tests/         xUnit v3 + Shouldly tests, one project per source project
```

SQL Server tests need LocalDB or a `MASQUE_TEST_SQLSERVER` connection string, and are skipped otherwise. Projects live in `src/<Group>/Masque.<Part>/` (tests in `tests/<Group>/Masque.<Part>.Tests/`).

## Roadmap

1. **Core** (in progress): tokenizer, rules, in-memory and encrypted SQLite vaults with Windows key protection, access policies. Next: macOS Keychain and Linux libsecret key protectors, date shifting per person, a vault a team can share.
2. **CSV and CLI** (done): `masque file.csv` writes `file.masque.csv`; header and value detectors; saved configs with a review step. Dates are fully redacted until date shifting lands.
3. **Data access** (first cut done): the ADO.NET gate, SQLite and SQL Server dialects, EF Core interceptors, token filters. Writes (SQL and EF Core SaveChanges) follow the exposure-only rule, with tokens swapped back to real values, and CSV and Excel writes are saved back to the files with a backup. Next: ScriptDom for SQL Server writes, Excel title rows and number formats, caching loaded files.
4. **MCP server and hooks:** `masque_describe`, `masque_query`, `masque_execute` and `masque_fake_copy` done. Next: hooks that block raw reads of data files, and a review step the assistant can't perform itself.
5. **Free text:** NER, a clipboard command, and a prompt-submit hook.
6. **PDF** extraction.
7. **Reveal** command: turns tokens in an assistant's answer back into real values, for you only.
8. **Gateway mode:** a local proxy for assistants that support a custom API base URL.

## Prior art

[PII Shield](https://github.com/UseJunior/PII-Shield), [PrivAiTe](https://pypi.org/project/privaite/), [LLM Guard](https://protectai.github.io/llm-guard/input_scanners/anonymize) and [Microsoft Presidio](https://microsoft.github.io/presidio/) each cover part of this. Masque's focus is what they leave out: column-aware tables (CSV, Excel, SQL), masking inside ordinary .NET data access, tokens that stay the same across files and sessions, realistic format-preserving fakes, HIPAA Safe Harbor rules, and enforcement through policies and hooks.

## License

[MIT](LICENSE)
