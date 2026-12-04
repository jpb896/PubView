// SPDX-License-Identifier: MIT

namespace PubView.Core.Pub;

/// <summary>1 inch = 914400 EMU.</summary>
public static class Emu
{
    public const double PerInch = 914400.0;
    public static double ToDips(long emu) => emu / PerInch * 96.0;
    public static long FromDips(double dips) => (long)Math.Round(dips / 96.0 * PerInch);
}

public struct PubRect
{
    public long X, Y, Width, Height;
    public PubRect(long x, long y, long w, long h) { X = x; Y = y; Width = w; Height = h; }
    public bool Contains(long px, long py) => px >= X && px <= X + Width && py >= Y && py <= Y + Height;
}

public enum PubShapeKind { Unknown, TextBox, Picture, Rectangle, Ellipse, Line, Table, Group }

/// <summary>Which generation of the .pub format a file uses (byte 2 of the Contents stream).</summary>
public enum PubFormat
{
    Unknown,
    /// <summary>Publisher 97/98/2000 (0x22). Different structure; recognised but not parsed yet.</summary>
    Legacy,
    /// <summary>Publisher 2002 and later (0x2C), including current versions.</summary>
    Modern,
}

/// <summary>A positioned object on a page. Geometry is in EMU, origin top-left of the page.</summary>
public class PubShape
{
    /// <summary>Directory sequence number shared by the SHAPE chunk, page shape lists and Escher data.</summary>
    public uint SeqNum { get; init; }
    public PubChunkType ChunkType { get; set; }
    public PubShapeKind Kind { get; set; }

    /// <summary>Absolute bounds from the Escher client/child anchor, after group scaling and 90-degree swaps.</summary>
    public PubRect Bounds { get; set; }
    public bool HasBounds { get; set; }

    /// <summary>Size stored in the SHAPE chunk (EMU); often equals Bounds.Width/Height.</summary>
    public long ContentsWidth { get; set; }
    public long ContentsHeight { get; set; }

    public bool IsGroupLeader { get; set; }
    public double RotationDegrees { get; set; }
    public bool FlipHorizontal { get; set; }
    public bool FlipVertical { get; set; }
    public int EscherShapeType { get; set; }

    /// <summary>1-based index into the Escher BLIP store for picture shapes.</summary>
    public uint? PictureId { get; set; }

    public uint? TextId { get; set; }

    /// <summary>Plain text of the story attached to this shape, if any (paragraphs joined with '\n').</summary>
    public string? Text { get; set; }

    /// <summary>Formatted text read from the Quill stream. Set to null when <see cref="Text"/> is edited.</summary>
    public PubStory? Story { get; set; }
}

public enum PubAlignment { Left, Right, Center, Justify }

/// <summary>A run of characters with uniform formatting. Null properties mean "not specified in the file".</summary>
public sealed class PubTextRun
{
    public string Text { get; set; } = "";
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public double? SizePt { get; set; }
    public string? FontName { get; set; }

    /// <summary>0xRRGGBB, or null when unspecified or when it refers to the document palette (not resolved yet).</summary>
    public int? ColorRgb { get; set; }
}

public sealed class PubParagraph
{
    public PubAlignment Alignment { get; set; }
    public List<PubTextRun> Runs { get; } = new();
    public string Text => string.Concat(Runs.Select(r => r.Text));
}

/// <summary>One text story (the content of a text frame), identified by the id a SHAPE chunk refers to.</summary>
public sealed class PubStory
{
    public uint TextId { get; init; }
    public List<PubParagraph> Paragraphs { get; } = new();
    public string PlainText => string.Join("\n", Paragraphs.Select(p => p.Text));
}

public sealed class PubPage
{
    /// <summary>Directory sequence number of the PAGE chunk.</summary>
    public int SeqNum { get; init; }
    public int Index { get; init; }
    public uint AppliedMasterSeqNum { get; set; }
    public List<PubShape> Shapes { get; } = new();
}

public sealed class PubDocument
{
    /// <summary>Page size in EMU.</summary>
    public long PageWidth { get; set; } = 7772400;   // 8.5 in
    public long PageHeight { get; set; } = 10058400; // 11 in
    public PubFormat Format { get; set; }
    public List<PubPage> Pages { get; } = new();

    /// <summary>All shapes by sequence number, including master-page and off-page shapes.</summary>
    public Dictionary<uint, PubShape> ShapesBySeqNum { get; } = new();

    /// <summary>Text stories from the Quill stream by text id.</summary>
    public Dictionary<uint, PubStory> Stories { get; } = new();

    /// <summary>Human-readable notes about anything that could not be read.</summary>
    public List<string> Warnings { get; } = new();
}
