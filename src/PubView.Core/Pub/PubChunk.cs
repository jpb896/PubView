namespace PubView.Core.Pub;

/// <summary>Content chunk types found in the Contents stream directory (values as observed in libmspub).</summary>
public enum PubChunkType : ushort
{
    Unknown = 0x00,
    Shape = 0x01,
    Table = 0x10,
    AltShape = 0x20,
    Group = 0x30,
    Logo = 0x31,
    Page = 0x43,
    Document = 0x44,
    BorderArt = 0x46,
    Palette = 0x5C,
    Cells = 0x63,
    Font = 0x6C,
}

/// <summary>A directory entry: where a chunk lives in the Contents stream.</summary>
public sealed record PubChunk(int Index, PubChunkType Type, int Offset, int End, uint ParentSeqNum)
{
    public int Length => End - Offset;
}
