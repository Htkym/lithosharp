using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.Inspection;

namespace LithoSharp.LanguageServer;

public sealed partial class LspServer
{
    private static readonly StringComparer FileNames = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, HashSet<string>?> diskHeadings = new(FileNames);
    private readonly Dictionary<string, IndexedDocument> liveDocuments = new(FileNames);
    private readonly Dictionary<LinkTarget, HashSet<string>> backlinks = [];
    private readonly HashSet<string> workspaceRoots = new(FileNames);
    private readonly HashSet<string> declarativeRoots = new(FileNames);
    private readonly Channel<string> workspaceChanges = Channel.CreateUnbounded<string>(new() { SingleReader = true });
    private readonly CancellationTokenSource indexLifetime = new();
    private Task? indexing;
    private bool workspaceReady;

    private sealed record IndexedLink(LinkTarget Target, string? Anchor)
    {
        internal readonly HashSet<DocumentLinkInfo> Occurrences = [];
    }

    private sealed record IndexedDocument(DocumentBuffer Buffer, HashSet<string>? Headings, SiteDiagnostic[] Errors,
        Dictionary<string, IndexedLink> Links, Dictionary<LinkTarget, int> Targets, SiteDirectory? Configuration)
    {
        internal DocumentInfo Facts { get; } = Buffer.Facts!;
        internal ParagraphInspection? Paragraph { get; } = Buffer.Paragraph;
        internal ProjectContextEntry? Context { get; } = Buffer.InspectionContext;
    }

