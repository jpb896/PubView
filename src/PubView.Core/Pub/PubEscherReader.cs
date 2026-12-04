// SPDX-License-Identifier: MPL-2.0

using System.Buffers.Binary;

namespace PubView.Core.Pub;

/// <summary>A shape as described by the Escher drawing layer ("Escher/EscherStm").</summary>
internal sealed class EscherShapeInfo
{
    public uint SeqNum;
    public int ShapeType;
    public bool IsGroupLeader;
    public bool FlipH, FlipV;
    public bool HasBounds;
    public long Xs, Ys, Xe, Ye;
    public double Rotation;
    public uint? PictureId;
}

/// <summary>
/// Reads shape geometry from the Escher stream. Layout follows libmspub's parser: DGG container, DG container
/// (each followed by a 4-byte tail), then SPGR groups holding SP shapes. Each shape carries a client-data record
/// (shape sequence number) and a client or child anchor (rectangle in EMU).
/// </summary>
internal static class PubEscherReader
{
    private const ushort DggContainer = 0xF000;
    private const ushort DgContainer = 0xF002;
    private const ushort SpgrContainer = 0xF003;
    private const ushort SpContainer = 0xF004;
    private const ushort Fspgr = 0xF009;
    private const ushort Fsp = 0xF00A;
    private const ushort Fopt = 0xF00B;
    private const ushort ChildAnchor = 0xF00F;
    private const ushort ClientAnchor = 0xF010;
    private const ushort ClientData = 0xF011;

    private const ushort FieldShapeId = 0x6801;
    private const ushort FieldXs = 0x2001, FieldYs = 0x2002, FieldXe = 0x2003, FieldYe = 0x2004;
    private const ushort FieldRotation = 0x0004;
    private const ushort FieldPxId = 0x4104;

    private const uint FlagGroup = 1u << 0;
    private const uint FlagFlipH = 1u << 6;
    private const uint FlagFlipV = 1u << 7;

    private const int MaxDepth = 64;

    private readonly record struct Rec(ushort Initial, ushort Type, int Start, int Length)
    {
        public int End => Start + Length;
    }

    private struct Coord
    {
        public long Xs, Ys, Xe, Ye;

        public Coord(long xs, long ys, long xe, long ye)
        {
            Xs = xs; Ys = ys; Xe = xe; Ye = ye;
            Arrange();
        }

        public void Arrange()
        {
            if (Xs > Xe) (Xs, Xe) = (Xe, Xs);
            if (Ys > Ye) (Ys, Ye) = (Ye, Ys);
        }
    }

    public static List<EscherShapeInfo> Read(byte[] s)
    {
        var shapes = new List<EscherShapeInfo>();
        int pos = 0;
        while (ReadRec(s, pos, s.Length, out var r))
        {
            if (r.Type == DgContainer) ReadDg(s, r, shapes);
            pos = r.End + Tail(r.Type);
        }
        return shapes;
    }

    private static void ReadDg(byte[] s, Rec dg, List<EscherShapeInfo> shapes)
    {
        int pos = dg.Start;
        while (ReadRec(s, pos, dg.End, out var c))
        {
            if (c.Type == SpgrContainer)
                ReadGroup(s, c, default, default, shapes, 0);
            pos = c.End + Tail(c.Type);
        }
    }

    // Coordinates are passed by value so a nested group does not disturb its siblings, as in libmspub.
    private static void ReadGroup(byte[] s, Rec spgr, Coord parentCs, Coord parentAbs, List<EscherShapeInfo> shapes, int depth)
    {
        if (depth > MaxDepth) return;
        int pos = spgr.Start;
        while (ReadRec(s, pos, spgr.End, out var c))
        {
            if (c.Type == SpgrContainer)
                ReadGroup(s, c, parentCs, parentAbs, shapes, depth + 1);
            else if (c.Type == SpContainer)
                ReadShape(s, c, ref parentCs, ref parentAbs, shapes);
            pos = c.End + Tail(c.Type);
        }
    }

    private static void ReadShape(byte[] s, Rec sp, ref Coord parentCs, ref Coord parentAbs, List<EscherShapeInfo> shapes)
    {
        var thisParentCs = parentCs;
        bool definesRelative = false;
        int shapeType = 1;
        uint flags = 0;
        Rec? clientData = null, anchor = null, fopt = null;

        int pos = sp.Start;
        while (ReadRec(s, pos, sp.End, out var c))
        {
            switch (c.Type)
            {
                case Fspgr when c.Length >= 16:
                    parentCs = new Coord(I32(s, c.Start), I32(s, c.Start + 4), I32(s, c.Start + 8), I32(s, c.Start + 12));
                    definesRelative = true;
                    break;
                case Fsp when c.Length >= 8:
                    shapeType = c.Initial >> 4;
                    flags = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(c.Start + 4));
                    break;
                case ClientData:
                    clientData ??= c;
                    break;
                case ClientAnchor or ChildAnchor:
                    anchor ??= c;
                    break;
                case Fopt:
                    fopt ??= c;
                    break;
            }
            pos = c.End + Tail(c.Type);
        }

        if (clientData is not { } cd) return;
        var data = ExtractValues(s, cd);
        if (!data.TryGetValue(FieldShapeId, out uint seqNum)) return;

