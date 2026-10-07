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

`FmpReader.Cli` writes one SQLite table per FileMaker table, every column as `TEXT`, values as strings, in file order.

```sh
dotnet run --project src/FmpReader.Cli -- Example.fmp12 Example.sqlite
```

Progress (`CREATE TABLE "..."`) goes to stderr; the exit code is `0` on success. If a single table cannot be created, the tool exits `1` and leaves the tables it already wrote in the output database.

## Attribution

`FmpReader` is a port of [fmptools](https://github.com/evanmiller/fmptools) by Evan Miller, pinned at commit `2738719`. Each source file carries a provenance line naming the C file it came from. The test fixtures under `test/fixtures/` come from the fmptools corpus and are used under the [MIT license](THIRD-PARTY-NOTICES.md).

## License

This project is released under the [MIT License](LICENSE). Third-party notices are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
