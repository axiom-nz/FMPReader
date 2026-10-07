# FmpReader

A .NET library and command-line tool for reading FileMaker Pro database files directly. No FileMaker Pro, no ODBC driver, no running host.

`FmpReader` opens an `.fp7` or `.fmp12` file, walks its internal structure, and exposes the database shape and contents through a small, strongly typed API:

- **List tables**: `FmpFile.ListTables()` returns every table in index order.
- **List columns**: `FmpFile.ListColumns(table, out error)` returns the table's columns, including names decoded from SCSU text.
- **Read values**: `FmpFile.ReadValues(table, handler)` streams every stored repetition of every cell in file order as an `FmpValue`: the text as the file holds it and, when it converts in the file's locale, an exact `decimal`, a `DateTime` or a `TimeSpan`.

It is a port of the [fmptools](https://github.com/evanmiller/fmptools) C library by Evan Miller, extended with typed values (see [Attribution](#attribution)).

### Current limitations

- **Whole file in memory.** The whole file is loaded at open time, so very large files need proportional RAM. Streaming via the block chain is planned.
- **No globals or container data yet.** Global field values and container blobs are not read; a container cell is delivered as its reference text.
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
        var columns = file.ListColumns(table, out var columnError);
        foreach (var column in columns)
        {
            // A global, unstored calculation or summary can still hold a stale record value; skip it by this flag.
            string note = column.HasRecordValues ? "" : " (no record values)";
            Console.WriteLine($"  {column.Name}: {column.Type} {column.Kind} x{column.MaxRepetitions}{note}");
        }

        var valueError = file.ReadValues(table, (row, recordId, column, repetition, value) =>
        {
            if (!column.HasRecordValues)
                return FmpHandlerStatus.Ok;
            if (value.Status == FmpValueStatus.Unconverted)
                Console.Error.WriteLine($"  row {row} (record {recordId}) {column.Name}[{repetition}]: kept as text");

            object? cell = value.ToObject();
            Console.WriteLine($"  row {row} (record {recordId}) {column.Name}[{repetition}] = {cell}");

            decimal? price = value.Number;
            DateTime? when = value.Get<DateTime>();
            if (price != null || when != null)
                Console.WriteLine($"    typed: {price} {when}");
            return FmpHandlerStatus.Ok;
        });
        if (valueError != FmpError.Ok)
            Console.Error.WriteLine($"  value walk ended early: {valueError}");
    }
}
```

The value handler is called once per stored repetition, in file order. `row` counts records from 1 in file order, and `recordId` is the record's own key in the file, which stays the same when other records are deleted. `repetition` is 1 for a field that does not repeat. Empty cells and empty repetitions are not delivered, so reconstruct a grid by placing each value at `(row, column.Index, repetition)`:

```csharp
using System.Collections.Generic;

var cells = new Dictionary<(int Row, int Column, int Repetition), object?>();
var error = file.ReadValues(table, (row, recordId, column, repetition, value) =>
{
    cells[(row, column.Index, repetition)] = value.ToObject();
    return FmpHandlerStatus.Ok;
});
```

`value.Text` is always the value as stored. `value.Status` says how it was read: `Converted` when the text parses as the column's type in the file's locale (every value of a text column is `Converted`), `Blank` for an empty or whitespace-only value of another type, `Unconverted` when it does not parse, and `Extracted` for a number read by FileMaker-style digit extraction, which `FmpOpenOptions.NumberParsing = FmpNumberParsing.FileMakerDigits` turns on. `ToObject()` returns the boxed `decimal`, `DateTime` or `TimeSpan` for a converted value, the text for a text column or an unconverted value, and `null` for a blank one. `Get<T>()` reads the typed value without boxing.

### API at a glance

| Member | Behavior |
|---|---|
| `FmpFile.Open(string path, FmpOpenOptions? options)` | Opens and loads a file and reads its locale. Throws `FmpException` on failure. |
| `FmpFile.Open(Stream, string? fileName, FmpOpenOptions? options)` | Same, from a seekable stream the caller owns. |
| `file.Locale`, `file.LocaleSource`, `file.NumberParsing` | The locale values are typed in, where it came from, and the number mode. |
| `file.ListTables()` | Throws `FmpException` if the walk fails. |
| `file.ListColumns(table, out FmpError error)` | Never throws for a walk error; returns the partial list and sets `error`. |
| `file.ReadValues(table, handler)` | Returns the walk's `FmpError`, along with the values delivered so far. Delivers every stored record value, including stale values of columns whose `HasRecordValues` is false; callers should skip those columns. |
| `FmpValueHandler(row, recordId, column, repetition, value)` | Called once per stored repetition. Return `FmpHandlerStatus.Ok` to continue or `Abort` to stop. |
| `FmpValue` | `Type`, `Status`, `Text`, `Number`, `DateTime`, `Time`, `Get<T>()`, `ToObject()`; `ToString()` is `Text`. Accessors return `null` instead of throwing. |
| `file.Diagnostics` | Optional `TextWriter` for parser warnings; defaults to null writer. |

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

### Audit TSV

Every line ends with LF, and its fields are separated by tabs. Split lines on LF (0x0A) only, never with Python's `str.splitlines()`: U+0085, U+2028 and U+2029 are written raw inside `text`. In the text fields (names, locale strings, and `text`), backslash is written `\\`, tab `\t`, LF `\n`, CR `\r` and U+0000 `\0`. Every other code point from U+0001 to U+001F, and U+007F, is written `\x` and two lowercase hex digits, for example `\x1d`. Everything else is written as UTF-8. The file starts with a header block:

| Line | Fields after the kind |
|---|---|
| `T` | `faithful` or `compat` |
| `N` | `Strict` or `FileMakerDigits` |
| `K` | the locale: source (`File`, `Option`, `Default`), date order (`MonthDayYear`, `DayMonthYear`, `YearMonthDay`), decimal separator, thousands separator, date separator, time separator, AM designator, PM designator, currency symbol (all four untrimmed), language code |
| `D` | one per table, in `ListTables` order: table index, table name |
| `L` | one per column, after its table's `D` line: table index, column index, name, type, kind, `IsGlobal`, `IsStored`, `HasRecordValues`, `IsIndexed` (each `0` or `1`), the `AutoEnter` bits as a decimal integer, `MaxRepetitions` |

Then comes one `V` line per delivered value, table by table, in callback order:

```
V  table_index  row  record_id  column_index  repetition  type  status  typed  text
```

`type` is the `FmpColumnType` name. `status` is `C` (Converted), `X` (Extracted), `B` (Blank) or `U` (Unconverted). `typed` is a converted or extracted number as `decimal.ToString(CultureInfo.InvariantCulture)`, scale kept (`12.00`, `0.00001`), and a date, time or timestamp in the typed-SQLite forms above. For an integral number within 64 bits it equals the typed SQLite `INTEGER` numerically, not textually. It is empty for `B`, for `U`, and for text values. Values of columns without record values are written as delivered. A table with no columns has a `D` line and no `L` lines, and the audit continues past it. The walk's error code is not recorded. If the output cannot be created, the tool prints `Error opening audit file` and exits `1`. If a write fails, it prints `Error writing audit file` and exits `1`.

## Attribution

`FmpReader` is a port of [fmptools](https://github.com/evanmiller/fmptools) by Evan Miller, pinned at commit `2738719`. Each source file carries a provenance line naming the C file it came from. The test fixtures under `test/fixtures/` come from the fmptools corpus and are used under the [MIT license](THIRD-PARTY-NOTICES.md).

## License

This project is released under the [MIT License](LICENSE). Third-party notices are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
