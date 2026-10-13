# FmpReader

A .NET library and command-line tool for reading FileMaker Pro database files directly. No FileMaker Pro, no ODBC driver, no running host.

`FmpReader` opens an `.fp7` or `.fmp12` file, walks its internal structure, and exposes the database shape and contents through a small, strongly typed API:

- **List tables**: `FmpFile.ListTables()` returns every table in index order.
- **List columns**: `FmpFile.ListColumns(table)` returns the table's columns, including names decoded from SCSU text.
- **Read values**: `FmpFile.ReadValues(table, handler)` streams every stored repetition of every cell in file order as an `FmpCell` holding an `FmpValue`: the text as the file holds it and, when it converts in the file's locale, an exact `decimal`, a `DateTime` or a `TimeSpan`. `FmpFile.EnumerateValues(table)` yields the same cells lazily as an `IEnumerable<FmpCell>`.
- **Read globals**: `FmpFile.ReadGlobals(table)` returns the stored value of every global field of the table, typed the same way.

Errors are reported one way: `Open`, `ListTables`, `ListColumns` and `ReadGlobals` throw `FmpException`, whose `Code` is the `FmpError`. `TryListColumns` and `TryReadGlobals` return the `FmpError` instead, with whatever was read before the error. `ReadValues` returns the `FmpError` after delivering the values it read, and `EnumerateValues` throws `FmpException` after yielding them. A block's parse error is reported once per `FmpFile`: a later walk over the same block returns what parsed, with `Ok`. `EnumerateValues` is the exception: it reports the error on every enumeration, and an enumeration counts as that one report for the other members, so a later `ReadValues` over that block returns `Ok`.

