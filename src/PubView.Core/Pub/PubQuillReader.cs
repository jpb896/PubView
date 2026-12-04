// SPDX-License-Identifier: MPL-2.0

using System.Buffers.Binary;
using System.Text;

namespace PubView.Core.Pub;

/// <summary>
/// Reads the Quill text stream (<c>Quill/QuillSub/CONTENTS</c>) into <see cref="PubStory"/> objects.
/// Chunk layout, field meanings and the style-combination rules (bold/italic toggle against the default style,
/// font and colour fallbacks) are translated from libmspub's MSPUBParser::parseQuill and related methods (MPL-2.0).
///
/// Stream layout: a linked list of chunk references starts at 0x18; each reference names a chunk (TEXT, STRS, SYID,
/// FDPC, FDPP, STSH, FONT, "PL  "). All stories share one UTF-16LE TEXT chunk; STRS gives each story's length in
/// characters and SYID the text id each story belongs to. FDPC/FDPP hold character/paragraph formatting, keyed by
/// the absolute stream offset where each formatted range ends.
/// </summary>
public static class PubQuillReader
{
    private sealed record ChunkRef(string Name, int Id, int Offset, int Length);

    private sealed class CharStyle
    {
        public bool Bold, Italic;
        public double? SizePt;
        public int? FontIndex;
        public int? ColorIndex;
    }

    private sealed class ParaStyle
    {
        public PubAlignment Alignment;
        public int? DefaultCharStyle;
    }

    /// <summary>Reads all stories. Never throws for malformed data; problems are added to <paramref name="warnings"/>.</summary>
    public static Dictionary<uint, PubStory> Read(byte[] q, List<string>? warnings = null)
    {
        var result = new Dictionary<uint, PubStory>();
        try
        {
            ReadCore(q, result, warnings);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IndexOutOfRangeException or OverflowException)
        {
            warnings?.Add("Could not read Quill text: " + ex.Message);
        }
        return result;
    }

    private static void ReadCore(byte[] q, Dictionary<uint, PubStory> result, List<string>? warnings)
    {
        var chunks = ReadChunkRefs(q);

        ChunkRef? text = null;
        var lengths = new List<int>();
        var ids = new List<uint>();
        var fonts = new List<string>();
        var colors = new List<int?>();
        var defaultChars = new List<CharStyle>();
        var defaultParas = new List<ParaStyle>();
        var spans = new List<(int end, CharStyle style)>();   // end = absolute byte offset in the Quill stream
        var paras = new List<(int end, ParaStyle style)>();
        int stshSeen = 0;
        bool haveStrs = false, haveSyid = false;

        foreach (var c in chunks)
        {
            switch (c.Name)
            {
                case "TEXT": text = c; break;
                case "STRS":
                {
                    uint n = U32(q, c.Offset);
                    int pos = c.Offset + 4 + (int)U32(q, c.Offset + 4);
                    CheckCount(q, pos, n, 4);
                    for (uint i = 0; i < n; i++, pos += 4) lengths.Add((int)U32(q, pos));
                    haveStrs = true;
                    break;
                }
                case "SYID":
                {
                    uint n = U32(q, c.Offset + 4);
                    int pos = c.Offset + 8;
                    CheckCount(q, pos, n, 4);
                    for (uint i = 0; i < n; i++, pos += 4) ids.Add(U32(q, pos));
                    haveSyid = true;
                    break;
                }
                case "PL  ": ReadColors(q, c.Offset, colors); break;
                case "FONT": ReadFonts(q, c.Offset, fonts); break;
                case "FDPC":
                    foreach (var (end, off) in ReadFormattingIndex(q, c)) spans.Add((end, ReadCharStyle(q, off)));
                    break;
                case "FDPP":
                    foreach (var (end, off) in ReadFormattingIndex(q, c)) paras.Add((end, ReadParaStyle(q, off)));
                    break;
                case "STSH":
                    // libmspub only uses the second STSH chunk (the one holding the default styles).
                    if (stshSeen++ == 1) ReadDefaultStyles(q, c, defaultChars, defaultParas);
                    break;
            }
        }

        if (text == null || !haveStrs || !haveSyid)
        {
            if (chunks.Count > 0) warnings?.Add("Quill stream is missing TEXT, STRS or SYID; no text was read.");
            return;
        }

        int textStart = text.Offset;
        int textBytes = Math.Max(0, Math.Min(text.Length, q.Length - textStart));
        int totalChars = textBytes / 2;

        spans.Sort((a, b) => a.end.CompareTo(b.end));
        paras.Sort((a, b) => a.end.CompareTo(b.end));
        // Convert absolute end offsets to an exclusive end character index within TEXT.
        int EndChar(int absEnd) => (Math.Max(0, absEnd - textStart) + 1) / 2;

        int spanPtr = 0, paraPtr = 0;
        int storyStart = 0;
        for (int j = 0; j < ids.Count && j < lengths.Count; j++)
        {
            int storyEnd = Math.Min(storyStart + lengths[j], totalChars);
            var story = new PubStory { TextId = ids[j] };
            PubParagraph? para = null;
            PubTextRun? run = null;
            CharStyle? runSpanStyle = null;
            var sb = new StringBuilder();

            void FlushRun()
            {
                if (run != null) { run.Text = sb.ToString(); sb.Clear(); }
                run = null;
            }

            for (int c = storyStart; c < storyEnd; c++)
            {
                while (spanPtr < spans.Count && EndChar(spans[spanPtr].end) <= c) spanPtr++;
                while (paraPtr < paras.Count && EndChar(paras[paraPtr].end) <= c) paraPtr++;
                var spanStyle = spanPtr < spans.Count ? spans[spanPtr].style : null;
                var paraStyle = paraPtr < paras.Count ? paras[paraPtr].style : null;

                char ch = (char)BinaryPrimitives.ReadUInt16LittleEndian(q.AsSpan(textStart + 2 * c));

                if (para == null)
                {
                    para = new PubParagraph { Alignment = paraStyle?.Alignment ?? PubAlignment.Left };
                    story.Paragraphs.Add(para);
                    runSpanStyle = null;
                }

                if (ch == '\r')
                {
                    FlushRun();
                    para = null;
                    continue;
                }
                if (ch == '\u0007' || ch == '\0') continue;
                if (ch == '\u000B') ch = '\n';

                if (run == null || !ReferenceEquals(runSpanStyle, spanStyle))
                {
                    FlushRun();
                    run = Resolve(spanStyle, paraStyle, defaultChars, fonts, colors);
                    runSpanStyle = spanStyle;
                    para.Runs.Add(run);
                }
                sb.Append(ch);
            }
            FlushRun();
            result[story.TextId] = story;
            storyStart = storyEnd;
        }
    }

