using System.Text;
using PubView.Core.Cfb;

namespace PubView.Core.Pub;

/// <summary>
/// Diagnostic helpers for reverse-engineering real files: lists the compound-file tree and dumps the block tree
/// of the Contents stream trailer. Use this to confirm or discover the values in <see cref="PubBlockIds"/>.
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

    public static string DumpContents(byte[] pubFileBytes)
    {
        var root = CompoundFile.Read(pubFileBytes);
        var contents = root.ReadStream(PubFile.ContentsPath);
        if (contents == null) return "No Contents stream.";
        var sb = new StringBuilder();
        if (contents.Length < 0x1E) return "Contents stream too short.";

        int trailerOffset = (int)BitConverter.ToUInt32(contents, 0x1A);
        sb.AppendLine($"Contents: {contents.Length} bytes, trailer at 0x{trailerOffset:X}");
        if (trailerOffset <= 0 || trailerOffset + 4 > contents.Length) return sb.ToString();

        int len = (int)BitConverter.ToUInt32(contents, trailerOffset);
        var blocks = PubBlockReader.ReadBlocks(contents, trailerOffset + 4, trailerOffset + 4 + len, out int stopped);
        DumpBlocks(sb, blocks, 0);
        if (stopped < trailerOffset + 4 + len) sb.AppendLine($"(stopped at 0x{stopped:X}: unrecognised block type 0x{contents[stopped + 1]:X2})");
        return sb.ToString();
    }

    private static void DumpBlocks(StringBuilder sb, List<PubBlock> blocks, int depth)
    {
        foreach (var b in blocks)
        {
            sb.Append(' ', depth * 2).Append($"id=0x{b.Id:X2} type=0x{b.Type:X2} len={b.DataLength}");
            if (b.DataLength is > 0 and <= 4) sb.Append($" value={b.AsUInt32()} (0x{b.AsUInt32():X})");
            sb.AppendLine();
            if (b.IsContainer || b.Type == PubBlockTypes.TrailerDirectory)
                DumpBlocks(sb, PubBlockReader.ReadChildren(b), depth + 1);
        }
    }
}