It started as a port of the [fmptools](https://github.com/evanmiller/fmptools) C library by Evan Miller and has since diverged from it, adding typed values among other changes; the CLI's `--text` mode still reproduces fmptools output (see [Attribution](#attribution)).

### Current limitations

- **The first listing of tables walks the whole file.** The reader streams the block chain from the file: the first listing of tables walks the whole chain and records which leaves belong to which table, and later reads of one table visit only its leaves. Memory is a few tens of bytes per block of the file.
- **No container data yet.** Container blobs are not read; a container cell or global is delivered as its reference text.
- **fp7 and fmp12 only.** fp3/fp5, encrypted files, and unknown formats are rejected with `FmpException` (`UnsupportedFormat`, `EncryptedFile`, or `BadMagicNumber`).

## Build

```sh
dotnet build FmpReader.sln
dotnet test
```

The solution builds with `TreatWarningsAsErrors=true`.

## Library: reading a file

```csharp
using System;
using FmpReader;

var options = new FmpOpenOptions { Diagnostics = Console.Error };
using (var file = FmpFile.Open("Example.fmp12", options))
{
    Console.WriteLine($"Locale {file.Locale.DateOrder}, decimal '{file.Locale.DecimalSeparator}' ({file.LocaleSource})");

    foreach (var table in file.ListTables())
    {
        // TryListColumns keeps the columns read before a walk error; ListColumns would throw instead.
        var columnError = file.TryListColumns(table, out var columns);
        if (columnError != FmpError.Ok)
            Console.Error.WriteLine($"  column walk ended early: {columnError}");
        foreach (var column in columns)
        {
            // A global, unstored calculation or summary can still hold a stale record value; skip it by this flag.
            string note = column.HasRecordValues ? "" : " (no record values)";
            Console.WriteLine($"  {column.Name}: {column.Type} {column.Kind} x{column.MaxRepetitions}{note}");
        }

        file.TryReadGlobals(table, out var globals);
        foreach (var global in globals)
            Console.WriteLine($"  global {global.Column.Name}[{global.Repetition}] = {global.Value.Text}");

        var valueError = file.ReadValues(table, cell =>
        {
            if (!cell.Column.HasRecordValues)
                return true;
            if (cell.Value.Status == FmpValueStatus.Unconverted)
                Console.Error.WriteLine($"  row {cell.Row} (record {cell.RecordId}) {cell.Column.Name}[{cell.Repetition}]: kept as text");

            object? typed = cell.Value.ToObject();
            Console.WriteLine($"  row {cell.Row} (record {cell.RecordId}) {cell.Column.Name}[{cell.Repetition}] = {typed}");

            decimal? price = cell.Value.Number;
            DateTime? when = cell.Value.Get<DateTime>();
            if (price != null || when != null)
                Console.WriteLine($"    typed: {price} {when}");
            return true;
        });
        if (valueError != FmpError.Ok)
            Console.Error.WriteLine($"  value walk ended early: {valueError}");
    }
}
```

The value handler is called once per stored repetition, in file order, with an `FmpCell`. Return `true` to continue and `false` to stop the walk, which then returns `UserAborted` (or the parse code, if the stop fell inside a block that failed to parse). `cell.Row` counts records from 1 in file order, and `cell.RecordId` is FileMaker's record id, which stays the same when other records are deleted. A record that holds no stored values is not delivered, so it takes no `Row`. `cell.Repetition` is 1 for a field that does not repeat. Empty cells and empty repetitions are not delivered, so reconstruct a grid by placing each value at `(Row, Column.Index, Repetition)`:

```csharp
using System.Collections.Generic;

var cells = new Dictionary<(int Row, int Column, int Repetition), object?>();
var error = file.ReadValues(table, cell =>
{
    cells[(cell.Row, cell.Column.Index, cell.Repetition)] = cell.Value.ToObject();
    return true;
});
```

`EnumerateValues` yields the same cells in the same order, lazily; each `foreach` starts a fresh walk, and breaking out of the loop stops it with no exception. After a walk error it throws `FmpException` once the cells read so far are yielded, on every enumeration; use `ReadValues` when you need the code without an exception:

```csharp
foreach (var cell in file.EnumerateValues(table))
    cells[(cell.Row, cell.Column.Index, cell.Repetition)] = cell.Value.ToObject();
```

`cell.Value.Text` is always the value as stored. `cell.Value.Status` says how it was read: `Converted` when the text parses as the column's type in the file's locale (every value of a text column is `Converted`), `Blank` for an empty or whitespace-only value of another type, `Unconverted` when it does not parse, and `Extracted` for a number read by FileMaker-style digit extraction, which `FmpOpenOptions.NumberParsing = FmpNumberParsing.FileMakerDigits` turns on. `ToObject()` returns the boxed `decimal`, `DateTime` or `TimeSpan` for a converted value, the text for a text column or an unconverted value, and `null` for a blank one. `Get<T>()` reads the typed value without boxing.

Global fields hold one value per file, not one per record, so `ReadValues` does not deliver them. `ReadGlobals` returns them as a list of `FmpGlobalValue`, each with its `Column`, `Repetition` and `Value`, in file order and typed like a record value. A global that was never set in the saved file is absent from the list. Each call builds its own `FmpColumn` objects, so a column from `ReadGlobals` or `ReadValues` is a different object from the one `ListColumns` returned; match columns by `Index`.

### API at a glance

| Member | Behavior |
|---|---|
| `FmpFile.Open(string path, FmpOpenOptions? options)` | Opens a file and reads its locale. Throws `FmpException` on failure. |
| `FmpFile.Open(Stream, string? fileName, FmpOpenOptions? options)` | Same, from a seekable stream. |
| `file.Locale`, `file.LocaleSource`, `file.NumberParsing` | The locale values are typed in, where it came from, and the number mode. |
| `file.ListTables()` | Throws `FmpException` if the walk fails. |
| `file.ListColumns(table)` | Throws `FmpException` if the walk fails. |
| `file.TryListColumns(table, out IReadOnlyList<FmpColumn> columns)` | Never throws for a walk error; returns the walk's `FmpError` and sets `columns` to the columns read so far. |
| `file.ReadValues(table, handler)` | Returns the walk's `FmpError`, along with the values delivered so far. Delivers every stored record value, including stale values of columns whose `HasRecordValues` is false; callers should skip those columns. |
| `file.EnumerateValues(table)` | Lazily yields the cells `ReadValues` delivers; stop by breaking out of the loop. On a walk error throws `FmpException` after the cells read so far, on every enumeration. Use `ReadValues` for the code without an exception. |
| `file.ReadGlobals(table)` | Throws `FmpException` if the walk fails. Only columns with `IsGlobal` are listed. |
| `file.TryReadGlobals(table, out IReadOnlyList<FmpGlobalValue> globals)` | Never throws for a walk error; returns the walk's `FmpError` and sets `globals` to the global values read so far. |
| `FmpGlobalValue` | `Column`, `Repetition` (1-based) and `Value`, an `FmpValue`. |
| `FmpValueHandler(FmpCell cell)` | Called once per stored repetition. Return `true` to continue or `false` to stop. |
| `FmpCell` | `Row`, `RecordId`, `Column`, `Repetition` (1-based) and `Value`, an `FmpValue`. |
| `FmpValue` | `Type`, `Status`, `Text`, `Number`, `DateTime`, `Time`, `Get<T>()`, `ToObject()`; `ToString()` is `Text`. Accessors return `null` instead of throwing. |
| `FmpException` | `Code`, the `FmpError`; the message is `FileMaker file error: {Code}`. |
| `FmpOpenOptions` | `DefaultLocale`, `Diagnostics`, `NumberParsing`, and `FmptoolsCompatibleText`, which makes names and values decode as fmptools does (set by the CLI for `--text` and for `--audit --compat`); all read once by `Open`. |
| `file.Diagnostics` | The `TextWriter` for parser warnings that `Open` took from `FmpOpenOptions.Diagnostics`; the null writer when none was given. |

The `FmpFile` keeps its stream open until `Dispose` and disposes it then, in both `Open` overloads, so always dispose the `FmpFile` and do not use or close a stream you passed to `Open(Stream)`. That stream must be seekable; copy a non-seekable source to a temp file and open that path. An `FmpFile` is not thread-safe, so open one per concurrent reader.

## CLI: FileMaker to SQLite

```
Usage: FmpReader.Cli [--text | --audit [--compat]] [--filemaker-digits] [input file] [output file]
```

```sh
dotnet run --project src/FmpReader.Cli -- Example.fmp12 Example.sqlite
```

The flags may come in any order, before or after the two paths, and each may appear once. An unknown flag, a repeated flag, `--text` with `--audit`, `--compat` without `--audit`, or anything other than two paths prints the usage line to stdout and exits `1`. Progress (`CREATE TABLE "..."`) goes to stderr, and the exit code is `0` on success. If a table cannot be created, for example a table with no columns, the tool exits `1` and leaves the tables it already wrote in the output database.

| Mode | Output |
|---|---|
| default | Typed SQLite, described below. Text, table names and column names are faithful. |
| `--text` | The fmptools `fmp2sqlite` database, byte for byte: every column `TEXT`, every value the fmptools-compatible string, with repetitions joined by U+001D. This is the mode the parity judge runs. |
| `--audit` | A UTF-8 TSV with one line per delivered value, described below, with faithful text. |
| `--audit --compat` | The same TSV with fmptools-compatible text and names. |
| `--filemaker-digits` | Opens the file with `FmpNumberParsing.FileMakerDigits`. It changes the typed output and the audit only for number values that strict parsing leaves unconverted. Under `--text` it is accepted and has no effect. |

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

A blank value (empty or whitespace only, in a non-text column) is NULL. A date, time or timestamp that does not convert is stored as its text. A cell that receives more than one repetition, or a repetition above 1, holds the U+001D-joined text exactly as `--text` writes it, even in a column declared with one repetition. When a cell receives two values of the same repetition, the later one is kept, as in `--text`. Every record still gets a row, even one whose only values are in columns without record values.

After the last table, the typed output adds one more table, `_fmp_globals`, with one row per stored repetition of every global field, table by table in file order:

```sql
CREATE TABLE "_fmp_globals" ("table" TEXT, "column" TEXT, "repetition" INTEGER, "value" ANY) STRICT;
```

`table` is the table name, and `column` is the column name as the typed table declares it, with spaces replaced by `_`. `value` is stored by the typed mapping above, by the global column's type: an integral number as `INTEGER`, any other converted number as its exact decimal text, a date, time or timestamp in its invariant form, a blank value as NULL, and an unconverted value, container or text as the text as stored. Repetitions are separate rows, never joined. The table is always created, even when the file has no globals. A run that stops at a table it cannot create (exit `1`) never reaches it. If the file has a table of its own named `_fmp_globals` (in any letter case), creating it fails, and the tool prints `Error creating SQL table: ...` and exits `1`, with every FileMaker table already written. `--text` writes no `_fmp_globals`.

### Audit TSV

Every line ends with LF, and its fields are separated by tabs. Split lines on LF (0x0A) only, never with Python's `str.splitlines()`: U+0085, U+2028 and U+2029 are written raw inside `text`. In the text fields (names, locale strings, and `text`), backslash is written `\\`, tab `\t`, LF `\n`, CR `\r` and U+0000 `\0`. Every other code point from U+0001 to U+001F, and U+007F, is written `\x` and two lowercase hex digits, for example `\x1d`. Everything else is written as UTF-8. The file starts with a header block:

| Line | Fields after the kind |
|---|---|
| `T` | `faithful` or `compat` |
| `N` | `Strict` or `FileMakerDigits` |
| `K` | the locale: source (`File`, `Option`, `Default`), date order (`MonthDayYear`, `DayMonthYear`, `YearMonthDay`), decimal separator, thousands separator, date separator, time separator, AM designator, PM designator, currency symbol (all four untrimmed), language code |
| `D` | one per table, in `ListTables` order: table index, table name |
| `L` | one per column, after its table's `D` line: table index, column index, name, type, kind, `IsGlobal`, `IsStored`, `HasRecordValues`, `IsIndexed` (each `0` or `1`), the `AutoEnter` bits as a decimal integer, `MaxRepetitions` |

Then comes one `V` line per delivered value, table by table, in callback order. After every table's `V` lines come the `G` lines, table by table, one per value that `ReadGlobals` returns, in its order:

```
V  table_index  row  record_id  column_index  repetition  type  status  typed  text
G  table_index  (empty)  (empty)  column_index  repetition  type  status  typed  text
```

A `G` line has the same ten fields as a `V` line, with `row` and `record_id` empty, since a global belongs to no record.

`type` is the `FmpColumnType` name. `status` is `C` (Converted), `X` (Extracted), `B` (Blank) or `U` (Unconverted). `typed` is a converted or extracted number as `decimal.ToString(CultureInfo.InvariantCulture)`, scale kept (`12.00`, `0.00001`), and a date, time or timestamp in the typed-SQLite forms above. For an integral number within 64 bits it equals the typed SQLite `INTEGER` numerically, not textually. It is empty for `B`, for `U`, and for text values. Values of columns without record values are written as delivered. A table with no columns has a `D` line and no `L` lines, and the audit continues past it. The walk's error code is not recorded. If the output cannot be created, the tool prints `Error opening audit file` and exits `1`. If a write fails, it prints `Error writing audit file` and exits `1`.

## Attribution

`FmpReader` started as a port of [fmptools](https://github.com/evanmiller/fmptools) by Evan Miller, at commit `2738719`, and has since diverged from it. The test fixtures under `test/fixtures/` come from the fmptools corpus and are used under the [MIT license](THIRD-PARTY-NOTICES.md), except `fmp12/digits.fmp12` and `fmp12/values.fmp12`, which were built for this project.

## License

This project is released under the [MIT License](LICENSE). Third-party notices are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
