# PubView roadmap

Goal: a native WinUI 3 / Windows App SDK control that views and edits Microsoft Publisher (.pub) files with
full round-trip editing. No third-party file libraries.

Primary reference: [LibreOffice/libmspub](https://github.com/LibreOffice/libmspub) (MPL-2.0), read-only. Block
layout, IDs, chunk types and Escher handling below were taken from its source, not guessed. Microsoft's
[MS-PUB] spec should be used to cross-check anything libmspub treats as "unknown".

## Where things stand

| Layer | Status |
|---|---|
| OLE compound file reader/writer (`Cfb/`) | Written. The algorithm was checked in a Python port: round trip of mixed small/large/nested streams, 40 siblings, a 9 MB file needing DIFAT, and a real .pub file. The C# itself has **not been compiled or run**. |
| Block reader (`PubBlock.cs`) | Matches libmspub: id, type, size implied by type; variable-length length **includes its own 4 bytes**. |
| Block IDs (`PubBlockIds.cs`) | Filled from libmspub `MSPUBBlockID.h`. IDs are context dependent. |
| Chunk directory, DOCUMENT, PAGE, SHAPE (`PubContentsReader.cs`) | Written for Publisher 2002+ files (Contents version byte 0x2C). Sequence number = 0-based position in the trailer directory. |
| Escher geometry (`PubEscherReader.cs`) | Shape ids, client/child anchors, group coordinate scaling, 90-degree rotation swap, picture index. |
| Quill text (`PubQuillReader.cs`) | Written: chunk list, STRS/SYID, TEXT, FDPC/FDPP, STSH defaults, FONT, PL colours; stories attach to shapes by `TextId`. Checked only against a synthetic stream. Not done: underline, spacing/indents, lists, tabs, tables (TCD), palette colours, text-frame insets/autofit. |
| Pictures (EscherDelayStm BLIPs) | Not started. |
| Fills, lines, fonts, colours | Not started. |
| Legacy format (version byte 0x22: Publisher 97/98/2000) | Detected, not parsed. Different structure (libmspub: `MSPUBParser2k/97`). |
| Win2D control | Draws page, shape outlines, pictures as placeholders, in-place text editor overlay. Untested. |
| Writer | Lossless container round trip only. `Save()` **throws** if the model was edited. |

## Testing status

- `PubView.Core.Tests` includes a synthetic Publisher-2002+ file builder that exercises the directory, page,
  shape, Escher anchor and group scaling code. It was written from libmspub's layout, so it checks internal
  consistency, **not** compatibility with real files.
- **No real 2002+ file was available** (the only sample in the libmspub repo, `fdo59355-1.pub`, is version
  0x22). First real-world step: run the tests with `PUBVIEW_SAMPLE_DIR` pointing at a folder of real .pub files,
  then `PubInspector.DumpContents` on one and compare its directory with what `Chunks` reports.

## Next, in order

1. Compile; fix build errors; run tests.
2. Real 2002+ files: confirm page size, page count and shape rectangles against Publisher.
3. Verify the Quill reader on real files (FDPC/FDPP end offsets are assumed to be absolute stream offsets, as libmspub does).
4. Render text with fonts and colours; then fills/lines from FOPT; then pictures from EscherDelayStm.
5. Master pages (`AppliedMasterSeqNum`) and page background shape.
6. Legacy 0x22 reader if you need Publisher 97-2000 files.

## Writing (the hard part)

Principle: **patch, don't regenerate.** Keep every stream byte-identical unless an edit touches it.

- Text edit: rewrite TEXT, then fix STRS run lengths, FDPC/FDPP offsets and trailing counts, keeping the Quill
  chunk references consistent.
- Move/resize: patch the 4 anchor values in place in EscherStm (same size, no offset shifts). For shapes inside
  a group, convert back through the group's coordinate system.
- Add/remove objects: new SHAPE chunk in Contents, page shape list update, Escher record insertion, then
  recompute every chunk offset in the trailer directory and the trailer pointer at 0x1A.
- Validation: round-trip each edit through the reader, and open saved files in real Publisher before trusting them.

## Known risks

- The compound-file writer builds a balanced sibling tree with every node black (not a true red-black tree).
  Most readers accept it; Publisher is unverified.
- libmspub is read-only; no open reference implements writing, so adding objects needs empirical testing.
- libmspub deliberately ignores much of the format ("FIXME: unknown"). Expect surprises in real files.
- Publisher support ended in October 2026 (verify), which makes testing against current Office harder.
- libmspub is MPL-2.0. This code follows its file layout and constants; if you publish it as a NuGet package,
  keep the attribution and check that MPL-2.0 obligations fit your licensing plans.