    // ---------------------------------------------------------------- chunk list

    private static List<ChunkRef> ReadChunkRefs(byte[] q)
    {
        var list = new List<ChunkRef>();
        var seen = new HashSet<uint>();
        uint listOffset = 0x18;
        while (listOffset != 0xFFFFFFFF)
        {
            if (listOffset > int.MaxValue || listOffset + 8 > q.Length) break;
            int count = U16(q, (int)listOffset + 2);
            uint next = U32(q, (int)listOffset + 4);
            int pos = (int)listOffset + 8;
            for (int i = 0; i < count && pos + 24 <= q.Length; i++, pos += 24)
            {
                string name = Encoding.ASCII.GetString(q, pos + 2, 4);
                int id = U16(q, pos + 6);
                uint offset = U32(q, pos + 16);
                uint length = U32(q, pos + 20);
                if (offset > q.Length) continue;
                list.Add(new ChunkRef(name, id, (int)offset, (int)Math.Min(length, int.MaxValue)));
            }
            if (!seen.Add(next)) break; // cycle in a broken file
            listOffset = next;
        }
        return list;
    }

    // ---------------------------------------------------------------- tables

    private static void ReadFonts(byte[] q, int offset, List<string> fonts)
    {
        uint n = U32(q, offset + 4);
        int pos = offset + 8 + 12 + 4 * (int)Math.Min(n, (uint)q.Length);
        for (uint i = 0; i < n && pos + 2 <= q.Length; i++)
        {
            int nameLength = U16(q, pos);
            pos += 2;
            if (nameLength > 0)
            {
                if (pos + nameLength * 2 > q.Length) break;
                fonts.Add(Encoding.Unicode.GetString(q, pos, nameLength * 2));
                pos += nameLength * 2;
            }
            pos += 4;
        }
    }

    private static void ReadColors(byte[] q, int offset, List<int?> colors)
    {
        uint n = U32(q, offset);
        int pos = offset + 4 + 8;
        for (uint i = 0; i < n && pos + 4 <= q.Length; i++)
        {
            uint len = U32(q, pos);
            if (len < 4) break;
            int end = (int)Math.Min((long)pos + len, q.Length);
            foreach (var b in PubBlockReader.ReadBlocks(q, pos + 4, end, out _))
            {
                if (b.Id != PubBlockIds.QuillPaletteColor) continue;
                uint c = b.Value;
                // Type 0x08 refers to the document palette, which is not read yet.
                colors.Add(((c >> 24) & 0xFF) == 0x08
                    ? null
                    : (int)(((c & 0xFF) << 16) | (c & 0xFF00) | ((c >> 16) & 0xFF)));
            }
            pos = end;
        }
    }

    /// <summary>FDPC / FDPP: U16 count, 6 bytes skipped, U32 end offsets[count], U16 style offsets[count] (from chunk start).</summary>
    private static List<(int end, int styleOffset)> ReadFormattingIndex(byte[] q, ChunkRef c)
    {
        int n = U16(q, c.Offset);
        int pos = c.Offset + 2 + 6;
        CheckCount(q, pos, (uint)n, 6);
        var list = new List<(int, int)>(n);
        for (int i = 0; i < n; i++)
        {
            int end = (int)U32(q, pos + 4 * i);
            int off = U16(q, pos + 4 * n + 2 * i);
            list.Add((end, c.Offset + off));
        }
        return list;
    }

