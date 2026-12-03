# PubView

Native WinUI 3 / Windows App SDK control for viewing and editing Microsoft Publisher (`.pub`) files.

```
PubView.sln
src/PubView.Core        net8.0 library: OLE compound file, PUB block reader, document model (no UI deps)
src/PubView.Controls    WinUI 3 + Win2D: PubViewControl
tests/PubView.Core.Tests  xunit tests for the compound-file layer and PubFile round trip
docs/ROADMAP.md         what is done, what is blocked, and the plan for the writer
```

## Usage

```csharp
var view = new PubViewControl();
view.Load(await File.ReadAllBytesAsync(path));
view.Zoom = 1.25;
view.ScrollToPage(2);
```

## First steps after unzipping

1. `dotnet test tests/PubView.Core.Tests` (the scaffold was written without a compiler available, so expect to fix small build errors).
2. Open `PubView.sln` in Visual Studio (x64) to build the control project.
3. Fill in `PubBlockIds` (see `docs/ROADMAP.md`); use `PubInspector.DumpContents` on a real file.

## Current limits

- Pages and shapes are not populated yet (blocked on `PubBlockIds`).
- `PubFile.Save()` writes an unmodified file losslessly and throws if the model was edited.
