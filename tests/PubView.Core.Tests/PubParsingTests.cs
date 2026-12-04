// SPDX-License-Identifier: MIT

using PubView.Core.Cfb;
using PubView.Core.Pub;
using Xunit;

namespace PubView.Core.Tests;

public class BlockReaderTests
{
    [Fact]
    public void VariableLengthBlock_LengthIncludesItsOwnPrefix()
    {
        byte[] data = Blk.Var(0x02, 0x88, Blk.Scalar4(0, 0x70, 7), Blk.Scalar4(0, 0x70, 9));
        var blocks = PubBlockReader.ReadBlocks(data, 0, data.Length, out _);

        var container = Assert.Single(blocks);
        Assert.Equal(data.Length, container.End);
        var children = PubBlockReader.ReadChildren(container);
        Assert.Equal(new uint[] { 7, 9 }, children.Select(c => c.Value).ToArray());
    }

    [Fact]
    public void UnknownBlockType_StopsInsteadOfMisreading()
    {
        byte[] data = new Bytes().U8(1).U8(0xFE).U32(5).ToArray();
        var blocks = PubBlockReader.ReadBlocks(data, 0, data.Length, out int stoppedAt);
        Assert.Empty(blocks);
        Assert.Equal(0, stoppedAt);
    }

    [Fact]
    public void ZeroAndFixedSizeBlocks_AreSkippedCorrectly()
    {
        var data = new Bytes()
            .U8(1).U8(0x78)                         // dummy, no payload
            .U8(2).U8(0x28).Raw(new byte[8])        // fixed 8
            .U8(3).U8(0x10).U16(0x1234)             // 2-byte value
            .ToArray();
        var blocks = PubBlockReader.ReadBlocks(data, 0, data.Length, out _);
        Assert.Equal(3, blocks.Count);
        Assert.Equal(0x1234u, blocks[2].Value);
    }
}

public class PubStructureTests
{
    [Fact]
    public void Load_ReadsChunkDirectoryWithSequenceNumbersByPosition()
    {
        var file = PubFile.Load(SyntheticPub.File());
        Assert.Equal(PubFormat.Modern, file.Format);
        Assert.Equal(new[] { PubChunkType.Document, PubChunkType.Page, PubChunkType.Shape }, file.Chunks.Select(c => c.Type).ToArray());
        Assert.Equal(new[] { 0, 1, 2 }, file.Chunks.Select(c => c.SeqNum).ToArray());
    }

    [Fact]
    public void Load_ReadsPageSizeAndPages()
    {
        var doc = PubFile.Load(SyntheticPub.File()).Document;
        Assert.Equal(SyntheticPub.PageWidth, doc.PageWidth);
        Assert.Equal(SyntheticPub.PageHeight, doc.PageHeight);
        var page = Assert.Single(doc.Pages);
        Assert.Equal(1, page.SeqNum);
        Assert.Equal(new uint[] { 2, 4 }, page.Shapes.Select(s => s.SeqNum).ToArray());
    }

    [Fact]
    public void Load_ReadsShapeBoundsTextIdAndKind()
    {
        var doc = PubFile.Load(SyntheticPub.File()).Document;
        var text = doc.ShapesBySeqNum[2];
        Assert.True(text.HasBounds);
        Assert.Equal(914400, text.Bounds.X);
        Assert.Equal(914400, text.Bounds.Y);
        Assert.Equal(914400, text.Bounds.Width);
        Assert.Equal(457200, text.Bounds.Height);
        Assert.Equal(5u, text.TextId);
        Assert.Equal(PubShapeKind.TextBox, text.Kind);
        Assert.Equal(914400, text.ContentsWidth);
    }

    [Fact]
    public void Load_ScalesChildAnchorsIntoTheGroupsAbsoluteRectangle()
    {
        var doc = PubFile.Load(SyntheticPub.File()).Document;

        var leader = doc.ShapesBySeqNum[3];
        Assert.True(leader.IsGroupLeader);
        Assert.Equal(PubShapeKind.Group, leader.Kind);

        // Group occupies (1000,2000)-(2000,4000) over a 100x100 child coordinate system:
        // x scale 10, y scale 20; child (10,10)-(60,60) -> (1100,2200)-(1600,3200).
        var child = doc.ShapesBySeqNum[4];
        Assert.True(child.HasBounds);
        Assert.Equal(1100, child.Bounds.X);
        Assert.Equal(2200, child.Bounds.Y);
        Assert.Equal(500, child.Bounds.Width);
        Assert.Equal(1000, child.Bounds.Height);
    }

    [Fact]
    public void Load_WithoutEscher_StillListsPagesAndWarns()
    {
        var doc = PubFile.Load(SyntheticPub.File(withEscher: false)).Document;
        Assert.Single(doc.Pages);
        Assert.Contains(doc.Warnings, w => w.Contains("Escher"));
    }

    [Fact]
    public void Load_LegacyVersion_IsRecognisedButNotParsed()
    {
        var file = PubFile.Load(SyntheticPub.File(versionByte: 0x22));
        Assert.Equal(PubFormat.Legacy, file.Format);
        Assert.Empty(file.Document.Pages);
        Assert.NotEmpty(file.Document.Warnings);
    }

    [Fact]
    public void Save_ReturnsEquivalentFile()
    {
        var file = PubFile.Load(SyntheticPub.File());
        var again = PubFile.Load(file.Save());
        Assert.Equal(file.Root.ReadStream("Contents"), again.Root.ReadStream("Contents"));
        Assert.Equal(file.Root.ReadStream("Escher/EscherStm"), again.Root.ReadStream("Escher/EscherStm"));
        Assert.Single(again.Document.Pages);
    }
}

/// <summary>
/// Optional: point PUBVIEW_SAMPLE_DIR at a folder of real .pub files (for example libmspub's src/test/data) to
/// check that every file loads and round-trips through the compound-file writer. Does nothing when unset.
/// </summary>
public class RealFileTests
{
    [Fact]
    public void RealFiles_LoadAndKeepStreamsAcrossSave()
    {
        var dir = Environment.GetEnvironmentVariable("PUBVIEW_SAMPLE_DIR");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

        foreach (var path in Directory.EnumerateFiles(dir, "*.pub"))
        {
            var original = File.ReadAllBytes(path);
            var file = PubFile.Load(original);
            var reloaded = CompoundFile.Read(file.Save());
            AssertSameStreams(file.Root, reloaded, path);
        }
    }

    private static void AssertSameStreams(CfbEntry a, CfbEntry b, string context)
    {
        Assert.Equal(a.Children.Count, b.Children.Count);
        foreach (var ca in a.Children)
        {
            var cb = b.Find(ca.Name);
            Assert.True(cb != null, $"{context}: missing {ca.Name}");
            if (ca.IsStream) Assert.Equal(ca.Data, cb!.Data);
            else AssertSameStreams(ca, cb!, context);
        }
    }
}
