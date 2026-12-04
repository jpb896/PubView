// SPDX-License-Identifier: MPL-2.0

using System.Buffers.Binary;

namespace PubView.Core.Pub;

/// <summary>
/// Reads the Contents stream of a Publisher 2002+ file: the chunk directory in the trailer, then the DOCUMENT,
/// PAGE and SHAPE chunks. Combined with Escher geometry this yields pages and positioned shapes.
/// </summary>
internal static class PubContentsReader
{
    /// <summary>Sequence numbers libmspub treats as dummy pages rather than real ones.</summary>
    private static readonly HashSet<int> DummyPageSeqNums = new() { 0x10D, 0x110, 0x113, 0x117 };

    public static PubFormat DetectFormat(byte[] contents)
    {
        if (contents.Length < 4 || contents[0] != 0xE8 || contents[1] != 0xAC || contents[3] != 0x00)
            return PubFormat.Unknown;
        return contents[2] switch
        {
            0x2C => PubFormat.Modern,
            0x22 => PubFormat.Legacy,
            _ => PubFormat.Unknown,
        };
    }

    /// <summary>
    /// The Contents stream stores a U32 at 0x1A pointing to a trailer (U32 length counted from the trailer's
    /// first byte, then blocks); one of those blocks is the TRAILER_DIRECTORY listing every chunk.
    /// </summary>
    public static List<PubChunk> ReadDirectory(byte[] contents)
    {
        var chunks = new List<PubChunk>();
        if (contents.Length < 0x1E) return chunks;

        long trailerOffset = BinaryPrimitives.ReadUInt32LittleEndian(contents.AsSpan(0x1A));
        if (trailerOffset <= 0 || trailerOffset + 4 > contents.Length) return chunks;
        long trailerLength = BinaryPrimitives.ReadUInt32LittleEndian(contents.AsSpan((int)trailerOffset));
        int end = (int)Math.Min(trailerOffset + trailerLength, contents.Length);

        var top = PubBlockReader.ReadBlocks(contents, (int)trailerOffset + 4, end, out _);
        var directory = top.FirstOrDefault(b => b.Type == PubBlockTypes.TrailerDirectory);
        if (directory == null) return chunks;

        int seq = 0; // every directory entry counts, recognised or not
        foreach (var entry in PubBlockReader.ReadChildren(directory))
        {
            if (entry.IsContainer)
            {
                ushort? type = null;
                int? offset = null;
                uint parent = 0;
                foreach (var f in PubBlockReader.ReadChildren(entry))
                {
                    if (f.Id == PubBlockIds.ChunkType) type = (ushort)f.Value;
                    else if (f.Id == PubBlockIds.ChunkOffset) offset = (int)f.Value;
                    else if (f.Id == PubBlockIds.ChunkParentSeqNum) parent = f.Value;
                }
                if (type.HasValue && offset.HasValue)
                {
                    var t = Enum.IsDefined(typeof(PubChunkType), type.Value) ? (PubChunkType)type.Value : PubChunkType.Unknown;
                    chunks.Add(new PubChunk(seq, t, offset.Value, parent));
                }
            }
            seq++;
        }
        return chunks;
    }

