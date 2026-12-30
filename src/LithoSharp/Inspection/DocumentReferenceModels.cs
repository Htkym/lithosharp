using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LithoSharp.Content;
using LithoSharp.OpenKnowledge;
using Syntamark;

namespace LithoSharp.Inspection;

internal enum DocumentReferenceState { Resolved, Ambiguous, Unresolved, Unavailable }

internal sealed class DocumentReferenceDocument
{
    internal DocumentReferenceDocument(string sourcePath, MarkdownSyntaxDocument syntax, long version, string projectPath)
        : this(sourcePath, syntax.Facts.RawText, version, projectPath) => Syntax = syntax;

    internal MarkdownSyntaxDocument? Syntax { get; }

    public DocumentReferenceDocument(string sourcePath, string text, long version, string? projectPath = null, bool isDynamic = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(text);
        if (projectPath is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        if (version < 0)
            throw new ArgumentOutOfRangeException(nameof(version));
        SourcePath = sourcePath;
        ProjectPath = DocumentReferenceSnapshot.PathKey(projectPath ?? sourcePath);
        Text = text;
        Version = version;
        IsDynamic = isDynamic;
        TextHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.Unicode.GetBytes(text)));
    }
    public string SourcePath { get; }
    public string ProjectPath { get; }
    public string Text { get; }
    public long Version { get; }
    public string TextHash { get; }
    public bool IsDynamic { get; }
}

internal sealed class DocumentReferenceLocation
{
    internal DocumentReferenceLocation(string sourcePath, int start, int length)
        => (SourcePath, Start, Length) = (sourcePath, start, length);
    public string SourcePath { get; }
    public int Start { get; }
    public int Length { get; }
}

internal sealed class DocumentReferenceTarget
{
    internal DocumentReferenceTarget(ProjectRouteCandidate route, string? anchor, DocumentReferenceLocation? location)
        => (Route, Anchor, Location) = (route, anchor, location);
    public ProjectRouteCandidate Route { get; }
    public ContentInputKind InputKind => Route.InputKind;
    public string? Anchor { get; }
    internal string? RenameText { get; init; }
    public DocumentReferenceLocation? Location { get; }
}

internal sealed class DocumentReferenceOccurrence
{
    internal DocumentReferenceOccurrence(DocumentReferenceDocument document, MarkdownLink? link, MarkdownHeading? heading)
        => (Document, Link, Heading) = (document, link, heading);
    public DocumentReferenceDocument Document { get; }
    public MarkdownLink? Link { get; }
    public MarkdownHeading? Heading { get; }
    public SourceSpan Range => Link?.RawSpan ?? Heading!.RawSpan;
    public SourceSpan? TargetSpan => Link?.TargetRawSpan;
}

internal sealed class DocumentReferenceResolution
{
    internal DocumentReferenceResolution(DocumentReferenceState state, DocumentReferenceOccurrence? reference,
        IEnumerable<DocumentReferenceTarget> candidates, ProjectReferenceRelation? relation = null)
        => (State, Reference, Candidates, Relation) = (state, reference, Array.AsReadOnly(candidates.ToArray()), relation);
    public DocumentReferenceState State { get; }
    public DocumentReferenceOccurrence? Reference { get; }
    public IReadOnlyList<DocumentReferenceTarget> Candidates { get; }
    public ProjectReferenceRelation? Relation { get; }
    public OkfLinkKind? RelationKind => Relation?.Kind;
}

internal sealed class DocumentReferenceCompletion
{
    internal DocumentReferenceCompletion(string label, string insertText, DocumentReferenceTarget target)
        => (Label, InsertText, Target) = (label, insertText, target);
    public string Label { get; }
    public string InsertText { get; }
    public DocumentReferenceTarget Target { get; }
}

internal sealed class DocumentReferenceSearch
{
    internal DocumentReferenceSearch(DocumentReferenceState state, IEnumerable<DocumentReferenceLocation> locations, IEnumerable<string> manualScopes)
        => (State, Locations, ManualScopes) = (state, Array.AsReadOnly(locations.ToArray()), Array.AsReadOnly(manualScopes.Distinct(StringComparer.Ordinal).ToArray()));
    public DocumentReferenceState State { get; }
    public IReadOnlyList<DocumentReferenceLocation> Locations { get; }
    public IReadOnlyList<string> ManualScopes { get; }
    public bool IsComplete => ManualScopes.Count == 0;
}
