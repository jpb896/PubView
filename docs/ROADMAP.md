# PubView roadmap

Goal: a native WinUI 3 / Windows App SDK control that views and edits Microsoft Publisher (.pub) files with
full round-trip editing. No third-party file libraries.

## Where things stand

| Layer | Status |
|---|---|
| OLE compound file reader/writer (`Cfb/`) | Written, **not yet compiled or run**. Handles mini streams, DIFAT, nested storages. Run `PubView.Core.Tests` first. |
| Contents-stream block reader (`PubBlock.cs`) | Written from libmspub's observed block layout. Block type codes included. |
| Chunk directory (`PubFile.ReadChunkDirectory`) | Written, but inert until `PubBlockIds` is filled in (see below). |
| Page / shape / text model | Types exist; population is TODO. |
| Win2D control (`PubViewControl`) | Draws pages, shape text, selection, in-place text editing overlay. Untested. |
| Writer | Lossless container round trip only. `Save()` **throws** if the model was edited, so edits are never silently lost. |

## Blocking item: block IDs

`PubBlockIds` holds the numeric `id` bytes for chunk-directory fields, document size, page shape lists and
shape geometry. They were not retrievable while scaffolding, so they are `null` on purpose.

Two ways to fill them:

1. Copy them from [MS-PUB] or libmspub's `MSPUBBlockID.h`.
2. Run `PubInspector.DumpContents(bytes)` on a few real .pub files and read the ids off the dump (offsets and
   sizes are easy to recognise: the chunk offset is a 4-byte value pointing into the stream).

## Reading, in order

1. Fill `PubBlockIds`; confirm `Chunks` lists DOCUMENT, PAGE and SHAPE chunks for a real file.
2. DOCUMENT chunk -> page width/height (EMU).
3. PAGE chunks -> shape sequence numbers per page; SHAPE chunks -> shape records.
4. `Escher/EscherStm` -> shape geometry (FSP/FOPT/CLIENT_ANCHOR), fills, lines, rotation, groups.
5. `Quill/QuillSub/CONTENTS` -> text (TEXT, STRS, SYID, FDPC, FDPP, STSH, FONT, PL chunks).
6. `Escher/EscherDelayStm` -> BLIP pictures (PNG/JPEG/DIB/WMF/EMF).

## Writing (the hard part)

Principle: **patch, don't regenerate.** Keep every stream byte-identical unless an edit touches it.

- Text edit: rewrite TEXT, then fix STRS run lengths, FDPC/FDPP offsets and any trailing counts. Must keep
  chunk offsets in the Quill directory consistent.
- Move/resize: patch the CLIENT_ANCHOR record in EscherStm (same size, in place, so no offset shifts).
- Add/remove objects: new SHAPE chunk in Contents, page shape list update, Escher container insertion, then
  recompute the Contents chunk directory offsets and the trailer pointer at 0x1A.
- Validation: round-trip every edit through the reader, and test saved files in real Publisher before trusting them.

## Known risks

- The compound-file writer builds a balanced sibling tree with every node black rather than a true red-black
  tree. Most readers accept this; Publisher is unverified.
- No open-source reference implements writing, so new-object creation will need empirical testing against Publisher.
- Publisher ended support in October 2026 (verify current status), which makes testing against current Office harder.
