using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;
using Syntamark;

namespace LithoSharp.OpenKnowledge;

internal sealed class OkfReadOptions
{
    public DateTimeOffset? AsOf { get; init; }
    public bool StrictLint { get; init; }
    public int MaxFiles { get; init; } = 10000;
    public int MaxDiscoveryEntries { get; init; } = 100000;
    public long MaxFileBytes { get; init; } = 4194304;
    public long MaxBundleBytes { get; init; } = 268435456;
    public string? BaseUrl { get; init; }
}

internal sealed class OkfFile
{
    private readonly byte[] bytes;
    internal OkfFile(string path, ContentInputKind kind, byte[] bytes)
    {
        Path = path;
        Kind = kind;
        this.bytes = bytes;
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
    public string Path { get; }
    public ContentInputKind Kind { get; }
    public string Sha256 { get; }
    public long Length => bytes.LongLength;
    public byte[] GetOriginalBytes() => (byte[])bytes.Clone();
    internal ReadOnlyMemory<byte> Bytes => bytes;
}

internal sealed class OkfDocument
{
    internal OkfDocument(OkfFile file, string? rawText, MarkdownFootnoteDocument? syntax, OkfMetadata? metadata, bool isVersion03 = false)
    {
        (File, RawText, Syntax, Metadata) = (file, rawText, syntax, metadata);
        IsSkipped = isVersion03 && file.Kind == ContentInputKind.Concept && string.IsNullOrWhiteSpace(metadata?.Type);
        Citations = CreateCitations();
    }
    public OkfFile File { get; }
    public string Path => File.Path;
    public ContentInputKind Kind => File.Kind;
    public bool IsSkipped { get; }
    public bool IsConcept => Kind == ContentInputKind.Concept && !IsSkipped;
    public string? ConceptId => IsConcept ? Path[..^3] : null;
    public string? RawText { get; }
    public MarkdownFootnoteDocument? Syntax { get; }
    public bool HasCompleteStructure => Syntax is not null && MarkdownAnalysisAdapter.IncompleteDiagnostic(Syntax.Analysis, null) is null;
    public YamlDocument? Yaml => Syntax?.Analysis.FrontMatter?.YamlSyntax;
    public OkfMetadata? Metadata { get; }
    public IReadOnlyList<OkfCitation> Citations { get; }
    private IReadOnlyList<OkfCitation> CreateCitations()
    {
        var sources = (Metadata?.Sources ?? []).Where(static source => source.Id is not null)
            .GroupBy(static source => source.Id!, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.Skip(1).Any() ? null : group.First(), StringComparer.Ordinal);
        var definitions = (Syntax?.Definitions ?? []).Where(static definition => !definition.IsDuplicate)
            .GroupBy(static definition => definition.NormalizedLabel, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.Skip(1).Any() ? null : group.First().Label, StringComparer.Ordinal);
        return Array.AsReadOnly((Syntax?.References ?? []).Select(reference =>
        {
            if (!sources.TryGetValue(reference.Label, out var source)
                && definitions.TryGetValue(reference.NormalizedLabel, out var label) && label is not null)
                sources.TryGetValue(label, out source);
            return new OkfCitation(reference, source);
        }).ToArray());
    }
    public string? LegacyCitationText
    {
        get
        {
            if (Metadata?.GetField("sources") is not null || RawText is null || Syntax?.Analysis is not { } analysis)
                return null;
            var heading = analysis.Headings?.FirstOrDefault(static heading => heading.Text.Text == "Citations");
            if (heading is null)
                return null;
            var section = analysis.Sections?.FirstOrDefault(section => section.HeadingLocalKey == heading?.LocalKey);
            return section?.SubtreeSpan is { } span ? RawText.Substring(span.Start, span.Length) : null;
        }
    }
    public bool IsAvailable => !IsSkipped && Syntax is { Analysis.BodySpan: not null } && Syntax.Analysis.Status != MarkdownParseStatus.Failed
        && !Syntax.Analysis.Diagnostics.Any(static diagnostic => diagnostic.Origin == "resource" || diagnostic.Id is "LMD002" or "LMD003")
        && (Yaml is null || Yaml.Status == MarkdownParseStatus.Complete)
        && (Kind != ContentInputKind.Concept || !string.IsNullOrWhiteSpace(Metadata?.Type));
    public string? Body => RawText is not null && Syntax?.Analysis.BodySpan is { } body
        ? RawText.Substring(body.Start, body.Length) : null;
}
