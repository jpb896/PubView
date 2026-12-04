// SPDX-License-Identifier: MIT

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
    public PubFormat Format { get; private set; }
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

    /// <summary>Reads the Quill stream and attaches each story to the shapes whose TextId refers to it.</summary>
    private void AttachText()
    {
        var quill = Root.ReadStream(QuillContentsPath);
        if (quill == null)
        {
            if (Document.ShapesBySeqNum.Values.Any(s => s.TextId.HasValue))
                Document.Warnings.Add("No Quill text stream found; text frames will be empty.");
            return;
        }

        foreach (var (id, story) in PubQuillReader.Read(quill, Document.Warnings))
            Document.Stories[id] = story;

        foreach (var shape in Document.ShapesBySeqNum.Values)
        {
            if (shape.TextId is uint id && Document.Stories.TryGetValue(id, out var story))
            {
                shape.Story = story;
                shape.Text = story.PlainText;
            }
        }
    }

    private void ParseStructure()
    {
        var contents = Root.ReadStream(ContentsPath)!;
        Format = PubContentsReader.DetectFormat(contents);

        switch (Format)
        {
            case PubFormat.Modern:
                try
                {
                    Chunks = PubContentsReader.ReadDirectory(contents);
                    Document = PubContentsReader.Build(contents, Chunks, Root.ReadStream(EscherStreamPath));
                    AttachText();
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IndexOutOfRangeException)
                {
                    // The file stays loadable and round-trippable even if the structure could not be read.
                    Document = new PubDocument { Format = Format };
                    Document.Warnings.Add("Could not read document structure: " + ex.Message);
                }
                break;

            case PubFormat.Legacy:
                Document = new PubDocument { Format = Format };
                Document.Warnings.Add("Publisher 97/98/2000 files (Contents version 0x22) are not supported yet.");
                break;

            default:
                Document = new PubDocument { Format = Format };
                Document.Warnings.Add("Unrecognised Contents header; not a Publisher file this library understands.");
                break;
        }
    }
}
