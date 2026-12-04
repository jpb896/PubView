// SPDX-License-Identifier: MPL-2.0

using System.Buffers.Binary;

namespace PubView.Core.Pub;

/// <summary>
/// One tagged block inside the "Contents" stream: <c>U8 id, U8 type, payload</c>. The payload size is implied by
/// the type. For variable-length blocks the payload starts with a U32 length that INCLUDES those 4 bytes, so the
/// block ends at <see cref="DataOffset"/> + <see cref="DataLength"/> and nested blocks start at
/// <see cref="ContentOffset"/>.
/// Layout derived from the libmspub parser (MPL-2.0) and checked against its source; see docs/ROADMAP.md.
/// </summary>
public sealed class PubBlock
{
    public byte Id { get; init; }
    public byte Type { get; init; }

    /// <summary>Offset of the byte after id/type. For variable-length blocks this is where the U32 length sits.</summary>
    public int DataOffset { get; init; }

    /// <summary>Fixed payload size, or (variable-length blocks) the length field's value, which includes itself.</summary>
    public int DataLength { get; init; }

    /// <summary>Value of 2- and 4-byte blocks; 0 for everything else.</summary>
    public uint Value { get; init; }

    public bool IsVariableLength { get; init; }

    public byte[] Stream { get; init; } = Array.Empty<byte>();

    /// <summary>Offset of the first nested block / string byte of a variable-length block.</summary>
    public int ContentOffset => DataOffset + 4;

    /// <summary>Offset just past this block.</summary>
    public int End => DataOffset + DataLength;

    public bool IsContainer => Type == PubBlockTypes.GeneralContainer;

    /// <summary>Payload of a string container (bytes after the length field).</summary>
    public ReadOnlySpan<byte> StringBytes =>
        IsVariableLength && DataLength >= 4 ? Stream.AsSpan(ContentOffset, DataLength - 4) : ReadOnlySpan<byte>.Empty;
}

/// <summary>Block type codes and the payload size each implies.</summary>
public static class PubBlockTypes
{
    public const byte Dummy = 0x78;            // zero-length filler
    public const byte GeneralContainer = 0x88; // variable length, nested blocks
    public const byte TrailerDirectory = 0x90; // variable length, lists the chunks
    public const byte StringContainer = 0xC0;  // variable length, string bytes
    public const byte ShapeSeqNum = 0x70;      // 4-byte value: a shape's sequence number

    public static readonly HashSet<byte> Zero = new() { Dummy, 0x05, 0x08, 0x0A };
    public static readonly HashSet<byte> Two = new() { 0x07, 0x10, 0x12, 0x18, 0x1A };
    public static readonly HashSet<byte> Four = new() { 0x20, 0x22, 0x58, 0x68, ShapeSeqNum, 0xB8 };
    public static readonly Dictionary<byte, int> Fixed = new() { [0x28] = 8, [0x38] = 16, [0x48] = 24 };
    public static readonly HashSet<byte> Variable = new()
    {
        StringContainer, 0x80, 0x82, GeneralContainer, 0x8A, TrailerDirectory, 0x98, 0xA0,
    };
}

public static class PubBlockReader
{
    /// <summary>
    /// Parses consecutive blocks in <c>[start, end)</c>. Stops at the first unknown type or truncated block so a
    /// partially understood chunk still yields what could be read; <paramref name="stoppedAt"/> reports where.
    /// </summary>
    public static List<PubBlock> ReadBlocks(byte[] stream, int start, int end, out int stoppedAt)
    {
        var list = new List<PubBlock>();
        int pos = Math.Max(start, 0);
        end = Math.Min(end, stream.Length);
        while (pos + 2 <= end)
        {
            byte id = stream[pos];
            byte type = stream[pos + 1];
            int dataOffset = pos + 2;
            int length;
            uint value = 0;
            bool variable = false;
            int next;

            if (PubBlockTypes.Zero.Contains(type)) { length = 0; next = dataOffset; }
            else if (PubBlockTypes.Two.Contains(type))
            {
                length = 2; next = dataOffset + 2;
                if (next > end) break;
                value = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(dataOffset));
            }
            else if (PubBlockTypes.Four.Contains(type))
            {
                length = 4; next = dataOffset + 4;
                if (next > end) break;
                value = BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(dataOffset));
            }
            else if (PubBlockTypes.Fixed.TryGetValue(type, out int fixedLen)) { length = fixedLen; next = dataOffset + fixedLen; }
            else if (PubBlockTypes.Variable.Contains(type))
            {
                if (dataOffset + 4 > end) break;
                long len = BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(dataOffset));
                if (len < 4 || dataOffset + len > end) break;
                length = (int)len;
                next = dataOffset + length;
                variable = true;
            }
            else break;

            if (next > end) break;
            list.Add(new PubBlock
            {
                Id = id, Type = type, DataOffset = dataOffset, DataLength = length,
                Value = value, IsVariableLength = variable, Stream = stream,
            });
            pos = next;
        }
        stoppedAt = pos;
        return list;
    }

    /// <summary>Nested blocks of a container, trailer directory or other variable-length block.</summary>
    public static List<PubBlock> ReadChildren(PubBlock block)
    {
        if (!block.IsVariableLength) return new List<PubBlock>();
        return ReadBlocks(block.Stream, block.ContentOffset, block.End, out _);
    }

    /// <summary>
    /// Blocks of a content chunk. A chunk starts with a U32 length (counted from the chunk's own first byte)
    /// followed by blocks.
    /// </summary>
    public static List<PubBlock> ReadChunkBlocks(byte[] stream, int chunkOffset)
    {
        if (chunkOffset < 0 || chunkOffset + 4 > stream.Length) return new List<PubBlock>();
        long length = BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(chunkOffset));
        int end = (int)Math.Min(chunkOffset + length, stream.Length);
        return ReadBlocks(stream, chunkOffset + 4, end, out _);
    }
}
