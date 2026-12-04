// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Text;
using PubView.Core.Cfb;

namespace PubView.Core.Pub;

/// <summary>
/// Diagnostic helpers for exploring real files: lists the compound-file tree and dumps the block tree of the
/// Contents stream trailer and of any chunk.
/// </summary>
public static class PubInspector
{
    public static string DumpTree(CfbEntry root)
    {
        var sb = new StringBuilder();
        void Walk(CfbEntry e, int depth)
        {
            sb.Append(' ', depth * 2).Append(e.Name).Append(e.IsStream ? $"  ({e.Data.Length} bytes)" : "/").AppendLine();
            foreach (var c in e.Children) Walk(c, depth + 1);
        }
        Walk(root, 0);
        return sb.ToString();
    }

    /// <summary>Dumps the trailer blocks and chunk directory of a .pub file's Contents stream.</summary>
    public static string DumpContents(byte[] pubFileBytes)
    {
        var root = CompoundFile.Read(pubFileBytes);
        var contents = root.ReadStream(PubFile.ContentsPath);
        if (contents == null) return "No Contents stream.";
        var sb = new StringBuilder();
        sb.AppendLine($"Contents: {contents.Length} bytes, format {PubContentsReader.DetectFormat(contents)}");
        if (contents.Length < 0x1E) return sb.AppendLine("Too short.").ToString();

        long trailerOffset = BinaryPrimitives.ReadUInt32LittleEndian(contents.AsSpan(0x1A));
        sb.AppendLine($"trailer at 0x{trailerOffset:X}");
        if (trailerOffset <= 0 || trailerOffset + 4 > contents.Length) return sb.ToString();

        long len = BinaryPrimitives.ReadUInt32LittleEndian(contents.AsSpan((int)trailerOffset));
        int end = (int)Math.Min(trailerOffset + len, contents.Length);
        var blocks = PubBlockReader.ReadBlocks(contents, (int)trailerOffset + 4, end, out int stopped);
        DumpBlocks(sb, blocks, 0);
        if (stopped + 2 <= end) sb.AppendLine($"(stopped at 0x{stopped:X}: unrecognised block type 0x{contents[stopped + 1]:X2})");

        sb.AppendLine("Chunks:");
        foreach (var c in PubContentsReader.ReadDirectory(contents))
            sb.AppendLine($"  seq={c.SeqNum} type={c.Type} offset=0x{c.Offset:X} parent={c.ParentSeqNum}");
        return sb.ToString();
    }

    /// <summary>Dumps the blocks of one chunk (a U32 length, then blocks).</summary>
    public static string DumpChunk(byte[] contents, int chunkOffset)
    {
        var sb = new StringBuilder();
        DumpBlocks(sb, PubBlockReader.ReadChunkBlocks(contents, chunkOffset), 0);
        return sb.ToString();
    }

    private static void DumpBlocks(StringBuilder sb, List<PubBlock> blocks, int depth)
    {
        foreach (var b in blocks)
        {
            sb.Append(' ', depth * 2).Append($"id=0x{b.Id:X2} type=0x{b.Type:X2} len={b.DataLength}");
            if (!b.IsVariableLength && b.DataLength is 2 or 4) sb.Append($" value={b.Value} (0x{b.Value:X})");
            sb.AppendLine();
            if (b.IsVariableLength && b.Type != PubBlockTypes.StringContainer)
                DumpBlocks(sb, PubBlockReader.ReadChildren(b), depth + 1);
        }
    }
}
