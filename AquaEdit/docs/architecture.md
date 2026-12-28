# AquaEdit architecture

.NET 11, Avalonia 12 and ReactiveUI. Package versions are in `Directory.Packages.props`.

- `AquaEdit.Core`: the file engine, search and plugin interfaces. No UI dependencies.
- `AquaEdit.UI.Avalonia`: view models, views and the text control.
- `AquaEdit.UI.Avalonia.Desktop`: the executable.
- `AquaEdit.Plugins`: a place for bundled plugins; empty for now.
- `AquaEdit.Tests`: engine tests, and UI tests that run the real window without a screen.

## File engine

**`MappedFile`** reads the file through a few fixed-size memory-mapped windows (10 of 16 MB by default). Windows are aligned to their size, a read may cross several, and the least recently used one is unmapped when a new one is needed. A window that is being read stays mapped until the read ends, so any thread may read.

**`NewlineIndex`** stores the number of newlines before every 16 KB block. Finding a line is a binary search plus one short scan. The index takes about 0.05% of the file size, however many lines there are.

**`Piece`** is a node of an immutable piece tree. A document is a sequence of pieces, each pointing at bytes in the file or in **`AppendBuffer`**, which holds everything typed. Every node knows the total bytes and newlines below it, so edits and line lookups take logarithmic time. Editing creates a few new nodes and shares the rest.

**`TextSnapshot`** is one version of a document. Because it never changes, search and save can read it in the background.

**`TextBuffer`** is the document: the current snapshot, undo history and saving. All offsets are in bytes and exclude a byte order mark.

### Saving

The snapshot is written to a temporary file in the same folder and flushed. The original is then unmapped (Windows cannot replace a mapped file), replaced and mapped again. If replacing fails, the original is mapped again and nothing is lost. A new temporary file is readable only by its owner until it has the original's permissions. On Linux and macOS it also gets the original's owner. If that is not allowed, or the folder is not writable, the finished temporary file is copied over the original instead; the document uses the temporary file meanwhile, and it is kept if the copy fails. If another program has the file locked at that moment, reads fail until it lets go and then work again. The document is locked meanwhile.

Undo steps that refer to deleted parts of the old file are copied to memory first, up to 64 MB; older steps are dropped.

### Limits

- Only the first 256 KB of a line are decoded for display and editing.
- A regular expression matches within one line. In a line above 16 MB it cannot match across 16 MB parts.
- Replace All is undone as one edit over the whole document. Because of the 64 MB limit above, saving after it drops the undo history of files larger than about 32 MB.
- Find reads the whole document before it shows the first match, and looks up 100,000 matches at a time. Find Next, Find Previous and Replace fetch more from where they are, which can mean another pass through the file.
- On Linux and macOS, if another program shortens a file while it is open, reading the missing part can end the process. This comes with memory mapping.

## Text control

`TextView` draws only the visible lines and handles keyboard, mouse and input methods. `EditorViewModel` holds the caret, selection, scroll position and all editing commands. AvaloniaEdit was not used because it keeps the whole document in memory.

Text made of ordinary characters is placed on a grid of equal cells, so only the visible part of a line is laid out. Short lines with other scripts or emoji get a full text layout.

View models reach dialogs, file pickers and the clipboard through `IShell`, which `WindowShell` implements.

## Plugins

Assemblies in the `Plugins` folder next to the executable are loaded at startup. A plugin implements `IEditorPlugin` and receives the `TextBuffer` of each opened document.