        bool isGroupLeader = (flags & FlagGroup) != 0;
        if (anchor == null && !isGroupLeader) return;

        var info = new EscherShapeInfo
        {
            SeqNum = seqNum,
            ShapeType = shapeType,
            IsGroupLeader = isGroupLeader,
            FlipH = (flags & FlagFlipH) != 0,
            FlipV = (flags & FlagFlipV) != 0,
        };

        bool rotated90 = false;
        if (fopt is { } fo)
        {
            var props = ReadFopt(s, fo);
            if (props.TryGetValue(FieldPxId, out uint px) && px > 0) info.PictureId = px;
            if (props.TryGetValue(FieldRotation, out uint rot))
            {
                double deg = Modulo(FixedPoint((int)rot), 360);
                info.Rotation = deg;
                rotated90 = (deg >= 45 && deg < 135) || (deg >= 225 && deg < 315);
            }
        }

        if (anchor is { } an)
        {
            Coord abs;
            if (an.Type == ClientAnchor)
            {
                var v = ExtractValues(s, an);
                // Coordinates are signed 32-bit values in the file.
                int Signed(ushort id) => unchecked((int)v.GetValueOrDefault(id));
                abs = new Coord(Signed(FieldXs), Signed(FieldYs), Signed(FieldXe), Signed(FieldYe));
            }
            else if (an.Length >= 16)
            {
                double csW = thisParentCs.Xe - thisParentCs.Xs; if (csW == 0) csW = 1;
                double csH = thisParentCs.Ye - thisParentCs.Ys; if (csH == 0) csH = 1;
                double gW = parentAbs.Xe - parentAbs.Xs;
                double gH = parentAbs.Ye - parentAbs.Ys;
                double sx = gW / csW, sy = gH / csH;
                abs = new Coord(
                    (long)((I32(s, an.Start) - thisParentCs.Xs) * sx + parentAbs.Xs),
                    (long)((I32(s, an.Start + 4) - thisParentCs.Ys) * sy + parentAbs.Ys),
                    (long)((I32(s, an.Start + 8) - thisParentCs.Xs) * sx + parentAbs.Xs),
                    (long)((I32(s, an.Start + 12) - thisParentCs.Ys) * sy + parentAbs.Ys));
            }
            else
            {
                return;
            }

            if (rotated90)
            {
                long w = abs.Xe - abs.Xs, h = abs.Ye - abs.Ys;
                long cx = abs.Xs + w / 2, cy = abs.Ys + h / 2;
                long xs = cx - h / 2, ys = cy - w / 2;
                abs = new Coord(xs, ys, xs + h, ys + w);
            }

            info.HasBounds = true;
            info.Xs = abs.Xs; info.Ys = abs.Ys; info.Xe = abs.Xe; info.Ye = abs.Ye;
            if (definesRelative) parentAbs = abs;
        }

        shapes.Add(info);
    }

    // ------------------------------------------------------------------ record helpers

    private static bool ReadRec(byte[] s, int pos, int limit, out Rec rec)
    {
        rec = default;
        limit = Math.Min(limit, s.Length);
        if (pos < 0 || pos + 8 > limit) return false;
        ushort initial = BinaryPrimitives.ReadUInt16LittleEndian(s.AsSpan(pos));
        ushort type = BinaryPrimitives.ReadUInt16LittleEndian(s.AsSpan(pos + 2));
        long length = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(pos + 4));
        if (type < 0xF000) return false; // not an Escher record: stop rather than misread
        int start = pos + 8;
        int len = (int)Math.Min(length, limit - start);
        rec = new Rec(initial, type, start, len);
        return true;
    }

    // Quirk of the Publisher stream: DGG and DG containers are followed by 4 extra bytes.
    private static int Tail(ushort type) => type is DggContainer or DgContainer ? 4 : 0;

    /// <summary>Client data/anchor: a 4-byte repeated length, then (U16 id, U32 value) pairs.</summary>
    private static Dictionary<ushort, uint> ExtractValues(byte[] s, Rec rec)
    {
        var d = new Dictionary<ushort, uint>();
        int pos = rec.Start + (rec.Type is ClientAnchor or ClientData ? 4 : 0);
        while (pos + 6 <= rec.End)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(s.AsSpan(pos));
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(pos + 2));
            d[id] = value;
            pos += 6;
        }
        return d;
    }

    /// <summary>FOPT: <c>initial >> 4</c> property entries of (U16 id, U32 value); complex data trails them.</summary>
    private static Dictionary<ushort, uint> ReadFopt(byte[] s, Rec rec)
    {
        var d = new Dictionary<ushort, uint>();
        int count = rec.Initial >> 4;
        int pos = rec.Start;
        for (int i = 0; i < count && pos + 6 <= rec.End; i++, pos += 6)
        {
            d[BinaryPrimitives.ReadUInt16LittleEndian(s.AsSpan(pos))] = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(pos + 2));
        }
        return d;
    }

    private static int I32(byte[] s, int pos) => BinaryPrimitives.ReadInt32LittleEndian(s.AsSpan(pos));

    private static double FixedPoint(int fp) => (short)(fp >> 16) + (ushort)(fp & 0xFFFF) / 65536.0;

    private static double Modulo(double x, double m)
    {
        double r = x % m;
        return r < 0 ? r + m : r;
    }
}
