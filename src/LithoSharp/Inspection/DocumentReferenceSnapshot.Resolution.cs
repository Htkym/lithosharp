using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LithoSharp.Content;
using LithoSharp.OpenKnowledge;
using Syntamark;

namespace LithoSharp.Inspection;

internal sealed partial class DocumentReferenceSnapshot
{
    private DocumentReferenceResolution Resolve(Parsed document, DocumentReferenceOccurrence occurrence, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sources = SourceRoutes(document.Document);
        var headingId = occurrence.Heading is { } heading ? Uri.EscapeDataString(document.Headings[heading].Id) : null;
        if (sources.Count != 1)
            return new(sources.Count > 1 ? DocumentReferenceState.Ambiguous : DocumentReferenceState.Unavailable,
                occurrence, sources.Select(route => Target(route, headingId)));
        if (headingId is not null)
            return new(DocumentReferenceState.Resolved, occurrence, [Target(sources[0], headingId)]);
        if (sources[0].InputProfile == ContentInputProfile.OpenKnowledgeFormat && occurrence.Link is { } link)
        {
            var relations = sources[0].Relations.Where(relation => relation.Target == link.Target && relation.IsImage == link.Image)
                .DistinctBy(static relation => (relation.Target, relation.TargetSourcePath, relation.Kind, relation.IsImage)).ToArray();
            if (relations.Length > 1)
                return new(DocumentReferenceState.Ambiguous, occurrence, []);
            if (relations.Length == 1)
                return ResolveRelation(sources[0], relations[0], occurrence, cancellationToken);
        }
        var resolved = ResolveDestination(document, occurrence.Link?.Target, cancellationToken);
        return new(resolved.State, occurrence, resolved.Candidates, resolved.Relation);
    }