    public static PubDocument Build(byte[] contents, IReadOnlyList<PubChunk> chunks, byte[]? escherStream)
    {
        var doc = new PubDocument { Format = PubFormat.Modern };

        var documentChunk = chunks.FirstOrDefault(c => c.Type == PubChunkType.Document);
        if (documentChunk == null)
        {
            doc.Warnings.Add("No DOCUMENT chunk found in the chunk directory.");
            return doc;
        }

        // --- DOCUMENT: page size and page order.
        var pageOrder = new List<int>();
        foreach (var b in PubBlockReader.ReadChunkBlocks(contents, documentChunk.Offset))
        {
            if (!b.IsVariableLength) continue;
            if (b.Id == PubBlockIds.DocumentSize)
            {
                foreach (var s in PubBlockReader.ReadChildren(b))
                {
                    if (s.Id == PubBlockIds.DocumentWidth && s.Value > 0) doc.PageWidth = s.Value;
                    else if (s.Id == PubBlockIds.DocumentHeight && s.Value > 0) doc.PageHeight = s.Value;
                }
            }
            else if (b.Id == PubBlockIds.DocumentPageList)
            {
                foreach (var s in PubBlockReader.ReadChildren(b))
                    if (s.Id == 0) pageOrder.Add((int)s.Value);
            }
        }

        // --- SHAPE-like chunks.
        foreach (var chunk in chunks)
        {
            if (chunk.Type is not (PubChunkType.Shape or PubChunkType.AltShape or PubChunkType.Group
                or PubChunkType.Logo or PubChunkType.Table))
                continue;

            var shape = new PubShape
            {
                SeqNum = (uint)chunk.SeqNum,
                ChunkType = chunk.Type,
                Kind = chunk.Type switch
                {
                    PubChunkType.Group or PubChunkType.Logo => PubShapeKind.Group,
                    PubChunkType.Table => PubShapeKind.Table,
                    _ => PubShapeKind.Unknown,
                },
            };
            foreach (var b in PubBlockReader.ReadChunkBlocks(contents, chunk.Offset))
            {
                if (b.Id == PubBlockIds.ShapeWidth) shape.ContentsWidth = b.Value;
                else if (b.Id == PubBlockIds.ShapeHeight) shape.ContentsHeight = b.Value;
                else if (b.Id == PubBlockIds.ShapeTextId) shape.TextId = b.Value;
            }
            doc.ShapesBySeqNum[shape.SeqNum] = shape;
        }

        // --- Escher geometry, in paint order.
        var paintOrder = new Dictionary<uint, int>();
        if (escherStream == null)
        {
            doc.Warnings.Add("No Escher/EscherStm stream: shapes have no positions.");
        }
        else
        {
            var infos = PubEscherReader.Read(escherStream);
            for (int i = 0; i < infos.Count; i++)
            {
                var info = infos[i];
                if (!doc.ShapesBySeqNum.TryGetValue(info.SeqNum, out var shape))
                {
                    shape = new PubShape { SeqNum = info.SeqNum };
                    doc.ShapesBySeqNum[info.SeqNum] = shape;
                }
                paintOrder.TryAdd(info.SeqNum, i);
                shape.EscherShapeType = info.ShapeType;
                shape.IsGroupLeader = info.IsGroupLeader;
                shape.FlipHorizontal = info.FlipH;
                shape.FlipVertical = info.FlipV;
                shape.RotationDegrees = info.Rotation;
                shape.PictureId = info.PictureId;
                if (info.HasBounds)
                {
                    shape.HasBounds = true;
                    shape.Bounds = new PubRect(info.Xs, info.Ys, info.Xe - info.Xs, info.Ye - info.Ys);
                }
                shape.Kind = ClassifyShape(shape);
            }
        }

        // --- PAGE chunks.
        var pageInfos = new Dictionary<int, (List<uint> shapes, bool isMaster, uint appliedMaster)>();
        foreach (var chunk in chunks.Where(c => c.Type == PubChunkType.Page))
        {
            var shapeSeqs = new List<uint>();
            bool isMaster = false;
            uint applied = 0;
            foreach (var b in PubBlockReader.ReadChunkBlocks(contents, chunk.Offset))
            {
                if (b.Id == PubBlockIds.PageShapes && b.IsVariableLength)
                {
                    foreach (var s in PubBlockReader.ReadChildren(b))
                        if (s.Type == PubBlockTypes.ShapeSeqNum) shapeSeqs.Add(s.Value);
                }
                else if (b.Id == PubBlockIds.ThisMasterName && b.Type == PubBlockTypes.StringContainer)
                {
                    foreach (byte ch in b.StringBytes)
                        if (ch != 0) { isMaster = true; break; }
                }
                else if (b.Id == PubBlockIds.AppliedMasterName && !b.IsVariableLength)
                {
                    applied = b.Value;
                }
            }
            pageInfos[chunk.SeqNum] = (shapeSeqs, isMaster, applied);
        }

        // Page order: the document's page list, else directory order. Dummy and master pages are not shown.
        var orderedSeqs = pageOrder.Where(pageInfos.ContainsKey).ToList();
        if (orderedSeqs.Count == 0) orderedSeqs = pageInfos.Keys.OrderBy(k => k).ToList();

        int index = 0;
        foreach (int seq in orderedSeqs)
        {
            if (DummyPageSeqNums.Contains(seq)) continue;
            var (shapeSeqs, isMaster, applied) = pageInfos[seq];
            if (isMaster) continue;

            var page = new PubPage { SeqNum = seq, Index = index++, AppliedMasterSeqNum = applied };
            foreach (uint s in shapeSeqs.OrderBy(q => paintOrder.TryGetValue(q, out int o) ? o : int.MaxValue))
                if (doc.ShapesBySeqNum.TryGetValue(s, out var shape))
                    page.Shapes.Add(shape);
            doc.Pages.Add(page);
        }

        if (doc.Pages.Count == 0) doc.Warnings.Add("No pages were found.");
        return doc;
    }

    // MSOSPT shape types from [MS-ODRAW]: 1 rectangle, 2 rounded rectangle, 3 ellipse, 20 line, 75 picture frame, 202 text box.
    private static PubShapeKind ClassifyShape(PubShape s)
    {
        if (s.IsGroupLeader) return PubShapeKind.Group;
        if (s.ChunkType == PubChunkType.Table) return PubShapeKind.Table;
        if (s.PictureId.HasValue || s.EscherShapeType == 75) return PubShapeKind.Picture;
        if (s.TextId.HasValue || s.EscherShapeType == 202) return PubShapeKind.TextBox;
        return s.EscherShapeType switch
        {
            3 => PubShapeKind.Ellipse,
            20 => PubShapeKind.Line,
            1 or 2 => PubShapeKind.Rectangle,
            _ => PubShapeKind.Unknown,
        };
    }
}
