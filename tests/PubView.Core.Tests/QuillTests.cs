using PubView.Core.Pub;
using Xunit;

namespace PubView.Core.Tests;

public class QuillTests
{
    [Fact]
    public void Read_SplitsParagraphsAndAppliesStyles()
    {
        var stories = PubQuillReader.Read(SyntheticQuill.Stream());
        var story = Assert.Single(stories).Value;

        Assert.Equal(5u, story.TextId);
        Assert.Equal(new[] { "Hi", "Bold" }, story.Paragraphs.Select(p => p.Text).ToArray());
        Assert.All(story.Paragraphs, p => Assert.Equal(PubAlignment.Center, p.Alignment));

        var plain = story.Paragraphs[0].Runs.Single();
        Assert.False(plain.Bold);
        Assert.Null(plain.SizePt);
        Assert.Equal("Arial", plain.FontName);

        var bold = story.Paragraphs[1].Runs.Single();
        Assert.True(bold.Bold);
        Assert.Equal(12.0, bold.SizePt!.Value, 3);
        Assert.Equal(0xFF0000, bold.ColorRgb);
    }

    [Fact]
    public void Read_GarbageStream_DoesNotThrow()
    {
        var warnings = new List<string>();
        var stories = PubQuillReader.Read(new byte[] { 1, 2, 3 }, warnings);
        Assert.Empty(stories);
    }

    [Fact]
    public void Load_AttachesStoryToShapeByTextId()
    {
        var doc = PubFile.Load(SyntheticPub.File(withQuill: true)).Document;
        var shape = doc.ShapesBySeqNum[2];
        Assert.NotNull(shape.Story);
        Assert.Equal("Hi\nBold", shape.Text);
    }
}
