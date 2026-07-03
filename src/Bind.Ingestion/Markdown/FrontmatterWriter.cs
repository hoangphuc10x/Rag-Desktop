using System;
using System.Collections.Generic;
using Bind.Ingestion.Models;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Bind.Ingestion.Markdown;

/// <summary>Serializes <see cref="DocumentMetadata"/> to a YAML frontmatter block and prepends it to the body.</summary>
public static class FrontmatterWriter
{
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull | DefaultValuesHandling.OmitEmptyCollections)
        .Build();

    public static string Compose(DocumentMetadata meta, string body)
    {
        var model = ToModel(meta);
        var yaml = Serializer.Serialize(model);
        if (!yaml.EndsWith('\n')) yaml += "\n";

        return "---\n" + yaml + "---\n\n" + body.TrimStart('\n');
    }

    private static FrontmatterModel ToModel(DocumentMetadata m) => new()
    {
        Title = NullIfBlank(m.Title),
        Summary = NullIfBlank(m.Summary),
        DocumentType = NullIfBlank(m.DocumentType),
        Language = NullIfBlank(m.Language),
        Tags = NullIfEmpty(m.Tags),
        Keywords = NullIfEmpty(m.Keywords),
        Entities = NullIfEmpty(m.Entities),
        Author = NullIfBlank(m.Author),
        SourceFile = NullIfBlank(m.SourceFileName),
        SourcePath = NullIfBlank(m.SourcePath),
        SourceSha256 = NullIfBlank(m.SourceSha256),
        SourceBytes = m.SourceBytes > 0 ? m.SourceBytes : null,
        PageCount = m.PageCount,
        WordCount = m.WordCount > 0 ? m.WordCount : null,
        OcrUsed = m.OcrUsed ? true : null,
        SourceModified = m.SourceModified?.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        IngestedAt = m.IngestedAt?.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        MetadataModel = NullIfBlank(m.MetadataModel),
    };

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    private static List<string>? NullIfEmpty(List<string>? list) => list is { Count: > 0 } ? list : null;

    /// <summary>Frontmatter field order is the declaration order below.</summary>
    private sealed class FrontmatterModel
    {
        public string? Title { get; set; }
        public string? Summary { get; set; }
        public string? DocumentType { get; set; }
        public string? Language { get; set; }
        public List<string>? Tags { get; set; }
        public List<string>? Keywords { get; set; }
        public List<string>? Entities { get; set; }
        public string? Author { get; set; }
        public string? SourceFile { get; set; }
        public string? SourcePath { get; set; }
        public string? SourceSha256 { get; set; }
        public long? SourceBytes { get; set; }
        public int? PageCount { get; set; }
        public int? WordCount { get; set; }
        public bool? OcrUsed { get; set; }
        public string? SourceModified { get; set; }
        public string? IngestedAt { get; set; }
        public string? MetadataModel { get; set; }
    }
}
