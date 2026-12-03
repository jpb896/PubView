using System.Buffers.Binary;

namespace PubView.Core.Pub;

/// <summary>
/// One tagged block inside the "Contents" stream: <c>U8 id, U8 type, payload</c>.
/// The payload size is implied by the type (see <see cref="PubBlockReader"/>).
/// </summary>
public sealed class PubBlock
{
    public byte Id { get; init; }
    public byte Type { get; init; }

    /// <summary>Absolute offset of the payload in the stream.</summary>
    public int DataOffset { get; init; }

    /// <summary>Payload length in bytes (for variable-length blocks, excludes the U32 length prefix).</summary>
    public int DataLength { get; init; }

    public byte[] Stream { get; init; } = Array.Empty<byte>();

    public ReadOnlySpan<byte> Data => Stream.AsSpan(DataOffset, DataLength);

    public uint AsUInt32() => DataLength >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(Data) : DataLength >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(Data) : 0;

    public bool IsContainer => Type == PubBlockTypes.GeneralContainer;
}

/// <summary>
/// Block type codes and the payload size each implies. Values come from the open-source libmspub parser;
/// treat them as "observed in the wild" until each is cross-checked against [MS-PUB].
/// </summary>
public static class PubBlockTypes
{
    public const byte Dummy = 0x78;            // zero-length filler
    public const byte GeneralContainer = 0x88; // U32 length, then nested blocks
    public const byte TrailerDirectory = 0x90; // U32 length, then GeneralContainer entries
    public const byte StringContainer = 0xC0;  // U32 length, then string data

    public static readonly HashSet<byte> Zero = new() { Dummy, 0x05, 0x08, 0x0A };
    public static readonly HashSet<byte> Two = new() { 0x07, 0x10, 0x12, 0x18, 0x1A };
    public static readonly HashSet<byte> Four = new() { 0x20, 0x22, 0x58, 0x68, 0x70, 0xB8 };
    public static readonly Dictionary<byte, int> Fixed = new() { [0x28] = 8, [0x38] = 16, [0x48] = 24 };
    public static readonly HashSet<byte> Variable = new() { GeneralContainer, StringContainer, 0x80, 0x82, 0x8A, TrailerDirectory, 0x98, 0xA0 };
}

public static class PubBlockReader
{
    /// <summary>
    /// Parses consecutive blocks in <c>[start, end)</c>. Stops quietly at the first unknown type so that a
    /// partially understood chunk still yields what could be read; <paramref name="stoppedAt"/> reports where.
    /// </summary>
    public static List<PubBlock> ReadBlocks(byte[] stream, int start, int end, out int stoppedAt)
    {
        var list = new List<PubBlock>();
        int pos = start;
        end = Math.Min(end, stream.Length);
        while (pos + 2 <= end)
        {
            byte id = stream[pos];
            byte type = stream[pos + 1];
            int dataOffset = pos + 2;
            int length;
            int advance;

            if (PubBlockTypes.Zero.Contains(type)) { length = 0; advance = 0; }
            else if (PubBlockTypes.Two.Contains(type)) { length = 2; advance = 2; }
            else if (PubBlockTypes.Four.Contains(type)) { length = 4; advance = 4; }
            else if (PubBlockTypes.Fixed.TryGetValue(type, out int fixedLen)) { length = fixedLen; advance = fixedLen; }
            else if (PubBlockTypes.Variable.Contains(type))
            {
                if (dataOffset + 4 > end) break;
                length = (int)BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(dataOffset));
                dataOffset += 4;
                advance = length;
                if (length < 0 || dataOffset + length > end) break;
            }
            else break;

            if (dataOffset + advance > end) break;
            list.Add(new PubBlock { Id = id, Type = type, DataOffset = dataOffset, DataLength = length, Stream = stream });
            pos = dataOffset + advance;
        }
        stoppedAt = pos;
        return list;
    }

    public static List<PubBlock> ReadChildren(PubBlock container)
    {
        if (!container.IsContainer && container.Type != PubBlockTypes.TrailerDirectory)
            return new List<PubBlock>();
        return ReadBlocks(container.Stream, container.DataOffset, container.DataOffset + container.DataLength, out _);
    }
}
