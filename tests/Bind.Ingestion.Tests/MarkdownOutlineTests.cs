using Bind.Ingestion.Markdown;

namespace Bind.Ingestion.Tests;

public class MarkdownOutlineTests
{
    private const string Doc =
        "---\ntitle: A\n---\n\n" +
        "# Chương 1\nGiới thiệu.\n\n" +
        "## 1.1 Bối cảnh\nNội dung 1.1.\n\n" +
        "# Chương 2\nTrình bày.\n\n" +
        "```\n# not a heading (in code fence)\n```\n\n" +
        "# Chương 3\nNội dung chương 3.\n\n" +
        "## 3.1 Chi tiết\nChi tiết 3.1.\n\n" +
        "# Chương 4\nKết luận.\n";

    [Fact]
    public void Parse_skips_frontmatter_and_code_fence_headings()
    {
        var nodes = MarkdownOutline.Parse(Doc);

        // 4 chapters + 2 sub-sections; the '#' inside the code fence is ignored.
        Assert.Equal(6, nodes.Count);
        Assert.Equal("Chương 1", nodes[0].Title);
        Assert.Equal(1, nodes[0].Level);
        Assert.Equal("1.1 Bối cảnh", nodes[1].Title);
        Assert.Equal(2, nodes[1].Level);
        Assert.Contains("not a heading", Doc); // sanity: the fence content exists in the source
        Assert.DoesNotContain(nodes, n => n.Title.Contains("not a heading"));
    }

    [Fact]
    public void Parse_builds_breadcrumb_path()
    {
        var nodes = MarkdownOutline.Parse(Doc);
        var detail = nodes.Single(n => n.Title == "3.1 Chi tiết");
        Assert.Equal("Chương 3 › 3.1 Chi tiết", detail.Path);
    }

    [Fact]
    public void ExtractSection_returns_chapter_and_its_subsections_only()
    {
        var nodes = MarkdownOutline.Parse(Doc);
        var ch3 = nodes.Single(n => n.Title == "Chương 3");

        var section = MarkdownOutline.ExtractSection(Doc, ch3.Id);

        Assert.NotNull(section);
        Assert.Equal("Chương 3", section!.Title);
        Assert.Contains("Nội dung chương 3.", section.Text);
        Assert.Contains("Chi tiết 3.1.", section.Text);   // sub-section included
        Assert.DoesNotContain("Kết luận.", section.Text);  // Chương 4 excluded
        Assert.DoesNotContain("Trình bày.", section.Text);  // Chương 2 excluded
    }

    [Fact]
    public void ExtractSection_out_of_range_returns_null()
    {
        Assert.Null(MarkdownOutline.ExtractSection(Doc, 999));
    }

    [Fact]
    public void Parse_no_headings_returns_empty()
    {
        Assert.Empty(MarkdownOutline.Parse("Just a paragraph with no headings.\n\nAnother one."));
    }
}
