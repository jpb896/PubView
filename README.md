# PubView

Native WinUI 3 / Windows App SDK control for viewing and editing Microsoft Publisher (`.pub`) files.

```
PubView.sln
src/PubView.Core          net8.0 library: OLE compound file, PUB block/chunk/Escher readers, document model
src/PubView.Controls      WinUI 3 + Win2D: PubViewControl
samples/PubView.Sample    unpackaged WinUI 3 demo app (open/drop .pub, zoom, paging, shape inspector)
tests/PubView.Core.Tests  xunit tests (synthetic Publisher files + optional real-file check)
docs/ROADMAP.md           status, plan, risks
```

## Usage

```csharp
var view = new PubViewControl();
view.Load(await File.ReadAllBytesAsync(path));
view.Zoom = 1.25;
view.ScrollToPage(2);
```

Read-only model access: `PubFile.Load(bytes).Document.Pages[i].Shapes` (EMU rectangles, shape kinds, text ids).

## Current limits

- Publisher 2002 and later only (Contents version byte 0x2C). 97/98/2000 files load but show a warning.
- Pages, shape rectangles, kinds and text (paragraphs; bold/italic/size/font/colour runs; alignment) are read; **fills, lines, pictures, master pages, palette colours and tables are not yet**.
- `PubFile.Save()` writes an unmodified file losslessly and throws if the model was edited.
- Not yet compiled or tested against real 2002+ files. See `docs/ROADMAP.md`.

Layout and constants follow [libmspub](https://github.com/LibreOffice/libmspub) (MPL-2.0).

## License

This project is primarily licensed under the **MIT License** — see the [LICENSE](LICENSE) file for details.

### Third-Party & MPL-2.0 Licensed Files

The Microsoft Publisher (`.pub`) binary format parsing logic in the following files is derived from the [LibreOffice/libmspub](https://github.com/LibreOffice/libmspub) project and is licensed under the **Mozilla Public License 2.0 (MPL-2.0)** (see [LICENSE-MPL-2.0](LICENSE-MPL-2.0)):

* `PubView.Core/Pub/PubBlock.cs`
* `PubView.Core/Pub/PubBlockIds.cs`
* `PubView.Core/Pub/PubChunk.cs`
* `PubView.Core/Pub/PubContentsReader.cs`
* `PubView.Core/Pub/PubEscherReader.cs`
* `PubView.Core/Pub/PubQuillReader.cs`

Because MPL-2.0 is a file-level copyleft license, you are free to use this library as a whole under the terms of the MIT License in both open-source and proprietary projects; only modifications to the specific MPL-2.0 files listed above must remain under MPL-2.0.
