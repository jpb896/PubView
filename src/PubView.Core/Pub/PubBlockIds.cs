namespace PubView.Core.Pub;

/// <summary>
/// Numeric block IDs used inside the Contents stream (the <c>id</c> byte of each block).
///
/// IMPORTANT: these could not be retrieved while scaffolding (the libmspub MSPUBBlockID.h header was not
/// reachable). They are deliberately <c>null</c> rather than guessed: a wrong value would silently produce a
/// wrong reader. Fill them from [MS-PUB] or libmspub's MSPUBBlockID.h, or discover them from a real file using
/// <see cref="PubInspector.DumpContents(byte[])"/>, which prints every block's id/type/value.
/// </summary>
public static class PubBlockIds
{
    // Chunk directory entry fields (children of each GeneralContainer inside the trailer directory).
    public static byte? ChunkType { get; set; }
    public static byte? ChunkOffset { get; set; }
    public static byte? ChunkParentSeqNum { get; set; }

    // DOCUMENT chunk.
    public static byte? DocumentSize { get; set; }
    public static byte? DocumentWidth { get; set; }
    public static byte? DocumentHeight { get; set; }

    // PAGE chunk.
    public static byte? PageShapes { get; set; }
    public static byte? ShapeSeqNum { get; set; }

    // SHAPE chunk.
    public static byte? ShapeWidth { get; set; }
    public static byte? ShapeHeight { get; set; }
    public static byte? ShapeTextId { get; set; }

    public static bool DirectoryConfigured => ChunkType.HasValue && ChunkOffset.HasValue && ChunkParentSeqNum.HasValue;
}
