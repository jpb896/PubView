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

/// <summary>A positioned object on a page. Geometry is in EMU, origin top-left of the page.</summary>
public class PubShape
{
    public uint SeqNum { get; init; }
    public PubShapeKind Kind { get; set; }
    public PubRect Bounds { get; set; }
    public uint? TextId { get; set; }

    /// <summary>Plain text of the story attached to this shape, if any.</summary>
    public string? Text { get; set; }
}

public sealed class PubPage
{
    public int Index { get; init; }
    public List<PubShape> Shapes { get; } = new();
}

public sealed class PubDocument
{
    /// <summary>Page size in EMU.</summary>
    public long PageWidth { get; set; } = 7772400;   // 8.5 in
    public long PageHeight { get; set; } = 10058400; // 11 in
    public List<PubPage> Pages { get; } = new();
    public string? Title { get; set; }
}
