# AquaEdit

AquaEdit is a text editor for very large files. It maps files into memory a piece at a time instead of loading them, so a file can be much larger than the computer's memory. It is built with Avalonia for Windows, Linux and macOS.

## Features

- Opens files of many gigabytes, with quick scrolling and Go to Line
- Editing with undo and redo; nothing touches the file until you save
- Saves to a temporary file first, so a failed save leaves the original as it was
- Keeps the file's encoding and line endings (UTF-8, UTF-16 and ISO-8859-1)
- Find and replace, with regular expressions
- Tabs, light and dark themes, optional auto-save
- Plugins

## Good to know

- Opening a file reads it once from start to end to find the lines, so the time depends on the disk.
- Saving writes a complete new copy, so it needs free disk space equal to the size of the file.
- Lines longer than 256 KB are shown only up to that point. The rest is kept when you save.
- A single copy is limited to 64 MB of text.

## Build and run

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download).

```
cd AquaEdit
dotnet run --project AquaEdit.UI.Avalonia.Desktop
dotnet run --project AquaEdit.Tests
```

To open files at startup, add their paths after `--`.

See [docs/architecture.md](AquaEdit/docs/architecture.md) for how it works.

## License

AquaEdit is distributed under the [MIT License](LICENSE).
