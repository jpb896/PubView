// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Text;

namespace PubView.Core.Cfb;

/// <summary>
/// Reader and writer for the OLE Compound File Binary format ([MS-CFB]), version 3 (512-byte sectors).
/// PUB, DOC, XLS and PPT are all stored in this container.
/// </summary>
public static class CompoundFile
{
    private const uint MaxRegSect = 0xFFFFFFFA;
    private const uint DifSect = 0xFFFFFFFC;
    private const uint FatSect = 0xFFFFFFFD;
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint FreeSect = 0xFFFFFFFF;
    private const uint NoStream = 0xFFFFFFFF;

    private static readonly byte[] Signature = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };

    public static bool HasSignature(ReadOnlySpan<byte> file) =>
        file.Length >= 8 && file[..8].SequenceEqual(Signature);

    // ------------------------------------------------------------------ reading

    public static CfbEntry Read(byte[] file)
    {
        if (file.Length < 512 || !HasSignature(file))
            throw new InvalidDataException("Not an OLE compound file.");

        int sectorShift = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(30));
        int miniShift = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(32));
        if (sectorShift != 9 && sectorShift != 12)
            throw new InvalidDataException("Unsupported sector size.");
        int ss = 1 << sectorShift;
        int mss = 1 << miniShift;

        uint numFat = U32(file, 44);
        uint dirStart = U32(file, 48);
        uint miniCutoff = U32(file, 56);
        uint miniFatStart = U32(file, 60);
        uint difatStart = U32(file, 68);

        long SectorOffset(uint sid) => ((long)sid + 1) * ss;

        // Collect FAT sector ids from header DIFAT + DIFAT chain.
        var fatSectors = new List<uint>();
        for (int i = 0; i < 109 && fatSectors.Count < numFat; i++)
        {
            uint v = U32(file, 76 + 4 * i);
            if (v < MaxRegSect) fatSectors.Add(v);
        }
        uint d = difatStart;
        int guard = 0;
        while (d < MaxRegSect && fatSectors.Count < numFat && guard++ < 100000)
        {
            long off = SectorOffset(d);
            int perSector = ss / 4 - 1;
            for (int i = 0; i < perSector && fatSectors.Count < numFat; i++)
            {
                uint v = U32(file, (int)off + 4 * i);
                if (v < MaxRegSect) fatSectors.Add(v);
            }
            d = U32(file, (int)off + 4 * perSector);
        }

        var fat = new List<uint>(fatSectors.Count * (ss / 4));
        foreach (var fs in fatSectors)
        {
            long off = SectorOffset(fs);
            for (int i = 0; i < ss / 4; i++) fat.Add(U32(file, (int)off + 4 * i));
        }

        byte[] ReadChain(uint start, long size = -1)
        {
            var ms = new MemoryStream();
            uint s = start;
            int hops = 0;
            while (s < MaxRegSect && hops++ <= fat.Count)
            {
                long off = SectorOffset(s);
                if (off + ss > file.Length) throw new InvalidDataException("Sector beyond end of file.");
                ms.Write(file, (int)off, ss);
                s = s < fat.Count ? fat[(int)s] : EndOfChain;
            }
            var bytes = ms.ToArray();
            if (size >= 0 && size < bytes.Length) Array.Resize(ref bytes, (int)size);
            return bytes;
        }

        // Directory.
        var dirBytes = ReadChain(dirStart);
        int entryCount = dirBytes.Length / 128;
        var raw = new RawEntry[entryCount];
        for (int i = 0; i < entryCount; i++) raw[i] = ParseEntry(dirBytes, i * 128);

        var root = raw[0];
        byte[] miniStream = root.Start < MaxRegSect ? ReadChain(root.Start, (long)root.Size) : Array.Empty<byte>();

        // Mini FAT.
        var miniFat = new List<uint>();
        if (miniFatStart < MaxRegSect)
        {
            var mf = ReadChain(miniFatStart);
            for (int i = 0; i + 4 <= mf.Length; i += 4) miniFat.Add(U32(mf, i));
        }

        byte[] ReadMini(uint start, long size)
        {
            var ms = new MemoryStream();
            uint s = start;
            int hops = 0;
            while (s < MaxRegSect && hops++ <= miniFat.Count)
            {
                long off = (long)s * mss;
                if (off + mss > miniStream.Length) throw new InvalidDataException("Mini sector beyond mini stream.");
                ms.Write(miniStream, (int)off, mss);
                s = s < miniFat.Count ? miniFat[(int)s] : EndOfChain;
            }
            var bytes = ms.ToArray();
            if (size < bytes.Length) Array.Resize(ref bytes, (int)size);
            return bytes;
        }

        var visited = new HashSet<int>();
        CfbEntry Build(int id)
        {
            var r = raw[id];
            var e = new CfbEntry
            {
                Name = r.Name,
                Type = (CfbEntryType)r.Type,
                Clsid = r.Clsid,
                StateBits = r.State,
                CreationTime = r.Created,
                ModifiedTime = r.Modified,
            };
            if (r.Type == (byte)CfbEntryType.Stream)
            {
                e.Data = r.Size < miniCutoff ? ReadMini(r.Start, (long)r.Size) : ReadChain(r.Start, (long)r.Size);
            }
            if (r.Child != NoStream)
                CollectSiblings(r.Child, e.Children);
            return e;
        }

        void CollectSiblings(uint id, List<CfbEntry> into)
        {
            // In-order walk of the sibling tree.
            var stack = new Stack<uint>();
            uint cur = id;
            while (cur != NoStream || stack.Count > 0)
            {
                while (cur != NoStream && cur < raw.Length && visited.Add((int)cur))
                {
                    stack.Push(cur);
                    cur = raw[cur].Left;
                }
                if (stack.Count == 0) break;
                uint n = stack.Pop();
                into.Add(Build((int)n));
                cur = raw[n].Right;
            }
        }

        return Build(0);
    }

    private readonly record struct RawEntry(
        string Name, byte Type, uint Left, uint Right, uint Child,
        Guid Clsid, uint State, ulong Created, ulong Modified, uint Start, ulong Size);

    private static RawEntry ParseEntry(byte[] b, int o)
    {
        int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o + 64));
        string name = nameLen >= 2 ? Encoding.Unicode.GetString(b, o, Math.Min(nameLen, 64) - 2) : "";
        return new RawEntry(
            name, b[o + 66], U32(b, o + 68), U32(b, o + 72), U32(b, o + 76),
            new Guid(b.AsSpan(o + 80, 16)), U32(b, o + 96),
            BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o + 100)),
            BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o + 108)),
            U32(b, o + 116),
            BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o + 120)));
    }

    // ------------------------------------------------------------------ writing

    public static byte[] Write(CfbEntry root)
    {
        const int ss = 512;
        const int mss = 64;
        const int miniCutoff = 4096;

        // Flatten into directory order: root first, then each storage's children.
        var flat = new List<DirNode>();
        DirNode Add(CfbEntry e)
        {
            var n = new DirNode { Entry = e, Id = flat.Count };
            flat.Add(n);
            return n;
        }
        var rootNode = Add(root);
        rootNode.Entry.Type = CfbEntryType.Root;
        var queue = new Queue<DirNode>();
        queue.Enqueue(rootNode);
        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            var kids = parent.Entry.Children.OrderBy(k => k.Name.Length).ThenBy(k => k.Name.ToUpperInvariant(), StringComparer.Ordinal).ToList();
            var nodes = kids.Select(Add).ToList();
            foreach (var n in nodes) if (n.Entry.Type != CfbEntryType.Stream) queue.Enqueue(n);
            parent.Child = BuildTree(nodes, 0, nodes.Count - 1);
        }

        // Mini stream for small streams.
        var miniStream = new MemoryStream();
        var miniFat = new List<uint>();
        foreach (var n in flat)
        {
            if (n.Entry.Type != CfbEntryType.Stream) continue;
            int len = n.Entry.Data.Length;
            if (len == 0) { n.Start = EndOfChain; continue; }
            if (len < miniCutoff)
            {
                n.Start = (uint)miniFat.Count;
                int count = (len + mss - 1) / mss;
                miniStream.Write(n.Entry.Data);
                miniStream.Write(new byte[count * mss - len]);
                for (int i = 0; i < count; i++) miniFat.Add(i == count - 1 ? EndOfChain : (uint)(miniFat.Count + 1));
                n.IsMini = true;
            }
        }

        // Plan regular sectors: large streams, mini stream, mini FAT, directory, FAT, DIFAT.
        var sectors = new List<byte[]>();
        var fatChains = new List<(uint start, int count)>();

        uint AddBlob(byte[] data)
        {
            if (data.Length == 0) return EndOfChain;
            uint start = (uint)sectors.Count;
            int count = (data.Length + ss - 1) / ss;
            for (int i = 0; i < count; i++)
            {
                var sec = new byte[ss];
                Array.Copy(data, i * ss, sec, 0, Math.Min(ss, data.Length - i * ss));
                sectors.Add(sec);
            }
            fatChains.Add((start, count));
            return start;
        }

        foreach (var n in flat)
            if (n.Entry.Type == CfbEntryType.Stream && !n.IsMini && n.Entry.Data.Length > 0)
                n.Start = AddBlob(n.Entry.Data);

        uint miniStreamStart = AddBlob(miniStream.ToArray());
        rootNode.Start = miniStreamStart;
        rootNode.SizeOverride = (ulong)miniStream.Length;

        // Mini FAT padded to whole sectors; unused slots must read as FREESECT, not as "sector 0".
        int mfEntries = (miniFat.Count + ss / 4 - 1) / (ss / 4) * (ss / 4);
        var mfBytes = new byte[mfEntries * 4];
        for (int i = 0; i < mfEntries; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(mfBytes.AsSpan(i * 4), i < miniFat.Count ? miniFat[i] : FreeSect);
        uint miniFatStart = AddBlob(mfBytes);
        int miniFatSectors = (mfBytes.Length + ss - 1) / ss;

        // Directory (padded to a multiple of 4 entries = one sector).
        int dirEntries = (flat.Count + 3) / 4 * 4;
        var dir = new byte[dirEntries * 128];
        // Directory start is the next sector index; entries are serialised after Start values are final.
        uint dirStart = (uint)sectors.Count;
        for (int i = 0; i < dirEntries; i++)
        {
            if (i < flat.Count) WriteEntry(dir, i * 128, flat[i]);
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(i * 128 + 68), NoStream);
                BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(i * 128 + 72), NoStream);
                BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(i * 128 + 76), NoStream);
            }
        }
        AddBlob(dir);
        int dirSectors = dir.Length / ss;

        // Work out FAT / DIFAT sector counts (they describe themselves).
        int nonFat = sectors.Count;
        int fatCount = 0, difatCount = 0;
        while (true)
        {
            int total = nonFat + fatCount + difatCount;
            int needFat = (total + ss / 4 - 1) / (ss / 4);
            int needDifat = needFat > 109 ? (needFat - 109 + (ss / 4 - 2)) / (ss / 4 - 1) : 0;
            if (needFat == fatCount && needDifat == difatCount) break;
            fatCount = needFat;
            difatCount = needDifat;
        }

        var fat = new uint[fatCount * (ss / 4)];
        Array.Fill(fat, FreeSect);
        foreach (var (start, count) in fatChains)
            for (int i = 0; i < count; i++)
                fat[start + i] = i == count - 1 ? EndOfChain : start + (uint)i + 1;

        uint fatStart = (uint)sectors.Count;
        for (int i = 0; i < fatCount; i++) fat[fatStart + i] = FatSect;
        uint difatStart = difatCount > 0 ? fatStart + (uint)fatCount : EndOfChain;
        for (int i = 0; i < difatCount; i++) fat[fatStart + fatCount + i] = DifSect;

        // Header.
        var header = new byte[ss];
        Signature.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24), 0x003E);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(30), 9);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), 6);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), (uint)fatCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), dirStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(56), miniCutoff);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60), miniFatSectors > 0 ? miniFatStart : EndOfChain);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(64), (uint)miniFatSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(68), difatStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(72), (uint)difatCount);
        for (int i = 0; i < 109; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76 + 4 * i), i < fatCount ? fatStart + (uint)i : FreeSect);

        using var output = new MemoryStream();
        output.Write(header);
        foreach (var s in sectors) output.Write(s);
        var fatBytes = new byte[fat.Length * 4];
        for (int i = 0; i < fat.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(fatBytes.AsSpan(i * 4), fat[i]);
        output.Write(fatBytes);

        // DIFAT sectors: entries beyond the first 109 FAT sectors.
        for (int d = 0; d < difatCount; d++)
        {
            var sec = new byte[ss];
            for (int i = 0; i < ss / 4 - 1; i++)
            {
                int fatIdx = 109 + d * (ss / 4 - 1) + i;
                BinaryPrimitives.WriteUInt32LittleEndian(sec.AsSpan(i * 4), fatIdx < fatCount ? fatStart + (uint)fatIdx : FreeSect);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(sec.AsSpan(ss - 4), d == difatCount - 1 ? EndOfChain : difatStart + (uint)d + 1);
            output.Write(sec);
        }
        return output.ToArray();
    }

    private sealed class DirNode
    {
        public CfbEntry Entry = null!;
        public int Id;
        public uint Left = NoStream, Right = NoStream, Child = NoStream;
        public uint Start = EndOfChain;
        public bool IsMini;
        public ulong? SizeOverride;
    }

    /// <summary>Builds a balanced binary tree over a sorted sibling list; returns the root's directory id.</summary>
    private static uint BuildTree(List<DirNode> nodes, int lo, int hi)
    {
        if (lo > hi) return NoStream;
        int mid = (lo + hi) / 2;
        nodes[mid].Left = BuildTree(nodes, lo, mid - 1);
        nodes[mid].Right = BuildTree(nodes, mid + 1, hi);
        return (uint)nodes[mid].Id;
    }

    private static void WriteEntry(byte[] b, int o, DirNode n)
    {
        var e = n.Entry;
        string name = e.Type == CfbEntryType.Root ? "Root Entry" : e.Name;
        var nameBytes = Encoding.Unicode.GetBytes(name);
        if (nameBytes.Length > 62) throw new InvalidDataException($"Entry name too long: {name}");
        nameBytes.CopyTo(b, o);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(o + 64), (ushort)(nameBytes.Length + 2));
        b[o + 66] = (byte)e.Type;
        b[o + 67] = 1; // black; the tree is balanced but not red-black coloured
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o + 68), n.Left);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o + 72), n.Right);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o + 76), n.Child);
        e.Clsid.TryWriteBytes(b.AsSpan(o + 80, 16));
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o + 96), e.StateBits);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(o + 100), e.CreationTime);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(o + 108), e.ModifiedTime);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o + 116), e.Type == CfbEntryType.Storage ? 0u : n.Start);
        ulong size = n.SizeOverride ?? (e.Type == CfbEntryType.Stream ? (ulong)e.Data.Length : 0UL);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(o + 120), size);
    }

    private static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
}
