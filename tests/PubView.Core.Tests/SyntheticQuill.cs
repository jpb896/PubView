namespace PubView.Core.Tests;

/// <summary>
/// Hand-assembled Quill stream for text id 5: "Hi\rBold" with a centred paragraph style, a bold 12pt red second
/// span and font "Arial". Built from libmspub's chunk layout, so it checks internal consistency only.
/// </summary>
internal static class SyntheticQuill
{
    public const string Text = "Hi\rBold";

    public static byte[] Stream()
    {
        const int listOffset = 0x18;
        const int entries = 9;
        int pos = listOffset + 8 + entries * 24;

        var chunks = new List<(string name, byte[] data)>();
        byte[] textBytes = System.Text.Encoding.Unicode.GetBytes(Text);

        // The TEXT chunk's offset is needed by FDPC/FDPP, so lay out TEXT first.
        int textOffset = pos;
        chunks.Add(("TEXT", textBytes));
        int next = textOffset + textBytes.Length;

        chunks.Add(("STRS", new Bytes().U32(1).U32(4).U32((uint)Text.Length).ToArray()));
        chunks.Add(("SYID", new Bytes().U32(0).U32(1).U32(5).ToArray()));

        var pl = new Bytes().U32(1).Raw(new byte[8]).U32(10).Raw(Blk.Scalar4(0x01, 0x20, 0x000000FF)); // red
        chunks.Add(("PL  ", pl.ToArray()));

        var font = new Bytes().U32(0).U32(1).Raw(new byte[16]).U16(5).Raw(System.Text.Encoding.Unicode.GetBytes("Arial")).U32(0);
        chunks.Add(("FONT", font.ToArray()));

        // FDPC: two spans. Ends are absolute stream offsets (3 chars, then 7 chars).
        byte[] style1 = new Bytes().U32(4).ToArray();
        byte[] style2Body = Blk.Scalar2(0x02, 0x78, 0)[..2]           // bold: id + dummy type, no payload
            .Concat(Blk.Scalar4(0x0C, 0x20, 152400))                  // 12 pt
            .Concat(Blk.Scalar4(0x2E, 0x20, 0)).ToArray();            // colour index 0
        byte[] style2 = new Bytes().U32((uint)(4 + style2Body.Length)).Raw(style2Body).ToArray();
        var fdpc = new Bytes().U16(2).Raw(new byte[6])
            .U32((uint)(textOffset + 6)).U32((uint)(textOffset + 14))
            .U16(20).U16(20 + style1.Length)
            .Raw(style1).Raw(style2);
        chunks.Add(("FDPC", fdpc.ToArray()));

        byte[] pstyle = new Bytes().U32(10).Raw(Blk.Scalar4(0x04, 0x20, 2)).ToArray(); // centre
        var fdpp = new Bytes().U16(1).Raw(new byte[6]).U32((uint)(textOffset + 14)).U16(14).Raw(pstyle);
        chunks.Add(("FDPP", fdpp.ToArray()));

        chunks.Add(("STSH", new Bytes().U32(0).U32(0).Raw(new byte[12]).ToArray()));
        var stsh = new Bytes().U32(0).U32(2).Raw(new byte[12]).U32(8).U32(14)
            .U16(0).U32(4)    // default character style (empty)
            .U16(0).U32(4);   // default paragraph style (empty)
        chunks.Add(("STSH", stsh.ToArray()));

        var s = new Bytes();
        s.Raw(new byte[listOffset]);
        s.U16(0).U16(entries).U32(0xFFFFFFFF);
        int offset = listOffset + 8 + entries * 24;
        foreach (var (name, data) in chunks)
        {
            s.U16(0x18).Raw(System.Text.Encoding.ASCII.GetBytes(name)).U16(0).U32(0x01000000)
             .Raw(System.Text.Encoding.ASCII.GetBytes(name)).U32((uint)offset).U32((uint)data.Length);
            offset += data.Length;
        }
        foreach (var (_, data) in chunks) s.Raw(data);
        _ = next;
        return s.ToArray();
    }
}
