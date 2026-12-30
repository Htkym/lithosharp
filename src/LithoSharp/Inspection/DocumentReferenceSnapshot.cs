using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.OpenKnowledge;
using Syntamark;

namespace LithoSharp.Inspection;

internal sealed partial class DocumentReferenceSnapshot
{
    private sealed class Parsed(DocumentReferenceDocument document, MarkdownSyntaxDocument syntax, int bodyStart)
    {
        internal DocumentReferenceDocument Document => document;
        internal MarkdownSyntaxDocument Syntax => syntax;
        internal int BodyStart => bodyStart;
        internal Dictionary<MarkdownHeading, Heading> Headings { get; } = [];
        internal Dictionary<string, MarkdownHeading> Anchors { get; } = new(StringComparer.Ordinal);
        internal IReadOnlyList<MarkdownLink> Links { get; private set; } = [];

        internal void Index(CancellationToken token)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var fact in MarkdownAnalysisAdapter.Published(syntax.Root, syntax.Facts, syntax.Facts.Headings, h => h.RawSpan, token))
            {
                token.ThrowIfCancellationRequested();
                var heading = ContentLoader.CreateHeading(fact.Text.Text ?? string.Empty, fact.RawLevel, ids,
                    MarkdownAnalysisAdapter.HeadingId(fact, syntax.Facts));
                Headings.Add(fact, heading);
                Anchors.Add(heading.Id, fact);
            }
            foreach (var (alias, id) in ContentLoader.HeadingAliases(Headings.Values))
                Anchors.Add(alias, Anchors[id]);
            Links = MarkdownAnalysisAdapter.Published(syntax.Root, syntax.Facts, syntax.Facts.Links, l => l.RawSpan, token);
        }
    }

    private readonly IReadOnlyList<Parsed> parsed;
    private readonly IReadOnlyList<string> manualScopes;
    private readonly MarkdownParseOptions options;
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    public DocumentReferenceSnapshot(ProjectInspectionSnapshot project, IEnumerable<DocumentReferenceDocument> documents,
        bool catalogComplete = false, CancellationToken cancellationToken = default)
    {
        Project = project ?? throw new ArgumentNullException(nameof(project));
        ArgumentNullException.ThrowIfNull(documents);
        options = new MarkdownParseOptions(MarkdownFrontMatterRecovery.TreatAsBody, profileId: project.MarkdownProfileId);
        var captures = documents.Take(65).ToArray();
        if (captures.Any(static document => document is null))
            throw new ArgumentException("Document captures must not contain null.", nameof(documents));
        if (captures.GroupBy(document => PathKey(document.SourcePath), PathComparer).Any(static group => group.Count() != 1))
            throw new ArgumentException("Document captures must have unique physical identities.", nameof(documents));
        if (captures.GroupBy(static document => document.ProjectPath, PathComparer).Any(static group => group.Count() != 1))
            throw new ArgumentException("Project-relative document captures must be unambiguous.", nameof(documents));
        var scopes = new List<string>();
        if (captures.Length > 64)
            scopes.Add("The 64-document editor reference limit was reached; remaining inputs were not inspected.");
        var available = new List<Parsed>();
        long textBytes = 0;
        var nodes = 0;
        foreach (var document in captures.Take(64))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Project.InputFor(document.ProjectPath)?.InputKind == ContentInputKind.Auxiliary)
                continue;
            if (document.IsDynamic || document.ProjectPath.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase))
            {
                scopes.Add("Dynamic MDX references require separate analysis: " + document.SourcePath);
                continue;
            }
            if (!document.ProjectPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                scopes.Add("The input is outside the declared Markdown reference scope: " + document.SourcePath);
                continue;
            }
            if (document.Text.Length > options.MaxInputUtf16 || textBytes + 2L * document.Text.Length > 16 * 1024 * 1024)
            {
                scopes.Add("The bounded editor reference input budget was exceeded: " + document.SourcePath);
                continue;
            }
            var syntax = document.Syntax;
            var bodyStart = syntax?.Facts.BodySpan?.Start ?? 0;
            if (syntax is null)
            {
                var header = MarkdownParser.ScanFrontMatter(document.Text, FrontMatterSplitter.HeaderOptions, cancellationToken);
                if (header.Status != MarkdownParseStatus.Complete
                    || header.State is MarkdownFrontMatterScanState.Unterminated or MarkdownFrontMatterScanState.Unknown)
                {
                    scopes.Add("Unavailable frontmatter boundaries cannot establish editable body ranges: " + document.SourcePath);
                    continue;
                }
                if (header.State == MarkdownFrontMatterScanState.Closed && header.BodySpan is null)
                {
                    scopes.Add("The header has no confirmed body range: " + document.SourcePath);
                    continue;
                }
                bodyStart = header.BodySpan?.Start ?? 0;
                syntax = ParseDocument(document, bodyStart, cancellationToken);
            }
            var count = syntax.Root?.DescendantsAndSelf(cancellationToken).Take(262145 - nodes).Count() ?? 0;
            if (nodes + count > 262144)
            {
                scopes.Add("The editor reference syntax-node budget was exceeded: " + document.SourcePath);
                continue;
            }
            nodes += count;
            textBytes += 2L * document.Text.Length;
            var captured = new Parsed(document, syntax, bodyStart);
            try
            {
                captured.Index(cancellationToken);
                available.Add(captured);
            }
            catch (InvalidDataException failure)
            {
                scopes.Add(document.SourcePath + ": " + failure.Message);
            }
            if (syntax.Facts.Status != MarkdownParseStatus.Complete || syntax.Root is null)
                scopes.Add("Incomplete Markdown analysis cannot certify all references: " + document.SourcePath);
        }
        parsed = Array.AsReadOnly(available.ToArray());
        Documents = Array.AsReadOnly(available.Select(static item => item.Document).ToArray());
        CatalogComplete = catalogComplete;
        foreach (var document in available)
            if (SourceRoutes(document.Document).Count > 1)
                scopes.Add("Multiple acquired public routes require an explicit source-context choice: " + document.Document.SourcePath);
        if (!catalogComplete)
            scopes.Add("The acquired catalog does not establish a complete Markdown input universe.");
        foreach (var route in project.Routes.Where(InSelectedScope))
            if (route.InputKind != ContentInputKind.Auxiliary
                && !available.Any(item => PathComparer.Equals(item.Document.ProjectPath, PathKey(route.SourcePath))))
                scopes.Add("No versioned editor snapshot was supplied for " + route.SourcePath);
        manualScopes = Array.AsReadOnly(scopes.Distinct(StringComparer.Ordinal).ToArray());
    }

    public ProjectInspectionSnapshot Project { get; }
    public IReadOnlyList<DocumentReferenceDocument> Documents { get; }
    public bool CatalogComplete { get; }
    public IReadOnlyList<string> ManualScopes => manualScopes;

    private MarkdownSyntaxDocument ParseDocument(DocumentReferenceDocument document, int bodyStart, CancellationToken cancellationToken)
    {
        var raw = document.Text;
        var bodyOnly = Project.MarkdownProfileId == MarkdownOptions.CommonMarkProfile
            || Project.InputFor(document.ProjectPath)?.InputProfile == ContentInputProfile.OpenKnowledgeFormat;
        if (bodyOnly && bodyStart != 0)
        {
            var projected = raw.ToCharArray();
            for (var index = 0; index < bodyStart; index++)
            {
                if ((index & 127) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                if (projected[index] is not ('\r' or '\n'))
                    projected[index] = ' ';
            }
            raw = new string(projected);
        }
        return MarkdownParser.ParseWithSyntax(raw, Project.ProjectId, document.ProjectPath,
            document.Version.ToString(CultureInfo.InvariantCulture),
            bodyOnly
                ? new MarkdownParseOptions(MarkdownInputKind.Body, profileId: Project.MarkdownProfileId) : options,
            cancellationToken);
    }

    public DocumentReferenceResolution ResolveAt(string sourcePath, int offset, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var document = FindDocument(sourcePath);
        if (document is null || offset < 0 || offset > document.Document.Text.Length)
            return new(DocumentReferenceState.Unavailable, null, []);
        var link = document.Links.Where(link => link.RawSpan.Start >= document.BodyStart && Contains(link.RawSpan, offset))
            .OrderBy(static link => link.RawSpan.Length).FirstOrDefault();
        if (link is not null)
            return Resolve(document, new(document.Document, link, null), cancellationToken);
        var heading = document.Headings.Keys.FirstOrDefault(heading => heading.RawSpan.Start >= document.BodyStart && Contains(heading.RawSpan, offset));
        return heading is null ? new(DocumentReferenceState.Unavailable, null, [])
            : Resolve(document, new(document.Document, null, heading), cancellationToken);
    }

    public IReadOnlyList<DocumentReferenceCompletion> Complete(string sourcePath, string prefix = "", CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(prefix);
        var source = FindDocument(sourcePath);
        if (source is null || SourceRoutes(source.Document).Count != 1)
            return [];
        var sourceRoute = SourceRoutes(source.Document)[0];
        var suggestions = new List<DocumentReferenceCompletion>();
        if (prefix.StartsWith("xref:", StringComparison.Ordinal))
        {
            foreach (var page in Project.Semantics?.Catalog.Pages ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (page.Key.Version == Project.Version && page.Key.Locale == Project.Locale)
                {
                    var text = "xref:" + page.Key.Id;
                    if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        suggestions.Add(new(page.Key.Collection + ": " + page.Key.Id, text,
                            Target(RouteFor(page), null)));
                }
            }
        }
        else if (prefix.Contains('#'))
        {
            var marker = prefix.IndexOf('#');
            var destination = prefix[..marker];
            var candidates = ResolveDestination(source, destination, cancellationToken).Candidates;
            foreach (var target in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var document = FindProjectDocument(target.Route.SourcePath);
                if (document?.Syntax.Facts.Status != MarkdownParseStatus.Complete)
                    continue;
                foreach (var heading in document.Headings.Values)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var text = destination + "#" + EncodeAnchor(heading.Id);
                    if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        suggestions.Add(new(heading.Text, text, Target(target.Route, Uri.EscapeDataString(heading.Id))));
                }
            }
        }
        else
        {
            foreach (var route in Project.Routes.Where(InSelectedScope))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (sourceRoute.InputProfile == ContentInputProfile.OpenKnowledgeFormat)
                {
                    if (!SameInputRoot(sourceRoute, route) || sourceRoute.InputPath is null || route.InputPath is null)
                        continue;
                    var inputText = prefix.StartsWith('/') ? "/" + EncodePath(route.InputPath)
                        : EncodePath(RelativeProjectPath(sourceRoute.InputPath, route.InputPath));
                    if (prefix.StartsWith("./", StringComparison.Ordinal) && !inputText.StartsWith('.'))
                        inputText = "./" + inputText;
                    if (inputText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        suggestions.Add(new(route.InputKind + ": " + route.InputPath + " (" + route.PublicPath + ")", inputText, Target(route, null)));
                    continue;
                }
                var relative = RelativeProjectPath(source.Document.ProjectPath, PathKey(route.SourcePath));
                var relativeText = EncodePath(relative);
                var aliased = Project.Routes.Where(InSelectedScope).Where(candidate =>
                    PathComparer.Equals(PathKey(candidate.SourcePath), PathKey(route.SourcePath)))
                    .Select(static candidate => candidate.PublicPath).Distinct(StringComparer.Ordinal).Skip(1).Any();
                var text = prefix.StartsWith('/') || aliased ? route.PublicPath : relativeText;
                if (prefix.StartsWith("./", StringComparison.Ordinal) && !text.StartsWith('.'))
                {
                    if (!text.StartsWith('/'))
                        text = "./" + text;
                    relativeText = "./" + relativeText;
                }
                if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || aliased && relativeText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    suggestions.Add(new(route.Collection + "/" + route.Version + "/" + route.Locale + ": " + route.SourcePath + " (" + route.PublicPath + ")",
                        text, Target(route, null)));
            }
        }
        return Array.AsReadOnly(suggestions.OrderBy(static suggestion => suggestion.InsertText, StringComparer.Ordinal)
            .ThenBy(static suggestion => suggestion.Label, StringComparer.Ordinal).ToArray());
    }

    public DocumentReferenceSearch FindReferences(string sourcePath, int offset, bool includeDeclaration = false, CancellationToken cancellationToken = default)
    {
        var resolution = ResolveAt(sourcePath, offset, cancellationToken);
        if (resolution.State != DocumentReferenceState.Resolved)
            return new(resolution.State, [], manualScopes);
        var target = resolution.Candidates[0];
        var locations = new List<DocumentReferenceLocation>();
        foreach (var document in parsed)
            foreach (var link in document.Links)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = Resolve(document, new(document.Document, link, null), cancellationToken);
                if (candidate.State == DocumentReferenceState.Resolved && SameTarget(target, candidate.Candidates[0], target.Anchor is not null))
                    locations.Add(new(document.Document.SourcePath, link.RawSpan.Start, link.RawSpan.Length));
            }
        if (includeDeclaration && target.Location is not null)
            locations.Add(target.Location);
        return new(DocumentReferenceState.Resolved,
            locations.DistinctBy(static location => (location.SourcePath, location.Start, location.Length)), manualScopes);
    }
}
