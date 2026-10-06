# FmpReader

A .NET library and command-line tool for reading FileMaker Pro database files directly. No FileMaker Pro, no ODBC driver, no running host.

`FmpReader` opens an `.fp7` or `.fmp12` file, walks its internal structure, and exposes the database shape and contents through a small, strongly typed API:

- **List tables**: `FmpFile.ListTables()` returns every table in index order.
- **List columns**: `FmpFile.ListColumns(table, out error)` returns the table's columns, including names decoded from SCSU text.
- **Read values**: `FmpFile.ReadValues(table, handler)` streams every cell in file order as UTF-8 text, including repeating fields.

It is a phase-1, structure-preserving port of the [fmptools](https://github.com/evanmiller/fmptools) C library by Evan Miller (see [Attribution](#attribution)).

### Current limitations

- **Whole file in memory.** Phase 1 loads every sector at open time, so very large files need proportional RAM. Streaming via the block chain is planned.
- **Strings only.** Values are delivered as UTF-8 `string`. Typed values (date, number, container) are a later phase.
- **fp7 and fmp12 only.** fp3/fp5, encrypted files, and unknown formats are rejected with `FmpException` (`UnsupportedFormat`, `EncryptedFile`, or `BadMagicNumber`).
- **Column type/collation** are not populated for fp7/fmp12 (the format does not expose them through this path).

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

using (var file = FmpFile.Open("Example.fmp12"))
{
    foreach (var table in file.ListTables())
    {
        Console.WriteLine($"Table {table.Index}: {table.Name}");

        var columns = file.ListColumns(table, out var columnError);
        if (columnError != FmpError.Ok)
            Console.Error.WriteLine($"  column walk ended early: {columnError}");

        var valueError = file.ReadValues(table, (row, column, value) =>
        {
            Console.WriteLine($"  row {row} / {column.Name} = {value}");
            return FmpHandlerStatus.Ok;
        });

        if (valueError != FmpError.Ok)
            Console.Error.WriteLine($"  value walk ended early: {valueError}");
    }
}
```

The value handler is called once per non-empty cell. Because empty cells are simply not delivered, reconstruct a grid by placing each value at `(row, column.Index)`:

```csharp
using System.Collections.Generic;

var rows = new Dictionary<(int Row, int Column), string>();
var error = file.ReadValues(table, (row, column, value) =>
{
    rows[(row, column.Index)] = value;
    return FmpHandlerStatus.Ok;
});
```

### API at a glance

| Member | Behavior |
|---|---|
| `FmpFile.Open(string path)` | Opens and loads a file. Throws `FmpException` on failure. |
| `FmpFile.Open(Stream, string? fileName)` | Same, from a seekable stream the caller owns. |
| `file.ListTables()` | Throws `FmpException` if the walk fails. |
| `file.ListColumns(table, out FmpError error)` | Never throws for a walk error; returns the partial list and sets `error`. |
| `file.ReadValues(table, handler)` | Returns the walk's `FmpError`, along with the values delivered so far. |
| `FmpValueHandler` | Return `FmpHandlerStatus.Ok` to continue or `Abort` to stop. |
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