    private static void ReadDefaultStyles(byte[] q, ChunkRef c, List<CharStyle> chars, List<ParaStyle> paras)
    {
        uint n = U32(q, c.Offset + 4);
        int table = c.Offset + 20;
        CheckCount(q, table, n, 4);
        for (int i = 0; i < n; i++)
        {
            int at = c.Offset + 20 + (int)U32(q, table + 4 * i) + 2; // each entry has a leading U16
            // Even entries are character styles, odd entries paragraph styles.
            if (i % 2 == 0) chars.Add(ReadCharStyle(q, at));
            else paras.Add(ReadParaStyle(q, at));
        }
    }

    // ---------------------------------------------------------------- styles

    private static List<PubBlock> StyleBlocks(byte[] q, int pos)
    {
        uint len = U32(q, pos);
        if (len < 4) return new List<PubBlock>();
        int end = (int)Math.Min((long)pos + len, q.Length);
        return PubBlockReader.ReadBlocks(q, pos + 4, end, out _);
    }

    private static CharStyle ReadCharStyle(byte[] q, int pos)
    {
        var style = new CharStyle();
        foreach (var b in StyleBlocks(q, pos))
        {
            switch (b.Id)
            {
                case PubBlockIds.QuillBold: style.Bold = true; break;
                case PubBlockIds.QuillItalic: style.Italic = true; break;
                case PubBlockIds.QuillTextSize:
                    if (b.Value != 0) style.SizePt = b.Value * 72.0 / Emu.PerInch;
                    break;
                case PubBlockIds.QuillBareColorIndex:
                    style.ColorIndex = (int)b.Value;
                    break;
                case PubBlockIds.QuillColorIndexContainer when b.IsVariableLength:
                    foreach (var sub in PubBlockReader.ReadChildren(b))
                        if (sub.Id == PubBlockIds.QuillColorIndex) { style.ColorIndex = (int)sub.Value; break; }
                    break;
                case PubBlockIds.QuillFontIndexContainer when b.IsVariableLength:
                    foreach (var sub in PubBlockReader.ReadChildren(b))
                    {
                        if (!sub.IsContainer) continue;
                        var first = PubBlockReader.ReadChildren(sub).FirstOrDefault();
                        if (first != null) style.FontIndex = (int)first.Value;
                        break;
                    }
                    break;
            }
        }
        return style;
    }

    private static ParaStyle ReadParaStyle(byte[] q, int pos)
    {
        var style = new ParaStyle();
        foreach (var b in StyleBlocks(q, pos))
        {
            switch (b.Id)
            {
                case PubBlockIds.QuillParagraphAlignment:
                    // libmspub's Alignment enum: LEFT 0, RIGHT 1, CENTER 2, JUSTIFY 6.
                    style.Alignment = (b.Value & 0xFF) switch
                    {
                        1 => PubAlignment.Right,
                        2 => PubAlignment.Center,
                        6 => PubAlignment.Justify,
                        _ => PubAlignment.Left,
                    };
                    break;
                case PubBlockIds.QuillParagraphDefaultCharStyle:
                    style.DefaultCharStyle = (int)b.Value;
                    break;
            }
        }
        return style;
    }

    /// <summary>
    /// Combines a span's style with the paragraph's default character style like libmspub's getCharStyleProps:
    /// bold and italic toggle against the default, size/colour/font fall back to the default, then to the first font.
    /// </summary>
    private static PubTextRun Resolve(CharStyle? span, ParaStyle? para, List<CharStyle> defaults,
        List<string> fonts, List<int?> colors)
    {
        int defIndex = para?.DefaultCharStyle ?? 0;
        var def = defIndex >= 0 && defIndex < defaults.Count ? defaults[defIndex] : new CharStyle();
        span ??= new CharStyle();

        var run = new PubTextRun
        {
            Bold = span.Bold ^ def.Bold,
            Italic = span.Italic ^ def.Italic,
            SizePt = span.SizePt ?? def.SizePt,
        };

        int? color = span.ColorIndex ?? def.ColorIndex;
        if (color is >= 0 && color < colors.Count) run.ColorRgb = colors[color.Value];

        int? font = span.FontIndex ?? def.FontIndex;
        if (font is >= 0 && font < fonts.Count) run.FontName = fonts[font.Value];
        else if (fonts.Count > 0) run.FontName = fonts[0];
        return run;
    }

    // ---------------------------------------------------------------- primitives

    private static int U16(byte[] q, int pos) => BinaryPrimitives.ReadUInt16LittleEndian(q.AsSpan(pos));
    private static uint U32(byte[] q, int pos) => BinaryPrimitives.ReadUInt32LittleEndian(q.AsSpan(pos));

    private static void CheckCount(byte[] q, int pos, uint count, int bytesEach)
    {
        if (pos < 0 || (long)pos + (long)count * bytesEach > q.Length)
            throw new InvalidDataException("Quill table extends past the end of the stream.");
    }
}
