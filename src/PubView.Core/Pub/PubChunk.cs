// SPDX-License-Identifier: MPL-2.0

namespace PubView.Core.Pub;

/// <summary>Content chunk types found in the Contents stream directory (values from libmspub).</summary>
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

/// <summary>
/// A directory entry: where a chunk lives in the Contents stream. <see cref="SeqNum"/> is the entry's 0-based
/// position in the trailer directory; Escher shapes and page shape lists refer to shapes by this number.
/// </summary>
public sealed record PubChunk(int SeqNum, PubChunkType Type, int Offset, uint ParentSeqNum);
