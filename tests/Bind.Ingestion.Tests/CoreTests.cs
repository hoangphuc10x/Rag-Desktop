using System.Collections.Generic;
using Bind.Ingestion.Chunking;
using Bind.Ingestion.Markdown;
using Bind.Ingestion.Metadata;
using Bind.Ingestion.Models;
using Bind.Ingestion.Text;

namespace Bind.Ingestion.Tests;

public class TextUtilsTests
{
    [Theory]
    [InlineData("Báo cáo Kỹ thuật Dự án", "bao-cao-ky-thuat-du-an")]
    [InlineData("Đề xuất & Ghi chú.docx", "de-xuat-ghi-chu-docx")]
    [InlineData("  spaced   NAME  ", "spaced-name")]
    public void Slugify_folds_diacritics_and_normalizes(string input, string expected)
    {
        Assert.Equal(expected, TextUtils.Slugify(input));
    }

    [Fact]
    public void DetectLanguage_identifies_vietnamese()
    {
        Assert.Equal("vi", TextUtils.DetectLanguage("Đây là một tài liệu tiếng Việt với nhiều dấu."));
    }

    [Fact]
    public void DetectLanguage_identifies_english()
    {
        Assert.Equal("en", TextUtils.DetectLanguage("This is a plain English technical document about beams."));
    }

    [Fact]
    public void WordCount_counts_whitespace_separated_tokens()
    {
        Assert.Equal(4, TextUtils.WordCount("one two   three\nfour"));
    }
}

public class MarkdownRendererTests
{
    [Fact]
    public void Renders_table_with_header_and_separator()
    {
        var doc = new ExtractedDocument { SourcePath = "x.csv", SourceFileName = "x.csv", Extension = ".csv" };
        doc.Blocks.Add(new DocumentBlock
        {
            Kind = BlockKind.Table,
            TableRows = new List<List<string>>
            {
                new() { "Name", "Qty" },
                new() { "Beam", "12" },
            },
        });

        var md = MarkdownRenderer.Render(doc);

        Assert.Contains("| Name | Qty |", md);
        Assert.Contains("| --- | --- |", md);
        Assert.Contains("| Beam | 12 |", md);
    }

    [Fact]
    public void Renders_heading_levels()
    {
        var doc = new ExtractedDocument { SourcePath = "x.md", SourceFileName = "x.md", Extension = ".md" };
        doc.Blocks.Add(DocumentBlock.Head("Title", 2));
        var md = MarkdownRenderer.Render(doc);
        Assert.Contains("## Title", md);
    }
}

public class FrontmatterWriterTests
{
    [Fact]
    public void Emits_frontmatter_and_omits_empty_fields()
    {
        var meta = new DocumentMetadata
        {
            Title = "Kết cấu thép",
            Summary = "Tài liệu mô tả kết cấu.",
            Language = "vi",
            Tags = new List<string> { "kết-cấu", "thép" },
            // Keywords/Entities intentionally empty → must be omitted.
        };

        var output = FrontmatterWriter.Compose(meta, "# Body\n\nHello.\n");

        Assert.StartsWith("---\n", output);
        Assert.Contains("title: Kết cấu thép", output);
        Assert.Contains("language: vi", output);
        Assert.Contains("tags:", output);
        Assert.DoesNotContain("keywords:", output);
        Assert.DoesNotContain("entities:", output);
        Assert.Contains("\n---\n\n# Body", output);
    }
}

public class AiMetadataJsonTests
{
    [Fact]
    public void Extracts_json_object_from_fenced_and_prefixed_text()
    {
        const string noisy = "<think>Let me produce metadata.</think>\n```json\n{\"title\": \"A\", \"tags\": [\"x\"]}\n```";
        var json = AiMetadataEnricher.ExtractJsonObject(noisy);
        Assert.NotNull(json);
        Assert.Contains("\"title\": \"A\"", json);
    }

    [Fact]
    public void Handles_braces_inside_strings()
    {
        const string tricky = "prefix {\"summary\": \"uses { and } literally\", \"n\": 1} suffix";
        var json = AiMetadataEnricher.ExtractJsonObject(tricky);
        Assert.Equal("{\"summary\": \"uses { and } literally\", \"n\": 1}", json);
    }

    [Fact]
    public void Returns_null_when_no_object()
    {
        Assert.Null(AiMetadataEnricher.ExtractJsonObject("no json here"));
    }
}

public class MarkdownChunkerTests
{
    [Fact]
    public void Produces_bounded_chunks()
    {
        var body = string.Join("\n\n", System.Linq.Enumerable.Range(0, 50)
            .Select(i => $"Paragraph number {i} with some filler words to add length."));

        var chunks = MarkdownChunker.Chunk(body, maxChars: 400, overlapChars: 50);

        Assert.NotEmpty(chunks);
        Assert.All(chunks, c => Assert.True(c.Text.Length <= 400 + 60, $"chunk too long: {c.Text.Length}"));
        // Chunks are indexed sequentially from zero.
        for (int i = 0; i < chunks.Count; i++) Assert.Equal(i, chunks[i].Index);
    }
}
