using System.Text.Json;
using LithoSharp.Content;
using LithoSharp.Documentation;
using LithoSharp.OpenKnowledge;

namespace LithoSharp.Inspection;

internal sealed class ProjectInputMetadata
{
    public ProjectInputMetadata(string sourcePath, ContentInputProfile inputProfile, ContentInputKind inputKind,
        string? inputRoot = null, string? inputPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (!Enum.IsDefined(inputProfile))
            throw new ArgumentOutOfRangeException(nameof(inputProfile));
        if (!Enum.IsDefined(inputKind))
            throw new ArgumentOutOfRangeException(nameof(inputKind));
        if ((inputProfile == ContentInputProfile.Markdown) != (inputKind == ContentInputKind.Markdown))
            throw new ArgumentException("The input kind must belong to its declared input profile.", nameof(inputKind));
        (SourcePath, InputProfile, InputKind, InputRoot, InputPath) = (sourcePath, inputProfile, inputKind, inputRoot, inputPath);
    }
    public string SourcePath { get; }
    public ContentInputProfile InputProfile { get; }
    public ContentInputKind InputKind { get; }
    public string? InputRoot { get; }
    public string? InputPath { get; }
}

internal sealed class ProjectReferenceRelation
{
    public ProjectReferenceRelation(string? target, string? targetSourcePath, OkfLinkKind kind, bool isImage)
    {
        if (targetSourcePath is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(targetSourcePath);
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        (Target, TargetSourcePath, Kind, IsImage) = (target, targetSourcePath, kind, isImage);
    }
    public string? Target { get; }
    public string? TargetSourcePath { get; }
    public OkfLinkKind Kind { get; }
    public bool IsImage { get; }
}

internal sealed class ProjectRouteCandidate
{
    private ContentInputProfile inputProfile = ContentInputProfile.Markdown;
    private ContentInputKind inputKind = ContentInputKind.Markdown;
    private IReadOnlyList<ProjectReferenceRelation> relations = [];
    public ProjectRouteCandidate(
        string sourcePath,
        string publicPath,
        string projectId,
        string collection,
        string version,
        string locale,
        DocumentPublicationState publication)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(collection);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(locale);
        if (!Enum.IsDefined(publication))
            throw new ArgumentOutOfRangeException(nameof(publication));
        SourcePath = sourcePath;
        PublicPath = publicPath;
        ProjectId = projectId;
        Collection = collection;
        Version = version;
        Locale = locale;
        Publication = publication;
    }

    public string SourcePath { get; }

    public string PublicPath { get; }

    public string ProjectId { get; }

    public string Collection { get; }

    public string Version { get; }

    public string Locale { get; }

    public DocumentPublicationState Publication { get; }

    public ContentInputProfile InputProfile
    {
        get => inputProfile;
        init => inputProfile = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public ContentInputKind InputKind
    {
        get => inputKind;
        init => inputKind = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public string? InputRoot { get; init; }
    public string? InputPath { get; init; }
    public IReadOnlyList<ProjectReferenceRelation> Relations
    {
        get => relations;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var snapshot = value.ToArray();
            if (snapshot.Any(static relation => relation is null))
                throw new ArgumentException("Captured relations must not contain null.", nameof(value));
            relations = Array.AsReadOnly(snapshot);
        }
    }
}

internal enum DocumentProjectStatus
{
    NoContext = 0,
    Resolved = 1,
    Ambiguous = 2,
    Unresolved = 3,
    Draft = 4,
}
