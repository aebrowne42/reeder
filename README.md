# Reeder

A universal file viewer for Windows. Drop any file on it and Reeder works out what it is from its contents, not its extension, then shows you what's inside.

Reeder never modifies the files you open.

## What it opens

| Type | Formats |
|---|---|
| Databases | SQLite, Windows ESE (`.edb` and many `.dat` files) |
| Windows internals | Registry hives, event logs (`.evtx`), traces (`.etl`), shortcuts, jump lists, installers (`.msi`), cabinets |
| Documents | PDF, Word, Excel, PowerPoint, OpenDocument, EPUB, Outlook `.msg` |
| Archives | zip, 7z, rar, tar, gz, bz2, xz, zst. Items inside can be opened too |
| Media | Images, audio, video and fonts, using the codecs Windows has installed |
| Programs and data | EXE/DLL details, certificates, JSON, JSON Lines, XML, CSV, text |

Anything else gets a readable-text view, a hex view, and a check for known files embedded inside.

Not decoded: encrypted or password-protected content, the page text of old `.doc` and `.ppt` files, Outlook `.pst`, Access databases, and disk images.

## Requirements

- Windows 10 version 2004 or later, or Windows 11, 64-bit (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) to build

Check the SDK with `dotnet --version`; it should print a version starting with `10.`. Other libraries are downloaded from NuGet during the build, so you need an internet connection the first time.

## Build and run

Download or clone this repository, open PowerShell in its folder (the one containing this README), and run:

```powershell
dotnet publish src/Reeder -c Release -r win-x64 --self-contained false -o dist
.\dist\Reeder.exe
```

Keep the whole `dist` folder together; `Reeder.exe` needs the files beside it.

To make a copy for a PC that doesn't have .NET installed, use `--self-contained true` and a different output folder. The result is larger but needs nothing else:

```powershell
dotnet publish src/Reeder -c Release -r win-x64 --self-contained true -o dist-standalone
```

## Using it

- Drop a file or folder on the window, paste a path and press Enter, or run `Reeder.exe "C:\path\to\file"`.
- Click any table value to see it in full and decoded. Dates stored as numbers are recognised.
- **Options > Right-click menu and Start menu entry** adds "Open with Reeder" for your account. Choose it again to remove it. On Windows 11 the entry is under "Show more options". If you move the `dist` folder, remove the entry and add it again.
- Some system files are restricted or locked by a running program. Reeder says so and offers to restart as administrator. This part is not covered by the automated tests.

To write what Reeder sees to a text file without opening a window:

```powershell
.\dist\Reeder.exe --dump "C:\path\to\file" "C:\path\to\output.txt"
```

## Privacy

Reeder has no telemetry and doesn't upload your files. It puts temporary copies of some files, such as databases and items opened from archives, in `%TEMP%\Reeder`. They are deleted when it closes, or the next time it needs that folder if it crashed.

Exports and `--dump` output contain the contents of the file you opened, so check them before sharing, for example in a bug report.

## Development

- `src/Reeder/Core`: file access, format detection, value decoding
- `src/Reeder/Readers`: one reader per family of formats
- `src/Reeder/Ui`: the window and viewers
- `tests/Reeder.Tests`: automated tests

To add a format, put its signature in `Core/Detector.cs`, write a reader in `Readers`, and connect the two in `Core/Analyzer.cs`.

Run the tests with:

```powershell
dotnet test tests/Reeder.Tests
```

The tests were written on Windows 11. They use the `tar.exe` that comes with Windows, and older versions of it may lack 7z or zstd support.

## License

Reeder is released under the [MIT License](LICENSE).

The libraries it downloads from NuGet keep their own licenses: AvalonEdit, ExcelDataReader, Microsoft.Data.Sqlite, ManagedEsent and SharpCompress are MIT, PdfPig is Apache 2.0, and OpenMcdf is MPL 2.0. If you share a built copy of Reeder, include their license notices with it.
