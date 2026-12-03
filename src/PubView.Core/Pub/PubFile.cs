using System.Buffers.Binary;
using PubView.Core.Cfb;

namespace PubView.Core.Pub;

/// <summary>
/// A loaded .pub file. Keeps the full compound-file tree so that every stream the library does not understand
/// (Escher drawing data, images, summary info, Quill text) is written back byte-for-byte on save.
/// </summary>
public sealed class PubFile
{
    // Stream paths (as used by libmspub).
    public const string ContentsPath = "Contents";
    public const string QuillContentsPath = "Quill/QuillSub/CONTENTS";
    public const string EscherStreamPath = "Escher/EscherStm";
    public const string EscherDelayPath = "Escher/EscherDelayStm";

    public CfbEntry Root { get; }
    public PubDocument Document { get; private set; } = new();
    public IReadOnlyList<PubChunk> Chunks { get; private set; } = Array.Empty<PubChunk>();

    /// <summary>True once <see cref="Document"/> was edited and differs from what was loaded.</summary>
    public bool IsDirty { get; private set; }

    private PubFile(CfbEntry root) => Root = root;

    public static PubFile Load(byte[] bytes)
    {
        var root = CompoundFile.Read(bytes);
        if (root.FindPath(ContentsPath) is not { IsStream: true })
            throw new InvalidDataException("Compound file has no 'Contents' stream; not a Publisher document.");

        var file = new PubFile(root);
        file.ParseStructure();
        return file;
    }

    public static PubFile Load(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Load(ms.ToArray());
    }

    public static PubFile CreateEmptyForTesting() => new(new CfbEntry { Name = "Root Entry", Type = CfbEntryType.Root });

    /// <summary>
    /// Serialises the file. Streams that were not modified are written unchanged (lossless container round trip).
    /// Throws if the model was edited: writing model edits back into the Quill/Escher/Contents streams is not
    /// implemented yet, and silently dropping edits would lose the user's work.
    /// </summary>
    public byte[] Save()
    {
        if (IsDirty)
            throw new NotSupportedException(
                "Model edits cannot be written back to the PUB streams yet (see docs/ROADMAP.md).");
        return CompoundFile.Write(Root);
    }

    public void Save(Stream output)
    {
        var bytes = Save();
        output.Write(bytes, 0, bytes.Length);
    }

    public void MarkDirty() => IsDirty = true;

    // ------------------------------------------------------------------ parsing

    private void ParseStructure()
    {
        var contents = Root.ReadStream(ContentsPath)!;
        Chunks = ReadChunkDirectory(contents);

        // Page/shape interpretation needs PubBlockIds to be configured. Until then the file is still fully
        // loadable and round-trippable; Document simply has no pages.
        var doc = new PubDocument();
        // TODO: DOCUMENT chunk -> page size; PAGE chunks -> shape sequence numbers; SHAPE chunks -> bounds;
        //       Quill CONTENTS -> text; Escher -> geometry and pictures.
        Document = doc;
    }

    /// <summary>
    /// Reads the chunk directory. The Contents stream stores a U32 at offset 0x1A pointing to a trailer; the
    /// trailer begins with a U32 length followed by blocks, one of which is the TRAILER_DIRECTORY listing chunks.
    /// </summary>
    private static List<PubChunk> ReadChunkDirectory(byte[] contents)
    {
        var chunks = new List<PubChunk>();
        if (contents.Length < 0x1E) return chunks;

        int trailerOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(contents.AsSpan(0x1A));
        if (trailerOffset <= 0 || trailerOffset + 4 > contents.Length) return chunks;
        int trailerLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(contents.AsSpan(trailerOffset));
        int blocksStart = trailerOffset + 4;
        int blocksEnd = Math.Min(blocksStart + trailerLength, contents.Length);

        var top = PubBlockReader.ReadBlocks(contents, blocksStart, blocksEnd, out _);
        var directory = top.FirstOrDefault(b => b.Type == PubBlockTypes.TrailerDirectory);
        if (directory == null || !PubBlockIds.DirectoryConfigured) return chunks;

        var offsets = new List<(PubChunkType type, int offset, uint parent)>();
        foreach (var entry in PubBlockReader.ReadChildren(directory))
        {
            if (!entry.IsContainer) continue;
            ushort? type = null; int? offset = null; uint parent = 0;
            foreach (var field in PubBlockReader.ReadChildren(entry))
            {
                if (field.Id == PubBlockIds.ChunkType) type = (ushort)field.AsUInt32();
                else if (field.Id == PubBlockIds.ChunkOffset) offset = (int)field.AsUInt32();
                else if (field.Id == PubBlockIds.ChunkParentSeqNum) parent = field.AsUInt32();
            }
            if (type.HasValue && offset.HasValue)
                offsets.Add(((PubChunkType)type.Value, offset.Value, parent));
        }

        // A chunk ends where the next one (by offset) begins; the last ends at the trailer.
        var ordered = offsets.Select((o, i) => (o, i)).OrderBy(x => x.o.offset).ToList();
        var ends = new Dictionary<int, int>();
        for (int k = 0; k < ordered.Count; k++)
            ends[ordered[k].i] = k + 1 < ordered.Count ? ordered[k + 1].o.offset : trailerOffset;

        for (int i = 0; i < offsets.Count; i++)
            chunks.Add(new PubChunk(i, offsets[i].type, offsets[i].offset, ends[i], offsets[i].parent));
        return chunks;
    }
}
