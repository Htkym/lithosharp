using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Pages;
using LithoSharp.Routing;
using LithoSharp.Publishing;

namespace LithoSharp.OpenKnowledge;

internal sealed partial class OkfBundle
{
    /// <summary>Connects available bundle documents to existing content publication, routing and Docs navigation.</summary>
    /// <remarks>Draft, stale and unverified OKF records remain readable by default. Supply an explicit mapper and fingerprint to change publication.</remarks>
    public ContentCollection<OkfDocument, string> CreateContentCollection(ContentCollectionId collectionId,
        Func<OkfDocument, PageMetadata>? publicationMapper = null, string? policyFingerprint = null, string? outputPrefix = null)
    {
        ArgumentNullException.ThrowIfNull(collectionId);
        EnsureSupportedPublication();
        if (Catalog is null || !SnapshotComplete)
            throw new InvalidOperationException("Site publication requires a complete file snapshot and collision-free routes.");
        var prefix = OutputPrefix(collectionId, outputPrefix);
        var membership = Hash(string.Join('\n', Catalog.Entries.Select(static entry => entry.InputPath + ":" + entry.Kind + ":" + entry.Route.RelativeOutputPath)));
        var entries = Documents.Where(static document => document.IsAvailable && document.Body is not null).Select(document =>
        {
            var relations = Links.Where(link => link.SourcePath == document.Path || link.TargetPath == document.Path).ToArray();
            var paths = PathReferences.Where(reference => reference.SourcePath == document.Path || reference.TargetPath == document.Path).ToArray();
            var dependencies = new List<ContentDependency>
            {
                ContentDependency.FromValue("okf:relations", Hash(JsonSerializer.Serialize(relations.Select(static link => new
                { link.SourcePath, link.OriginalTarget, link.TargetPath, link.PublicUrl, link.Kind })))),
                ContentDependency.FromValue("okf:as-of", AsOf.ToString("O", CultureInfo.InvariantCulture)),
                ContentDependency.FromValue("okf:version", SpecificationVersion!),
                ContentDependency.FromValue("okf:path-relations", Hash(JsonSerializer.Serialize(paths))),
            };
            foreach (var target in relations.Select(link => link.SourcePath == document.Path ? link.TargetPath : link.SourcePath)
                .Concat(paths.Select(reference => reference.SourcePath == document.Path ? reference.TargetPath : reference.SourcePath))
                .Where(static path => path is not null)
                .Select(path => filesByPath.GetValueOrDefault(ContentInputPolicy.NormalizePath(path!)))
                .Where(static file => file is not null).Distinct())
                dependencies.Add(ContentDependency.FromCapturedFile(target!.Path, target.Sha256));
            dependencies.Add(ContentDependency.FromCapturedFile(document.Path, document.File.Sha256));
            if (document.Path != "index.md")
                dependencies.Add(ContentDependency.FromCapturedFile("index.md", filesByPath["index.md"].Sha256));
            return new ContentEntry<OkfDocument, string>(new ContentEntryId(document.Path), document.Path, "sha256:" + document.File.Sha256,
                document, document.Body!, new(document.Path, 1, 1))
            {
                InputProfile = ContentInputProfile.OpenKnowledgeFormat,
                InputKind = document.Kind,
                InputRelations = Array.AsReadOnly(Links.Where(link => link.SourcePath == document.Path).ToArray()),
                DeclaredDependencies = dependencies,
                CapturedInputs = [new(Path.Combine(InputRoot, document.Path.Replace('/', Path.DirectorySeparatorChar)), document.File.Sha256)],
                BodySource = new DocumentSource(document.Path, document.Syntax!.Analysis.BodySpan!.Value.Start)
                { BodyStartLine = document.Syntax.Analysis.GetLinePosition(document.Syntax.Analysis.BodySpan.Value.Start).Line },
            };
        }).ToArray();
        var publication = entries.ToDictionary(static entry => entry.Id, entry => publicationMapper is null ? new PageMetadata(
                entry.FrontMatter.Metadata?.Title ?? entry.FrontMatter.ConceptId ?? entry.FrontMatter.Path,
                entry.FrontMatter.Metadata?.Description)
                : publicationMapper(entry.FrontMatter) ?? throw new InvalidOperationException("The explicit OKF publication mapper returned null."));
        return new ContentCollection<OkfDocument, string>(collectionId, InputRoot, entries,
            entry => PublicRoute(entry.SourcePath, prefix), entry => publication[entry.Id],
            declaredDependencies:
            [
                ContentDependency.FromValue("okf:membership", membership),
                ContentDependency.FromValue("okf:parser", string.Join(';', Documents.Select(static document =>
                    document.Syntax?.Analysis.ParserVersion + ":" + document.Syntax?.Analysis.OptionsHash).Distinct(StringComparer.Ordinal))),
                ContentDependency.FromValue("okf:publication-policy", policyFingerprint ?? (publicationMapper is null ? "default-readable/1" : "custom-unfingerprinted")),
                ContentDependency.FromValue("okf:output-prefix", prefix),
                ContentDependency.FromValue("okf:version", SpecificationVersion!),
                ContentDependency.FromCapturedFile("index.md", filesByPath["index.md"].Sha256),
            ], transformationId: new ContentTransformationId("okf-v" + SpecificationVersion + "/2"),
            isCacheable: publicationMapper is null || !string.IsNullOrWhiteSpace(policyFingerprint));
    }

