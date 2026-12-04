// SPDX-License-Identifier: MPL-2.0

namespace PubView.Core.Pub;

/// <summary>
/// The <c>id</c> byte of blocks inside the Contents stream. IDs are context dependent: the same value means
/// different things in different chunks, so each group below applies only inside the named chunk or container.
/// Values are taken from libmspub's MSPUBBlockID.h (MPL-2.0).
/// </summary>
public static class PubBlockIds
{
    // Chunk directory entry (children of each GeneralContainer inside the trailer directory).
    public const byte ChunkType = 0x02;
    public const byte ChunkOffset = 0x04;
    public const byte ChunkParentSeqNum = 0x05;

    // DOCUMENT chunk.
    public const byte DocumentSize = 0x12;      // container
    public const byte DocumentWidth = 0x01;     // inside DocumentSize, EMU
    public const byte DocumentHeight = 0x02;    // inside DocumentSize, EMU
    public const byte DocumentPageList = 0x02;  // container of "page seqnum" entries with id 0

    // PAGE chunk.
    public const byte PageBgShape = 0x0A;
    public const byte PageShapes = 0x02;        // container; children of type ShapeSeqNum list the page's shapes
    public const byte ThisMasterName = 0x0E;    // string; non-empty => this page is a master page
    public const byte AppliedMasterName = 0x0D;

    // SHAPE / ALTSHAPE / GROUP / TABLE chunks.
    public const byte ShapeWidth = 0xAA;
    public const byte ShapeHeight = 0xAB;
    public const byte ShapeTextId = 0x27;

    // Quill stream: character style blocks (inside FDPC entries and STSH character styles).
    public const byte QuillBold = 0x02;
    public const byte QuillItalic = 0x03;
    public const byte QuillTextSize = 0x0C;          // EMU; points = value * 72 / 914400
    public const byte QuillFontIndexContainer = 0x24;
    public const byte QuillBareColorIndex = 0x2E;
    public const byte QuillColorIndexContainer = 0x44;
    public const byte QuillColorIndex = 0x00;        // inside QuillColorIndexContainer

    // Quill stream: paragraph style blocks (inside FDPP entries and STSH paragraph styles).
    public const byte QuillParagraphAlignment = 0x04;
    public const byte QuillParagraphDefaultCharStyle = 0x19;

    // Quill stream: palette ("PL  ") entry.
    public const byte QuillPaletteColor = 0x01;
}
