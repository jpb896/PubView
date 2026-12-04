// SPDX-License-Identifier: MIT

using PubView.Core.Cfb;

namespace PubView.Core.Tests;

/// <summary>Tiny little-endian byte builder for hand-assembling PUB structures in tests.</summary>
internal sealed class Bytes
{
    private readonly List<byte> _b = new();
    public int Length => _b.Count;

    public Bytes U8(int v) { _b.Add((byte)v); return this; }
    public Bytes U16(int v) { _b.AddRange(BitConverter.GetBytes((ushort)v)); return this; }
    public Bytes U32(uint v) { _b.AddRange(BitConverter.GetBytes(v)); return this; }
    public Bytes I32(int v) { _b.AddRange(BitConverter.GetBytes(v)); return this; }
    public Bytes Raw(byte[] d) { _b.AddRange(d); return this; }
    public byte[] ToArray() => _b.ToArray();
}

/// <summary>Block constructors for the Contents stream (see PubBlock).</summary>
internal static class Blk
{
    public static byte[] Scalar4(byte id, byte type, uint value) => new Bytes().U8(id).U8(type).U32(value).ToArray();
    public static byte[] Scalar2(byte id, byte type, int value) => new Bytes().U8(id).U8(type).U16(value).ToArray();

    /// <summary>Variable-length block: the length field includes its own 4 bytes.</summary>
    public static byte[] Var(byte id, byte type, params byte[][] children)
    {
        var body = children.SelectMany(c => c).ToArray();
        return new Bytes().U8(id).U8(type).U32((uint)(4 + body.Length)).Raw(body).ToArray();
    }
}

/// <summary>Escher record constructors.</summary>
internal static class Esc
{
    public static byte[] Rec(int initial, int type, byte[] contents) =>
        new Bytes().U16(initial).U16(type).U32((uint)contents.Length).Raw(contents).ToArray();

    /// <summary>Client data/anchor payload: repeated length, then (U16 id, U32 value) pairs.</summary>
    public static byte[] Vals(params (int id, int value)[] pairs)
    {
        var b = new Bytes().U32((uint)(pairs.Length * 6));
        foreach (var (id, v) in pairs) b.U16(id).I32(v);
        return b.ToArray();
    }

    public static byte[] Quad(int a, int b, int c, int d) => new Bytes().I32(a).I32(b).I32(c).I32(d).ToArray();

    public static byte[] Fsp(int shapeType, uint flags) =>
        Rec((shapeType << 4) | 2, 0xF00A, new Bytes().U32(1).U32(flags).ToArray());
}

/// <summary>
/// Builds a minimal Publisher-2002+ style file: DOCUMENT, PAGE and SHAPE chunks plus an Escher stream with a
/// plain text box (seq 2), a group leader (seq 3) and a group child (seq 4) using a child anchor.
/// </summary>
internal static class SyntheticPub
{
    public const long PageWidth = 7772400;
    public const long PageHeight = 10058400;

    public static byte[] ContentsStream(byte versionByte = 0x2C)
    {
        const int headerLength = 0x1E;

        byte[] document = Chunk(
            Blk.Var(0x12, 0x88, Blk.Scalar4(1, 0x20, (uint)PageWidth), Blk.Scalar4(2, 0x20, (uint)PageHeight)),
            Blk.Var(0x02, 0x88, Blk.Scalar4(0, 0x20, 1)));      // page list: PAGE chunk has seqnum 1
        byte[] page = Chunk(
            Blk.Var(0x02, 0x88, Blk.Scalar4(0, 0x70, 2), Blk.Scalar4(0, 0x70, 4)));
        byte[] shape = Chunk(
            Blk.Scalar4(0xAA, 0x20, 914400), Blk.Scalar4(0xAB, 0x20, 457200), Blk.Scalar4(0x27, 0x20, 5));

        int docOffset = headerLength;
        int pageOffset = docOffset + document.Length;
        int shapeOffset = pageOffset + page.Length;
        int trailerOffset = shapeOffset + shape.Length;

        byte[] DirEntry(int type, int offset) => Blk.Var(0, 0x88,
            Blk.Scalar2(0x02, 0x10, type), Blk.Scalar4(0x04, 0x20, (uint)offset), Blk.Scalar4(0x05, 0x20, 0));

        byte[] directory = Blk.Var(0, 0x90,
            DirEntry(0x44, docOffset),    // seq 0: DOCUMENT
            DirEntry(0x43, pageOffset),   // seq 1: PAGE
            DirEntry(0x01, shapeOffset)); // seq 2: SHAPE

        var s = new Bytes();
        s.U8(0xE8).U8(0xAC).U8(versionByte).U8(0x00);
        while (s.Length < 0x1A) s.U8(0);
        s.U32((uint)trailerOffset);
        s.Raw(document).Raw(page).Raw(shape);
        s.U32((uint)(4 + directory.Length)).Raw(directory);
        return s.ToArray();
    }

    public static byte[] EscherStream()
    {
        byte[] text = Esc.Rec(0xF, 0xF004, Cat(
            Esc.Fsp(202, 0),
            Esc.Rec(0, 0xF011, Esc.Vals((0x6801, 2))),
            Esc.Rec(0, 0xF010, Esc.Vals((0x2001, 914400), (0x2002, 914400), (0x2003, 1828800), (0x2004, 1371600)))));

        byte[] leader = Esc.Rec(0xF, 0xF004, Cat(
            Esc.Rec(1, 0xF009, Esc.Quad(0, 0, 100, 100)),
            Esc.Fsp(1, 1),
            Esc.Rec(0, 0xF011, Esc.Vals((0x6801, 3))),
            Esc.Rec(0, 0xF010, Esc.Vals((0x2001, 1000), (0x2002, 2000), (0x2003, 2000), (0x2004, 4000)))));

        byte[] child = Esc.Rec(0xF, 0xF004, Cat(
            Esc.Fsp(1, 2),
            Esc.Rec(0, 0xF011, Esc.Vals((0x6801, 4))),
            Esc.Rec(0, 0xF00F, Esc.Quad(10, 10, 60, 60))));

        byte[] spgr = Esc.Rec(0xF, 0xF003, Cat(text, leader, child));
        byte[] dgg = Esc.Rec(0xF, 0xF000, Array.Empty<byte>());
        byte[] dg = Esc.Rec(0xF, 0xF002, spgr);

        // DGG and DG containers are each followed by 4 extra bytes in Publisher's stream.
        return Cat(dgg, new byte[4], dg, new byte[4]);
    }

    public static byte[] File(byte versionByte = 0x2C, bool withEscher = true, bool withQuill = false)
    {
        var root = new CfbEntry { Name = "Root Entry", Type = CfbEntryType.Root };
        root.SetStream("Contents", ContentsStream(versionByte));
        if (withEscher) root.SetStream("Escher/EscherStm", EscherStream());
        if (withQuill) root.SetStream("Quill/QuillSub/CONTENTS", SyntheticQuill.Stream());
        return CompoundFile.Write(root);
    }

    private static byte[] Chunk(params byte[][] blocks)
    {
        var body = blocks.SelectMany(b => b).ToArray();
        return new Bytes().U32((uint)(4 + body.Length)).Raw(body).ToArray(); // length counts itself
    }

    private static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
}