    private DocumentReferenceResolution ResolveRelation(ProjectRouteCandidate source, ProjectReferenceRelation relation,
        DocumentReferenceOccurrence occurrence, CancellationToken cancellationToken)
    {
        if (relation.Kind is OkfLinkKind.Unresolved or OkfLinkKind.OutsideBundle or OkfLinkKind.External
            || relation.TargetSourcePath is null)
            return new(DocumentReferenceState.Unavailable, occurrence, [], relation);
        var anchor = Fragment(relation.Target);
        var targets = new List<DocumentReferenceTarget>();
        foreach (var route in Project.Routes.Where(InSelectedScope))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (SameInputRoot(source, route) && PathComparer.Equals(PathKey(route.SourcePath), PathKey(relation.TargetSourcePath))
                && (relation.Kind == OkfLinkKind.Concept && route.InputKind == ContentInputKind.Concept
                    || relation.Kind == OkfLinkKind.ReservedDocument && route.InputKind is ContentInputKind.Index or ContentInputKind.Log
                    || relation.Kind == OkfLinkKind.Auxiliary && route.InputKind == ContentInputKind.Auxiliary))
                targets.Add(Target(route, anchor));
        }
        return new(TargetState(targets, anchor, unavailableWhenMissing: true), occurrence, targets, relation);
    }

    private DocumentReferenceResolution ResolveDestination(Parsed source, string? destination, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (destination is null)
            return new(DocumentReferenceState.Unavailable, null, []);
        var xref = destination.StartsWith("xref:", StringComparison.Ordinal);
        var hash = xref ? -1 : destination.IndexOf('#');
        var fragment = xref ? null : Fragment(destination);
        var path = xref ? destination : (hash < 0 ? destination : destination[..hash]).Split('?')[0];
        var sourceRoutes = SourceRoutes(source.Document);
        if (sourceRoutes.Count != 1)
            return new(sourceRoutes.Count > 1 ? DocumentReferenceState.Ambiguous : DocumentReferenceState.Unavailable, null, []);
        var sourceRoute = sourceRoutes[0];
        IEnumerable<ProjectRouteCandidate> matches;
        if (sourceRoute.InputProfile == ContentInputProfile.OpenKnowledgeFormat)
        {
            if (sourceRoute.InputPath is null || sourceRoute.InputRoot is null)
                return new(DocumentReferenceState.Unavailable, null, []);
            var inputPath = ResolveProjectPath(sourceRoute.InputPath, path);
            matches = Project.Routes.Where(InSelectedScope).Where(route => SameInputRoot(sourceRoute, route)
                && inputPath is not null && route.InputPath is not null && PathComparer.Equals(PathKey(route.InputPath), inputPath));
        }
        else if (path.StartsWith("xref:", StringComparison.Ordinal))
        {
            var id = path[5..];
            matches = (Project.Semantics?.Catalog.Pages ?? []).Where(page => page.Key.Version == Project.Version
                && page.Key.Locale == Project.Locale && page.Key.Id == id).SelectMany(RoutesFor).Distinct();
            if (Project.Semantics is null)
                return new(DocumentReferenceState.Unavailable, null, []);
        }
        else
        {
            if (path.StartsWith("//", StringComparison.Ordinal) || Uri.TryCreate(path, UriKind.Absolute, out var absolute)
                && !path.StartsWith('/') && absolute.Scheme != Uri.UriSchemeFile)
                return new(DocumentReferenceState.Unavailable, null, []);
            var projectPath = ResolveProjectPath(source.Document.ProjectPath, path);
            var publicPath = ResolvePublicPath(source, path);
            matches = Project.Routes.Where(InSelectedScope)
                .Concat((Project.Semantics?.Catalog.Pages ?? []).Where(page => page.Key.Version == Project.Version
                    && page.Key.Locale == Project.Locale).SelectMany(RoutesFor)).Distinct().Where(route =>
                projectPath is not null && PathComparer.Equals(PathKey(route.SourcePath), projectPath)
                || publicPath is not null && UrlKey(route.PublicPath) == publicPath);
        }
        var targets = matches
            .Select(route =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Target(route, fragment);
            }).ToArray();
        var state = TargetState(targets, fragment, !CatalogComplete || xref || sourceRoute.InputProfile == ContentInputProfile.OpenKnowledgeFormat);
        return new(state, null, targets);
    }

    private DocumentReferenceState TargetState(IReadOnlyList<DocumentReferenceTarget> targets, string? fragment, bool unavailableWhenMissing) =>
        targets.Count > 1 ? DocumentReferenceState.Ambiguous : targets.Count == 0
            ? unavailableWhenMissing ? DocumentReferenceState.Unavailable : DocumentReferenceState.Unresolved
            : fragment is not null && targets[0].InputKind != ContentInputKind.Auxiliary && targets[0].Location is null
                ? FindProjectDocument(targets[0].Route.SourcePath)?.Syntax.Facts.Status == MarkdownParseStatus.Complete
                    ? DocumentReferenceState.Unresolved : DocumentReferenceState.Unavailable : DocumentReferenceState.Resolved;

    private static string? Fragment(string? destination)
    {
        var hash = destination?.IndexOf('#') ?? -1;
        return hash < 0 || hash == destination!.Length - 1 ? null : destination[(hash + 1)..];
    }

    private static bool SameInputRoot(ProjectRouteCandidate left, ProjectRouteCandidate right) =>
        left.InputProfile == ContentInputProfile.OpenKnowledgeFormat && right.InputProfile == ContentInputProfile.OpenKnowledgeFormat
        && left.InputRoot is not null && right.InputRoot is not null
        && PathComparer.Equals(PathKey(left.InputRoot).TrimEnd('/'), PathKey(right.InputRoot).TrimEnd('/'));

    private DocumentReferenceTarget Target(ProjectRouteCandidate route, string? anchor)
    {
        var document = FindProjectDocument(route.SourcePath);
        var id = anchor is null ? null : Uri.UnescapeDataString(anchor);
        if (id is null || document is null)
            return new(route, id, document is null ? null : new DocumentReferenceLocation(document.Document.SourcePath, 0, 0));
        var heading = document.Anchors.GetValueOrDefault(id);
        if (heading is null)
            return new(route, id, null);
        var span = HeadingContent(document, heading);
        var published = document.Headings[heading];
        return new(route, published.Id, new DocumentReferenceLocation(document.Document.SourcePath, span.Start, span.Length))
        {
            RenameText = document.Document.Text.AsSpan(span.Start, span.Length).SequenceEqual(published.Text) ? published.Text : null,
        };
    }

    private static SourceSpan HeadingContent(Parsed document, MarkdownHeading heading)
    {
        var span = heading.TextRawSpan ?? heading.RawSpan;
        if (document.Headings[heading] is { Explicit: true } published)
        {
            var suffix = " {#" + published.Id + "}";
            if (document.Document.Text.AsSpan(span.Start, span.Length).EndsWith(suffix, StringComparison.Ordinal))
                return new SourceSpan(span.Start, span.Length - suffix.Length);
        }
        return span;
    }

    private ProjectRouteCandidate RouteFor(Documentation.DocumentPage page) => Project.Routes.FirstOrDefault(route =>
            route.Collection == page.Key.Collection && route.Version == page.Key.Version && route.Locale == page.Key.Locale
            && route.PublicPath == page.Route.PublicPath)
        ?? new(page.SourcePath, page.Route.PublicPath, Project.ProjectId, page.Key.Collection, page.Key.Version,
            page.Key.Locale, Documentation.DocumentPublicationState.Published);

    private IEnumerable<ProjectRouteCandidate> RoutesFor(Documentation.DocumentPage page)
    {
        var candidates = Project.Routes.Where(route => route.Collection == page.Key.Collection && route.Version == page.Key.Version
            && route.Locale == page.Key.Locale && route.PublicPath == page.Route.PublicPath).ToArray();
        return candidates.Length == 0 ? [RouteFor(page)] : candidates;
    }

    private IReadOnlyList<ProjectRouteCandidate> SourceRoutes(DocumentReferenceDocument document) =>
        Project.Routes.Where(InSelectedScope).Where(route => PathComparer.Equals(PathKey(route.SourcePath), document.ProjectPath)).ToArray();
    private bool InSelectedScope(ProjectRouteCandidate route) => route.ProjectId == Project.ProjectId
        && route.Collection == Project.Collection && route.Version == Project.Version && route.Locale == Project.Locale;
    private Parsed? FindDocument(string sourcePath) => parsed.FirstOrDefault(item => PathComparer.Equals(PathKey(item.Document.SourcePath), PathKey(sourcePath)));
    private Parsed? FindProjectDocument(string projectPath) => parsed.FirstOrDefault(item => PathComparer.Equals(item.Document.ProjectPath, PathKey(projectPath)));
    internal static string PathKey(string path) => path.Replace('\\', '/').Normalize(NormalizationForm.FormC);
    private static bool Contains(SourceSpan span, int offset) => span.Start <= offset && offset <= span.End;
    private static string? Decode(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value).Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
    private static string? UrlKey(string path) => Decode(path);
    private string? ResolvePublicPath(Parsed source, string path)
    {
        var routes = SourceRoutes(source.Document);
        if (routes.Count != 1 || !routes[0].PublicPath.StartsWith('/'))
            return null;
        return Uri.TryCreate("https://catalog.invalid" + routes[0].PublicPath, UriKind.Absolute, out var baseUri)
            && Uri.TryCreate(baseUri, path, out var resolved)
            && resolved.Host == "catalog.invalid" ? UrlKey(resolved.AbsolutePath) : null;
    }
    private static bool SameTarget(DocumentReferenceTarget left, DocumentReferenceTarget right, bool includeAnchor) =>
        left.Route.ProjectId == right.Route.ProjectId && left.Route.Collection == right.Route.Collection
        && left.Route.Version == right.Route.Version && left.Route.Locale == right.Route.Locale
        && PathComparer.Equals(PathKey(left.Route.SourcePath), PathKey(right.Route.SourcePath))
        && (!includeAnchor || left.Anchor == right.Anchor);

    private static string? ResolveProjectPath(string source, string destination)
    {
        if (destination.Length == 0)
            return source;
        var pieces = destination.StartsWith('/') ? new List<string>() : source.Split('/').SkipLast(1).ToList();
        foreach (var segment in destination.Split('/'))
        {
            var decoded = Decode(segment);
            if (decoded is null || decoded.IndexOfAny(['/', '\\', '\0', ':']) >= 0)
                return null;
            if (decoded.Length == 0 || decoded == ".")
                continue;
            if (decoded == "..")
            {
                if (pieces.Count == 0)
                    return null;
                pieces.RemoveAt(pieces.Count - 1);
            }
            else
                pieces.Add(decoded);
        }
        return pieces.Count == 0 ? "index.md" : string.Join('/', pieces) + (destination.EndsWith('/') ? "/index.md" : string.Empty);
    }

    private static string RelativeProjectPath(string from, string to)
    {
        var origin = from.Split('/').SkipLast(1).ToArray();
        var target = to.Split('/');
        var common = 0;
        while (common < origin.Length && common < target.Length && PathComparer.Equals(origin[common], target[common]))
            common++;
        return string.Join('/', Enumerable.Repeat("..", origin.Length - common).Concat(target.Skip(common)));
    }
    private static string EncodePath(string path) => string.Join('/', path.Split('/').Select(segment => segment is "." or ".." ? segment : Uri.EscapeDataString(segment)));
}
