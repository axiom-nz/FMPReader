# FmpReader

A .NET library and command-line tool for reading FileMaker Pro database files directly. No FileMaker Pro, no ODBC driver, no running host.

`FmpReader` opens an `.fp7` or `.fmp12` file, walks its internal block chain, and exposes the database's shape and contents through a small, strongly typed API. It started as a port of the [fmptools](https://github.com/evanmiller/fmptools) C library by Evan Miller and has since diverged from it, adding typed values among other changes. The CLI's `--text` mode uses fmptools-compatible text, with some differences described [below](#reproducing-fmptoolsfmp2sqlite-output).

## Install

```shell
dotnet add package FmpReader
```

The library targets `netstandard2.0`, so it runs on .NET Framework 4.6.1+ and .NET Core 2.0+ (including .NET 10). Only the library is packaged; the CLI runs from source and targets .NET 10.

## Build

```sh
dotnet build FmpReader.sln
dotnet test
```

Building the solution and running the CLI or tests require the .NET 10 SDK. The solution builds with `TreatWarningsAsErrors=true`.

## Current limitations

- **The first listing of tables walks the whole file.** A complete `ListTables` walk records the key range of each leaf; later table reads use those ranges to narrow the blocks visited. Memory is a few tens of bytes per block.
- **No container data yet.** Container blobs are not read; a container cell or global is delivered as its reference text.
- **fp7 and fmp12 only.** fp3/fp5, encrypted files, and unknown formats are rejected with `FmpException` (`UnsupportedFormat`, `EncryptedFile`, or `BadMagicNumber`).

## Library

### Open a file

```csharp
using FmpReader;

using var file = FmpFile.Open("Example.fmp12");

Console.WriteLine($"{file.FileName} — FileMaker {file.VersionString}");
Console.WriteLine($"Locale {file.Locale.DateOrder}, decimal '{file.Locale.DecimalSeparator}' ({file.LocaleSource})");
```

`Open` also accepts a seekable stream. The `FmpFile` owns the stream and disposes it when the file is disposed, so do not use or close a stream you passed in. If `Open` throws, it leaves the caller's stream open. Copy a non-seekable source to a temp file and open that path instead.

```csharp
using var file = FmpFile.Open(stream, "Example.fmp12");
```

Concurrent walks over one `FmpFile` from multiple threads are supported: block reads serialize internally, and record content stays streaming. A single `IEnumerable<FmpCell>` enumerator remains single-thread-use; never advance one enumerator from two threads. Keep the file open until walks finish: a read after disposal can end with `BadSectorCount`, and advancing an enumerator after disposal throws `ObjectDisposedException`. A `TextWriter` shared across concurrent walks, such as `Diagnostics`, must itself be thread-safe. For parallel block reads, open one `FmpFile` per reader; each maintains its own leaf map and incurs the I/O and memory cost of building it.

Options are read once, by `Open`:

```csharp
var options = new FmpOpenOptions
{
    Diagnostics = Console.Error,
    NumberParsing = FmpNumberParsing.FileMakerDigits,
};

using var file = FmpFile.Open("Example.fmp12", options);
```

### List tables and columns

```csharp
foreach (var table in file.ListTables())
{
    Console.WriteLine(table.Name);

    foreach (var column in file.ListColumns(table))
        Console.WriteLine($"  {column.Index}: {column.Name} [{column.Type} {column.Kind}] x{column.MaxRepetitions}");
}
```

### Read record values

`ReadValues` calls the handler once per stored repetition, in file order, and returns the walk's `FmpError`:

```csharp
var error = file.ReadValues(table, cell =>
{
    // Globals, summaries and unstored calculations can still hold a stale record value.
    // Skip them when building a table from records.
    if (!cell.Column.HasRecordValues)
        return true;

    Console.WriteLine($"{cell.Row} {cell.RecordId} {cell.Column.Name}[{cell.Repetition}] = {cell.Value.Text}");
    return true; // false requests a stop
});

if (error != FmpError.Ok)
    Console.Error.WriteLine($"walk ended early: {error}");
```

`ReadValues` delivers its own `FmpColumn` objects; match them to `ListColumns` output by `Index` within the table, never by reference or name.

`cell.Row` counts encountered records from 1 in file order; deleted record IDs do not create gaps in it. The counter also advances if column indexes decrease within the same record key. `cell.RecordId` is FileMaker's record id, which stays the same when other records are deleted and can have gaps. Records with no delivered values do not receive a `Row`. `cell.Repetition` is 1 for a non-repeating field. Missing cells and repetitions are not delivered, but a stored empty value can be delivered. Reconstruct a grid by placing each value at `(Row, Column.Index, Repetition)`:

```csharp
var cells = new Dictionary<(int Row, int Column, int Repetition), object?>();

file.ReadValues(table, cell =>
{
    cells[(cell.Row, cell.Column.Index, cell.Repetition)] = cell.Value.ToObject();
    return true;
});
```

`EnumerateValues` yields the same cells lazily. Each `foreach` starts a fresh walk, and breaking out of the loop stops it without an exception:

```csharp
foreach (var cell in file.EnumerateValues(table))
{
    cells[(cell.Row, cell.Column.Index, cell.Repetition)] = cell.Value.ToObject();
}
```

On a walk error, `ReadValues` returns the code after delivering what it read, while `EnumerateValues` throws `FmpException` after yielding what it read. Prefer `ReadValues` when you need the code without an exception. Error reporting on later walks depends on the text mode, as described under [Errors](#errors).

When a `ReadValues` or `ReadJoinedValues` handler returns `false`, the walk returns `UserAborted` if it otherwise succeeded; a parse error in the current block takes precedence.

### Typed values

`cell.Value.Text` is the decoded value before type conversion, subject to the selected text mode. `cell.Value.Status` says how it was interpreted:

| Status | Meaning |
|---|---|
| `Converted` | The text parsed as the column's type in the file's locale. Every value of a text column is `Converted`. |
| `Blank` | Empty or whitespace-only, in a number, date, time or timestamp column. |
| `Unconverted` | The text did not parse, or the column type is unknown or container. |
| `Extracted` | A number read by FileMaker-style digit extraction (`NumberParsing = FmpNumberParsing.FileMakerDigits`). |

Read the typed value with `Get<T>()` (no boxing) or `ToObject()` (boxed). `Get<T>()` returns `null` for a blank or unconverted value; `ToObject()` returns `Text` for Blank and Unconverted, so a delivered-but-empty cell is `""`, distinct from a cell that was never delivered:

```csharp
decimal? amount = cell.Value.Get<decimal>();
DateTime? created = cell.Value.Get<DateTime>();
TimeSpan? elapsed = cell.Value.Get<TimeSpan>();

object? value = cell.Value.ToObject();
```

`Get<T>()` supports `decimal`, `DateTime` and `TimeSpan`, and returns `null` for any other `T`. The `Number`, `DateTime` and `Time` properties expose the same values.

`ToCanonicalString()` renders a `Converted` or `Extracted` number, date, time or timestamp as culture-invariant canonical text — the same typed form the CLI writes: numbers keep their scale (`31.8750`), dates are `yyyy-MM-dd`, timestamps are `yyyy-MM-dd HH:mm:ss` with `.fffffff` when fractional, times are `[-]H:mm:ss` with unbounded hours and `.fffffff` when fractional. It returns `null` for any other value and never depends on the current culture.

FileMaker renders end-of-day midnight as `24:00:00`, so a Time column can hold `TimeSpan` values of 24 hours or more. `FmpValue.NormalizeTimeSpan` wraps a non-negative time to time-of-day (`24:00:00` becomes `00:00:00`, `25:00:00` becomes `01:00:00`) and leaves negative values, which are durations, unchanged.

**Dates and times.** `Text` is the fidelity path for dates and times. Typed parsing uses the file's locale date order, so a day/month pair where both components are ≤ 12 can parse under an interpretation other than the one the author typed when the locale is inferred or the data was entered inconsistently. Text that does not parse arrives as `Unconverted` with its raw `Text`, so a typed column can hold mixed types; consumers needing fidelity read `Text`.

### Read globals

Globals hold one value per file, not one per record. Read their saved values with `ReadGlobals`:

```csharp
foreach (var global in file.ReadGlobals(table))
    Console.WriteLine($"{global.Column.Name}[{global.Repetition}] = {global.Value.ToObject()}");
```

Each `FmpGlobalValue` has a `Column`, a 1-based `Repetition`, and a `Value` typed like a record value. A global that was never set in the saved file is absent from the list. `ReadGlobals` and `ReadValues` build their own `FmpColumn` objects, so match them to `ListColumns` output by `Index`, not by reference.
`ReadValues` can still deliver stale record values for global columns; filter those with `HasRecordValues`, as shown above.

### Errors

`Open`, `ListTables`, `ListColumns` and `ReadGlobals` throw `FmpException` on file or walk errors; its `Code` is the `FmpError`. `TryListColumns` and `TryReadGlobals` return the walk code and hand back whatever was read before it; `ReadValues` returns the code, while `EnumerateValues` throws after yielding partial results. A block's retained partial parse error is reported on later walks in `FmpTextMode.Faithful`; in `FmpTextMode.Fmptools`, as in fmptools, it is reported on the first walk only.

### Reproducing fmptools/fmp2sqlite output

To reproduce the CLI's `--text` values from the library:

1. Open with `TextMode = FmpTextMode.Fmptools`.
2. Walk the tables in `ListTables` order.
3. Deliver the cells in delivery order using `Row`; deleted record IDs do not make row numbers sparse.
4. Join each cell's repetitions with `ReadJoinedValues`: U+001D between repetitions, a leading empty segment per missing repetition before the first stored one, and one per skipped repetition between stored ones.
5. Match columns by `Index`.

The CLI additionally replaces spaces with `_` in column names and skips tables with no columns. Unlike fmptools, it can continue after such a table instead of stopping. Its output is therefore not guaranteed to match fmptools byte for byte. The corpus tests compare SQLite schema and contents against golden databases, including project-generated goldens where the reference stops at a fieldless table.

### Determinism

For an unchanged file, options and library version, successful walks deliver tables and columns in index order and cells in file order. Consumers can hash their own serialized table output to regression-check pipelines; SQLite database bytes are not a cross-version compatibility guarantee.

### API at a glance

| Member | Behavior |
|---|---|
| `FmpFile.Open(string path, FmpOpenOptions? options = null)` | Opens a file and reads its locale. Throws `FmpException` on failure. |
| `FmpFile.Open(Stream stream, string? fileName = null, FmpOpenOptions? options = null)` | Same, from a seekable stream. |
| `file.Locale`, `file.LocaleSource`, `file.NumberParsing` | The locale values are typed in, where it came from, and the number mode. |
| `file.ListTables()` | Tables in index order; throws `FmpException` on a walk error. |
| `file.ListColumns(table)` | Columns in index order; throws `FmpException` on a walk error. |
| `file.TryListColumns(table, out columns)` | Returns the walk's `FmpError`; `columns` holds what was read before it. |
| `file.ReadValues(table, handler)` | Returns the walk's `FmpError` after delivering values. Delivers stale values of columns whose `HasRecordValues` is false; skip them. |
| `file.ReadJoinedValues(table, handler)` | Returns the walk's `FmpError`; delivers each cell with its repetitions joined by U+001D exactly as `--text` renders them. |
| `file.EnumerateValues(table)` | Lazily yields the cells `ReadValues` delivers; break to stop. Throws `FmpException` after a walk error. |
| `file.ReadGlobals(table)` | Every stored global value; throws `FmpException` on a walk error. |
| `file.TryReadGlobals(table, out globals)` | Returns the walk's `FmpError`; `globals` holds what was read before it. |
| `FmpValueHandler(FmpCell cell)` | Called once per stored repetition; return `true` to continue or `false` to stop. |
| `FmpJoinedValueHandler(int row, FmpColumn column, string value)` | Called once per joined cell; return `true` to continue or `false` to stop. |
| `FmpCell` | `Row`, `RecordId`, `Column`, `Repetition` (1-based) and `Value`. |
| `FmpGlobalValue` | `Column`, `Repetition` (1-based) and `Value`. |
| `FmpValue` | `Type`, `Status`, `Text`, `Number`, `DateTime`, `Time`, `Get<T>()`, `ToObject()`, `ToCanonicalString()`; `NormalizeTimeSpan()` wraps a time to time-of-day. `ToString()` is `Text`. Accessors return `null` instead of throwing. |
| `FmpException` | `Code`, the `FmpError`; the message is `FileMaker file error: {Code}`. |
| `FmpOpenOptions` | `DefaultLocale`, `Diagnostics`, `NumberParsing`, `TextMode`; all read once by `Open`. |
| `file.Diagnostics` | The `TextWriter` parser warnings go to, or `TextWriter.Null`. |

`FmpOpenOptions.TextMode` selects how `Open` decodes names and values:

| Decode | `Faithful` (default) | `Fmptools` |
|---|---|---|
| Tab characters | kept | become spaces |
| CR, LF | kept | become LF |
| Leading spaces of names and values | kept | stripped |
| Names | no fixed compatibility limit | limited to the fmptools name buffer |
| Retained partial block parse errors | reported on later walks | reported on the first walk only |

The CLI sets `Fmptools` for `--text` and `--audit --compat`.

## CLI: FileMaker to SQLite

```
Usage: FmpReader.Cli [--text | --audit [--compat]] [--filemaker-digits] [input file] [output file]
```

```sh
dotnet run --project src/FmpReader.Cli -- Example.fmp12 Example.sqlite
```

The flags may come in any order, before or after the two paths, and each may appear once. An unknown flag, a repeated flag, `--text` with `--audit`, `--compat` without `--audit`, or anything other than two paths prints the usage line to stdout and exits `1`. Paths cannot begin with `--`. Progress (`CREATE TABLE "..."`) goes to stderr. A table with no columns is skipped with a note on stderr. In SQLite modes, a table whose columns fail to read or that cannot be created exits `1` and leaves the tables already written.

The SQLite modes currently ignore record-value and global walk error codes, and audit mode ignores column, record-value and global walk error codes. An exit code of `0` therefore does not guarantee a complete export: an input read or parse error can leave partial output. Stderr may contain diagnostics, but does not report every walk error. For programmatic extraction that needs to detect incomplete walks, use the library and check each returned error code.

| Mode | Output |
|---|---|
| default | Typed SQLite with faithful text and table names; spaces in column names become `_`. |
| `--text` | fmptools-compatible SQLite values: every column `TEXT`, repetitions joined by U+001D, subject to the differences described above. |
| `--audit` | A UTF-8 TSV, one line per delivered value, with faithful text. |
| `--audit --compat` | The same TSV with fmptools-compatible text and names. |
| `--filemaker-digits` | Opens with `FmpNumberParsing.FileMakerDigits`; changes the typed output and the audit only where strict parsing leaves a number unconverted. No effect under `--text`. |

### Typed SQLite

Every table is created `STRICT`, so SQLite never converts a value to `REAL`. Column names have spaces replaced by `_`, as in `--text`, and a `"` in a table or column name is doubled. Two names that become equal after that, or that differ only in ASCII case, still make `CREATE TABLE` fail with exit `1`. Text holding U+0000 is stored whole.

| Column | Declared | Stored |
|---|---|---|
| Number | `ANY` | `INTEGER` when the value converts, is integral and fits a 64-bit integer. Any other converted number is `TEXT` holding the exact decimal in invariant form with its scale (`31.8750`, `0.57999999999999996`). An unconverted value is `TEXT` holding the text as stored. |
| Date | `TEXT` | `yyyy-MM-dd` |
| Timestamp | `TEXT` | `yyyy-MM-dd HH:mm:ss`, plus `.fffffff` when the time has a fraction of a second |
| Time | `TEXT` | `[-]H:mm:ss`, with hours unbounded and `.fffffff` when there is a fraction of a second |
| Text, unknown type | `TEXT` | The text as stored |
| Container | `ANY` | The reference text as stored |
| Repeating (`MaxRepetitions > 1`) | `TEXT` | The repetitions' text joined by U+001D, as in `--text` |
| No record values (`HasRecordValues` false) | as its type | Always NULL |

A blank number, date, time or timestamp is NULL. A date, time or timestamp that does not convert is stored as its text. A cell that receives more than one repetition, or a repetition above 1, holds the U+001D-joined text even in a column declared with one repetition. When a cell receives two values of the same repetition, the later one is kept, as in `--text`. Every encountered record gets a row, even one whose only delivered values are in columns without record values; records with no delivered values do not.

After the last table, the typed output adds one more table, `_fmp_globals`, with one row per stored repetition of every global field, table by table in file order:

```sql
CREATE TABLE "_fmp_globals" ("table" TEXT, "column" TEXT, "repetition" INTEGER, "value" ANY) STRICT;
```

`table` is the table name, and `column` is the column name as the typed table declares it, with spaces replaced by `_`. `value` is stored by the typed mapping above, by the global column's type; repetitions are separate rows, never joined. The table is always created, even when the file has no globals. A run that stops at a table it cannot create (exit `1`) never reaches it. If the file has a table of its own named `_fmp_globals` (in any letter case), creating it fails, and the tool prints `Error creating SQL table: ...` and exits `1`, with every FileMaker table already written. `--text` writes no `_fmp_globals`.

### Audit TSV

Every line ends with LF, and its fields are separated by tabs. Split lines on LF (0x0A) only, never with Python's `str.splitlines()`: U+0085, U+2028 and U+2029 are written raw inside `text`. In the text fields (names, locale strings, and `text`), backslash is written `\\`, tab `\t`, LF `\n`, CR `\r` and U+0000 `\0`. Every other code point from U+0001 to U+001F, and U+007F, is written `\x` and two lowercase hex digits, for example `\x1d`. Everything else is written as UTF-8. The file starts with a header block:

| Line | Fields after the kind |
|---|---|
| `T` | `faithful` or `compat` |
| `N` | `Strict` or `FileMakerDigits` |
| `K` | the locale: source (`File`, `Option`, `Default`), date order (`MonthDayYear`, `DayMonthYear`, `YearMonthDay`), decimal separator, thousands separator, date separator, time separator, AM designator, PM designator, currency symbol (untrimmed), language code |
| `D` | one per table, in `ListTables` order: table index, table name |
| `L` | one per column, after its table's `D` line: table index, column index, name, type, kind, `IsGlobal`, `IsStored`, `HasRecordValues`, `IsIndexed` (each `0` or `1`), the `AutoEnter` bits as a decimal integer, `MaxRepetitions` |

Then comes one `V` line per delivered value, table by table, in callback order. After every table's `V` lines come the `G` lines, table by table, one per value that `ReadGlobals` returns, in its order:

```
V  table_index  row  record_id  column_index  repetition  type  status  typed  text
G  table_index  (empty)  (empty)  column_index  repetition  type  status  typed  text
```

A `G` line has the same ten fields as a `V` line, with `row` and `record_id` empty, since a global belongs to no record. `type` is the `FmpColumnType` name. `status` is `C` (Converted), `X` (Extracted), `B` (Blank) or `U` (Unconverted). `typed` is a converted or extracted number as `decimal.ToString(CultureInfo.InvariantCulture)`, scale kept (`12.00`, `0.00001`), and a date, time or timestamp in the typed-SQLite forms above. For an integral number within 64 bits it equals the typed SQLite `INTEGER` numerically, not textually. It is empty for `B`, for `U`, and for text values. Values of columns without record values are written as delivered. A table with no columns has a `D` line and no `L` lines, and the audit continues past it. The walk's error code is not recorded. If the output cannot be created, the tool prints `Error opening audit file` and exits `1`. If a write fails, it prints `Error writing audit file` and exits `1`.

## Attribution

`FmpReader` started as a port of [fmptools](https://github.com/evanmiller/fmptools) by Evan Miller, at commit `2738719`, and has since diverged from it. The test fixtures under `test/fixtures/` come from the fmptools corpus and are used under the [MIT license](THIRD-PARTY-NOTICES.md), except `fmp12/digits.fmp12` and `fmp12/values.fmp12`, which were built for this project.

## License

This project is released under the [MIT License](LICENSE). Third-party notices are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