    /// <summary>Publishes captured auxiliary files through the existing transactional asset pipeline without image transforms.</summary>
    public IReadOnlyList<SiteGeneratedAsset> CreateAuxiliaryAssets(string outputPrefix)
        => CreateAuxiliaryAssets(outputPrefix, null);

    private IReadOnlyList<SiteGeneratedAsset> CreateAuxiliaryAssets(string outputPrefix, ContentCollectionId? collectionId)
    {
        ArgumentNullException.ThrowIfNull(outputPrefix);
        EnsureSupportedPublication();
        if (outputPrefix.Length != 0)
            _ = ContentInputPolicy.NormalizePath(outputPrefix);
        return Array.AsReadOnly(Files.Where(static file => file.Kind == ContentInputKind.Auxiliary)
            .Select(file => new SiteGeneratedAsset("okf:aux:" + Hash(outputPrefix + ":" + file.Path), PublicRoute(file.Path, outputPrefix).RelativeOutputPath, file.Bytes,
                [BuildInput.FromFile(file.Path, file.Sha256), BuildInput.FromConfiguration("okf:preserved-auxiliary", "1"),
                    BuildInput.FromValue("content.inputRoot", InputRoot), BuildInput.FromValue("content.sourcePath", file.Path),
                    BuildInput.FromValue("content.collection", collectionId?.Value ?? string.Empty),
                    BuildInput.FromValue("content.inputProfile", ContentInputProfile.OpenKnowledgeFormat.ToString()),
                    BuildInput.FromValue("content.inputKind", ContentInputKind.Auxiliary.ToString())])).ToArray());
    }

    private SiteRoute PublicRoute(string path, string outputPrefix)
    {
        var entry = Catalog?.GetInput(ContentInputPolicy.NormalizePath(path))
            ?? throw new InvalidOperationException("Site publication requires collision-free routes.");
        var prefix = outputPrefix.Length == 0 ? string.Empty : ContentInputPolicy.NormalizePath(outputPrefix) + "/";
        return SiteRoute.ForFile(string.Join('/', (prefix + entry.Route.RelativeOutputPath).Split('/').Select(Uri.EscapeDataString)));
    }

    private static string OutputPrefix(ContentCollectionId collectionId, string? outputPrefix)
    {
        ArgumentNullException.ThrowIfNull(collectionId);
        var prefix = outputPrefix ?? collectionId.Value;
        return prefix.Length == 0 ? string.Empty : ContentInputPolicy.NormalizePath(prefix);
    }

    private void EnsureSupportedPublication()
    {
        if (!SnapshotComplete)
            throw new InvalidOperationException("OKF site publication requires a complete captured bundle snapshot.");
        if (SpecificationVersion is null || Diagnostics.Any(static diagnostic => diagnostic.Id is "OKF010" or "OKF011"))
            throw new InvalidOperationException("OKF site publication requires a supported quoted okf_version in the bundle-root index.md. "
                + string.Join(" ", Diagnostics.Where(static diagnostic => diagnostic.Id is "OKF007" or "OKF010" or "OKF011").Select(static diagnostic => diagnostic.Message)));
    }
}
