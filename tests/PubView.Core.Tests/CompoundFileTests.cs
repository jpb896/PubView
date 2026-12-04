// SPDX-License-Identifier: MIT

using PubView.Core.Cfb;
using PubView.Core.Pub;
using Xunit;

namespace PubView.Core.Tests;

public class CompoundFileTests
{
    private static byte[] Pattern(int length, int seed)
    {
        var b = new byte[length];
        var rng = new Random(seed);
        rng.NextBytes(b);
        return b;
    }

    private static CfbEntry NewRoot() => new() { Name = "Root Entry", Type = CfbEntryType.Root };

    [Fact]
    public void RoundTrip_SmallAndLargeStreams_AreIdentical()
    {
        var root = NewRoot();
        root.SetStream("Contents", Pattern(10_000, 1));       // regular sectors
        root.SetStream("Tiny", Pattern(37, 2));               // mini stream
        root.SetStream("Quill/QuillSub/CONTENTS", Pattern(1_500, 3));
        root.SetStream("Escher/EscherStm", Pattern(70_000, 4));
        root.SetStream("Empty", Array.Empty<byte>());

        var bytes = CompoundFile.Write(root);
        Assert.True(CompoundFile.HasSignature(bytes));
        Assert.Equal(0, bytes.Length % 512);

        var back = CompoundFile.Read(bytes);
        Assert.Equal(root.ReadStream("Contents"), back.ReadStream("Contents"));
        Assert.Equal(root.ReadStream("Tiny"), back.ReadStream("Tiny"));
        Assert.Equal(root.ReadStream("Quill/QuillSub/CONTENTS"), back.ReadStream("Quill/QuillSub/CONTENTS"));
        Assert.Equal(root.ReadStream("Escher/EscherStm"), back.ReadStream("Escher/EscherStm"));
        Assert.Empty(back.ReadStream("Empty")!);
    }

    [Fact]
    public void RoundTrip_LargeFile_UsesDifat()
    {
        // > 109 FAT sectors (about 7 MB) forces DIFAT sectors.
        var root = NewRoot();
        root.SetStream("Big", Pattern(9 * 1024 * 1024, 5));
        var back = CompoundFile.Read(CompoundFile.Write(root));
        Assert.Equal(root.ReadStream("Big"), back.ReadStream("Big"));
    }

    [Fact]
    public void RoundTrip_ManySiblings_KeepsAllNames()
    {
        var root = NewRoot();
        for (int i = 0; i < 40; i++) root.SetStream($"S{i:D3}", Pattern(i * 13 + 1, i));
        var back = CompoundFile.Read(CompoundFile.Write(root));
        Assert.Equal(40, back.Children.Count);
        for (int i = 0; i < 40; i++)
            Assert.Equal(root.ReadStream($"S{i:D3}"), back.ReadStream($"S{i:D3}"));
    }

    [Fact]
    public void Read_RejectsNonCompoundData()
    {
        Assert.Throws<InvalidDataException>(() => CompoundFile.Read(new byte[1024]));
    }
}

public class PubFileTests
{
    private static byte[] MinimalPub()
    {
        var root = new CfbEntry { Name = "Root Entry", Type = CfbEntryType.Root };
        root.SetStream(PubFile.ContentsPath, new byte[256]);
        root.SetStream(PubFile.QuillContentsPath, new byte[64]);
        return CompoundFile.Write(root);
    }

    [Fact]
    public void Load_Save_PreservesStreams()
    {
        var file = PubFile.Load(MinimalPub());
        var again = PubFile.Load(file.Save());
        Assert.Equal(file.Root.ReadStream(PubFile.ContentsPath), again.Root.ReadStream(PubFile.ContentsPath));
        Assert.Equal(file.Root.ReadStream(PubFile.QuillContentsPath), again.Root.ReadStream(PubFile.QuillContentsPath));
    }

    [Fact]
    public void Load_RejectsCompoundFileWithoutContents()
    {
        var root = new CfbEntry { Name = "Root Entry", Type = CfbEntryType.Root };
        root.SetStream("WordDocument", new byte[10]);
        Assert.Throws<InvalidDataException>(() => PubFile.Load(CompoundFile.Write(root)));
    }

    [Fact]
    public void Save_AfterEdit_ThrowsInsteadOfLosingEdits()
    {
        var file = PubFile.Load(MinimalPub());
        file.MarkDirty();
        Assert.Throws<NotSupportedException>(() => file.Save());
    }
}