    private static string? FileName(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var value) || !value.IsFile || value.IsUnc)
            return null;
        try
        {
            return Path.GetFullPath(UriPath(uri));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    private void ConfigureWorkspace(JsonElement parameters)
    {
        if (indexing is not null)
            return;
        if (Capability(parameters, "workspaceFolders") is { ValueKind: JsonValueKind.Array } folders)
        {
            foreach (var folder in folders.EnumerateArray())
                if (folder.ValueKind == JsonValueKind.Object && TryString(folder, "uri", out var uri))
                    AddRoot(uri);
        }
        else if (Capability(parameters, "rootUri") is { ValueKind: JsonValueKind.String } root)
            AddRoot(root.GetString()!);

        void AddRoot(string uri)
        {
            if (FileName(uri) is { } path && Path.GetPathRoot(path) != path && Directory.Exists(path))
            {
                path = Path.TrimEndingDirectorySeparator(path);
                workspaceRoots.Add(path);
                ReadSite(path);
            }
        }
    }

    private static bool Ignored(string part) => part.StartsWith('.') || part is "bin" or "obj" or "node_modules" or "dist";

    private string? WorkspaceRoot(string path)
    {
        string? match = null;
        foreach (var root in workspaceRoots)
        {
            if (match is not null && root.Length <= match.Length)
                continue;
            var relative = Path.GetRelativePath(root, path);
            if (!Path.IsPathRooted(relative) && !relative.Split(Path.DirectorySeparatorChar).Any(Ignored))
                match = root;
        }
        return match;
    }

    private void WatchedFilesChanged(JsonElement parameters)
    {
        if (workspaceRoots.Count == 0 || Capability(parameters, "changes") is not { ValueKind: JsonValueKind.Array } changes)
            return;
        foreach (var change in changes.EnumerateArray())
            if (change.ValueKind == JsonValueKind.Object && TryString(change, "uri", out var uri)
                && FileName(uri) is { } path && WorkspaceRoot(path) is { } root
                && (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || FileNames.Equals(path, Path.Combine(root, "lithosharp.json"))))
                workspaceChanges.Writer.TryWrite(path);
    }

    private async Task IndexWorkspaceAsync()
    {
        var token = indexLifetime.Token;
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var pending = new Stack<string>(workspaceRoots);
        try
        {
            while (pending.TryPop(out var folder))
            {
                try
                {
                    foreach (var file in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
                    {
                        token.ThrowIfCancellationRequested();
                        if (Ignored(file.Name))
                            continue;
                        if (file is DirectoryInfo)
                            pending.Push(file.FullName);
                        else if (file.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
                            IndexFile(file.FullName, token);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    StdioTransport.Log($"Cannot enumerate Markdown inputs in '{folder}': {error.Message}");
                }
            }
            lock (stateGate)
            {
                token.ThrowIfCancellationRequested();
                workspaceReady = true;
                foreach (var document in liveDocuments.Values)
                    PublishLinks(document);
            }
            await foreach (var path in workspaceChanges.Reader.ReadAllAsync(token).ConfigureAwait(false))
                if (FileNames.Equals(Path.GetFileName(path), "lithosharp.json"))
                    ReadSite(Path.GetDirectoryName(path)!);
                else
                    IndexFile(path, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void IndexFile(string path, CancellationToken token)
    {
        if (WorkspaceRoot(path) is not { } root)
            return;
        HashSet<string>? headings = null;
        PageRoute? page = null;
        var exists = true;
        try
        {
            using var file = BuildInputFingerprint.OpenVerifiedContainedRead(root, path, share: FileShare.Read | FileShare.Delete);
            if (file.Length <= 8 * 1024 * 1024)
            {
                using var reader = new StreamReader(file, new UTF8Encoding(false, true));
                var inspection = DocumentInspection.Inspect(path, reader.ReadToEnd(),
                    new DocumentInspectionOptions { Markdown = new MarkdownOptions { ProfileId = MarkdownOptions.DocumentationProfile } }, token);
                headings = Headings(inspection, []);
                page = PageRoute.From(inspection);
            }
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            exists = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            StdioTransport.Log($"Cannot index headings in '{path}': {error.Message}");
        }
        lock (stateGate)
        {
            token.ThrowIfCancellationRequested();
            if (exists)
            {
                diskHeadings[path] = headings;
                diskPages[path] = page;
            }
            else
            {
                diskHeadings.Remove(path);
                diskPages.Remove(path);
            }
            if (!liveDocuments.ContainsKey(path))
            {
                var change = SetRoute(path, page);
                if (workspaceReady)
                    PublishDependents(path, change.Removed);
            }
        }
    }

    private static HashSet<string>? Headings(DocumentInfo info, List<SiteDiagnostic> errors)
    {
        if (info.Diagnostics.Any(item => item.Id == MarkdownAnalysisAdapter.IncompleteAnalysisDiagnosticId))
            return null;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var headings = new List<Heading>(info.Headings.Count);
        foreach (var heading in info.Headings)
        {
            try
            {
                headings.Add(ContentLoader.CreateHeading(heading.Text, heading.RawLevel, ids));
            }
            catch (InvalidDataException error)
            {
                errors.Add(new SiteDiagnostic("LMD004", SiteDiagnosticSeverity.Error, error.Message, heading.Location));
            }
        }
        ids.UnionWith(ContentLoader.LegacyHeadingIds(headings));
        if (!ContentLoader.HasLeadingH1(info.MarkdownSyntax))
            ids.Add("page-title");
        if (info.FrontMatter.TryGetValue("aliases", out var aliases))
        {
            if (aliases is IEnumerable<object?> names)
                ids.UnionWith(names.OfType<string>().Select(name => name.TrimStart('#')));
            else if (aliases is string alias)
                ids.Add(alias.TrimStart('#'));
        }
        return ids;
    }

    private (LinkTarget? Target, string? Anchor) ResolveLink(DocumentFile source, ProjectContextEntry? context, string url)
    {
        var hash = url.IndexOf('#');
        var anchor = hash >= 0 && hash < url.Length - 1 ? Uri.UnescapeDataString(url[(hash + 1)..]) : null;
        var end = url.AsSpan().IndexOfAny('?', '#');
        var destination = end < 0 ? url : url[..end];
        if (destination.Length == 0)
            return (new LinkTarget(source.Path), anchor);
        if (destination.StartsWith('/'))
            return (context?.Targets.GetValueOrDefault(destination) is { } file
                ? new LinkTarget(file) : RouteForLink(source.Root, destination), anchor);
        if (!destination.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || Uri.TryCreate(destination, UriKind.Absolute, out _))
            return default;
        try
        {
            var decoded = Uri.UnescapeDataString(destination);
            return Path.IsPathRooted(decoded) ? default : (new LinkTarget(Path.GetFullPath(decoded, Path.GetDirectoryName(source.Path)!)), anchor);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            return default;
        }
    }

    private void UpdateLinks(DocumentBuffer buffer)
    {
        if (buffer.File is not { } file)
        {
            PublishLinks(new IndexedDocument(buffer, null, [], [], [], null));
            return;
        }
        var path = file.Path;
        var info = buffer.Facts!;
        liveDocuments.TryGetValue(path, out var previous);
        HashSet<string>? ids;
        SiteDiagnostic[] errors;
        if (previous is not null && ReferenceEquals(previous.Facts.Body, info.Body)
            && Equals(previous.Facts.FrontMatter.GetValueOrDefault("aliases"), info.FrontMatter.GetValueOrDefault("aliases")))
        {
            ids = previous.Headings;
            errors = previous.Errors;
        }
        else
        {
            var issues = new List<SiteDiagnostic>();
            ids = Headings(info, issues);
            errors = issues.ToArray();
        }
        IndexedDocument current;
        var site = file.Root is { } root ? sites.GetValueOrDefault(root) : null;
        if (previous is not null && ReferenceEquals(previous.Configuration, site) && ReferenceEquals(previous.Context, buffer.InspectionContext)
            && ReferenceEquals(previous.Facts.Body, info.Body)
            && (previous.Paragraph is null || previous.Paragraph.Line == buffer.Paragraph?.Line))
        {
            current = new(buffer, ids, errors, previous.Links, previous.Targets, site);
            if (buffer.Paragraph is { } changed && !ReferenceEquals(previous.Paragraph, changed))
            {
                foreach (var old in previous.Paragraph?.Links ?? info.Links)
                    if (old.Location?.Line == changed.Line && current.Links.TryGetValue(old.Url, out var edge)
                        && edge.Occurrences.Remove(old) && edge.Occurrences.Count == 0)
                    {
                        current.Links.Remove(old.Url);
                        var target = edge.Target;
                        if (--current.Targets[target] == 0)
                        {
                            current.Targets.Remove(target);
                            RemoveBacklink(target, path);
                        }
                    }
                foreach (var link in changed.Links)
                    Add(link);
            }
        }
        else
        {
            if (previous is not null)
                ForgetLinks(path, previous);
            current = new(buffer, ids, errors, new(StringComparer.Ordinal), [], site);
            foreach (var link in info.Links)
                if (buffer.Paragraph is null || link.Location?.Line != buffer.Paragraph.Line)
                    Add(link);
            if (buffer.Paragraph is { } paragraph)
                foreach (var link in paragraph.Links)
                    Add(link);
        }
        liveDocuments[path] = current;
        var address = ReferenceEquals(previous?.Facts, info) ? default : SetRoute(path, PageRoute.From(info));
        PublishLinks(current);
        if (address.Changed || ids is null || previous?.Headings is null || !ids.SetEquals(previous.Headings))
            PublishDependents(path, address.Removed);

        void Add(DocumentLinkInfo link)
        {
            if (link.IsImage || link.Location?.Line is null || link.RawText.StartsWith("[^", StringComparison.Ordinal))
                return;
            if (!current.Links.TryGetValue(link.Url, out var resolved))
            {
                var (destination, anchor) = ResolveLink(file, buffer.InspectionContext, link.Url);
                if (destination is not { } target)
                    return;
                current.Links.Add(link.Url, resolved = new IndexedLink(target, anchor));
                current.Targets[target] = current.Targets.GetValueOrDefault(target) + 1;
                if (!backlinks.TryGetValue(target, out var sources))
                    backlinks[target] = sources = new HashSet<string>(FileNames);
                sources.Add(path);
            }
            resolved.Occurrences.Add(link);
        }
    }

    private void ForgetLinks(string path, IndexedDocument document)
    {
        liveDocuments.Remove(path);
        foreach (var target in document.Targets.Keys)
            RemoveBacklink(target, path);
    }

    private void RemoveBacklink(LinkTarget target, string path)
    {
        if (backlinks.TryGetValue(target, out var sources) && sources.Remove(path) && sources.Count == 0)
            backlinks.Remove(target);
    }

    private void PublishLinks(IndexedDocument document)
    {
        var buffer = document.Buffer;
        if (!buffers.TryGetValue(buffer.Uri, out var latest) || !ReferenceEquals(latest, buffer)
            || buffer.InspectionGeneration != clientContextGeneration || !ReferenceEquals(ContextFor(buffer.Uri), buffer.InspectionContext))
            return;
        var noHeaderRequired = buffer.InspectionContext is null && buffer.File?.Root is { } root && declarativeRoots.Contains(root);
        List<SiteDiagnostic> diagnostics = [];
        foreach (var item in document.Facts.Diagnostics)
            if (item.Location?.Line is not null && item.Location.FilePath == document.Facts.SourcePath
                && (!noHeaderRequired || item.Id != MarkdownContentDiagnosticIds.MissingFrontMatter))
                diagnostics.Add(item);
        diagnostics.AddRange(document.Errors);
        if (buffer.Proofreading is { } result)
            diagnostics.AddRange(result.Findings.Select(item => item.Diagnostic).Where(item => item.Location?.Line is not null));
        foreach (var edge in document.Links.Values)
        {
            string? target = edge.Target.Path;
            if (edge.Target.Route is not null)
            {
                routeFiles.TryGetValue(edge.Target, out var files);
                if (files?.Count > 1)
                    continue;
                target = files?.FirstOrDefault();
            }
            HashSet<string>? anchors;
            if (target is not null && liveDocuments.TryGetValue(target, out var open))
                anchors = open.Headings;
            else if (target is null || !diskHeadings.TryGetValue(target, out anchors))
            {
                if (workspaceReady && (target is null || WorkspaceRoot(target) is not null))
                    foreach (var link in edge.Occurrences)
                        diagnostics.Add(new SiteDiagnostic("LMD003", SiteDiagnosticSeverity.Error,
                            $"Missing document '{link.Url}'.", link.Location));
                continue;
            }
            if (anchors is not null && edge.Anchor is not null && !anchors.Contains(edge.Anchor))
                foreach (var link in edge.Occurrences)
                    diagnostics.Add(new SiteDiagnostic("LMD005", SiteDiagnosticSeverity.Error,
                        $"Missing heading anchor '{link.Url}'.", link.Location));
        }
        Publish(buffer.Uri, buffer.Version, diagnostics, buffer.OpenGeneration, clientContextGeneration);
    }
}
