using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Inspection;

namespace LithoSharp.LanguageServer;

public sealed partial class LspServer
{
    private readonly record struct LinkTarget(string Path, string? Route = null)
    {
        public bool Equals(LinkTarget other) => FileNames.Equals(Path, other.Path) && Route == other.Route;
        public override int GetHashCode() => HashCode.Combine(FileNames.GetHashCode(Path), Route);
    }

    private readonly record struct PageRoute(string? Custom)
    {
        internal static PageRoute? From(DocumentInfo? info)
        {
            if (info is null || bool.TryParse(info.FrontMatter.GetValueOrDefault("draft")?.ToString(), out var draft) && draft)
                return null;
            return new(info.FrontMatter.GetValueOrDefault("route") as string);
        }
    }

    private sealed record SiteDirectory(DocsSite Site, string Content, string Prefix);
    private readonly Dictionary<string, SiteDirectory> sites = new(FileNames);
    private readonly Dictionary<string, PageRoute?> diskPages = new(FileNames);
    private readonly Dictionary<string, LinkTarget> fileRoutes = new(FileNames);
    private readonly Dictionary<LinkTarget, HashSet<string>> routeFiles = [];

    private void ReadSite(string root)
    {
        var path = Path.Combine(root, "lithosharp.json");
        SiteDirectory? next = null;
        var exists = File.Exists(path);
        if (exists)
        {
            try
            {
                using var config = BuildInputFingerprint.OpenVerifiedContainedRead(root, path, share: FileShare.Read | FileShare.Delete);
                if (config.Length <= 1024 * 1024 && JsonSerializer.Deserialize(config, SiteJson.Default.DocsSite) is { } site)
                {
                    site.Validate();
                    var prefix = Routing.SiteRoute.ForDirectoryIndex(site.RoutePrefix.Trim('/'), site.Site.BaseUrl).PublicPath;
                    next = new(site, Path.GetFullPath(site.ContentDir, root), prefix);
                }
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or IOException
                or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                StdioTransport.Log($"Cannot index routes from '{path}': {error.Message}");
            }
        }
        lock (stateGate)
        {
            if (exists)
                declarativeRoots.Add(root);
            else
                declarativeRoots.Remove(root);
            if (next is null)
                sites.Remove(root);
            else
                sites[root] = next;
            if (!workspaceReady)
                return;
            foreach (var (file, metadata) in diskPages)
                if (!liveDocuments.ContainsKey(file) && FileNames.Equals(root, WorkspaceRoot(file)))
                    SetRoute(file, metadata);
            var opened = liveDocuments.Where(pair => FileNames.Equals(root, WorkspaceRoot(pair.Key))).ToArray();
            foreach (var (file, document) in opened)
                SetRoute(file, PageRoute.From(document.Facts));
            foreach (var (_, document) in opened)
                if (buffers.TryGetValue(document.Buffer.Uri, out var latest) && ReferenceEquals(latest, document.Buffer))
                    UpdateLinks(latest);
        }
    }

    private LinkTarget? RouteForFile(string path, PageRoute? metadata)
    {
        if (metadata is null || sites.Count == 0 || WorkspaceRoot(path) is not { } root || !sites.TryGetValue(root, out var directory))
            return null;
        var relative = Path.GetRelativePath(directory.Content, path).Replace('\\', '/');
        if (Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal))
            return null;
        try
        {
            return new(root, RouteGraph.RouteFor(directory.Site, relative, metadata.Value.Custom).PublicPath);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or UriFormatException)
        {
            return null;
        }
    }

    private LinkTarget? RouteForLink(string? root, string destination)
    {
        if (root is null || destination.StartsWith("//", StringComparison.Ordinal)
            || !sites.TryGetValue(root, out var directory))
            return null;
        var origin = directory.Site.BaseUri;
        var value = destination.StartsWith(origin.AbsolutePath, StringComparison.Ordinal)
            ? destination : origin.AbsolutePath + destination[1..];
        if (!Uri.TryCreate(origin, value, out var uri) || uri.Host != origin.Host)
            return null;
        var route = uri.AbsolutePath;
        if (!route.StartsWith(directory.Prefix, StringComparison.Ordinal)
            || route == origin.AbsolutePath || route == origin.AbsolutePath + "index.html" || route == origin.AbsolutePath + "404.html"
            || route == origin.AbsolutePath + "search.html")
            return null;
        return route.EndsWith('/') || route.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            ? new(root, route) : null;
    }

    private (bool Changed, LinkTarget? Removed) SetRoute(string path, PageRoute? metadata)
    {
        var next = RouteForFile(path, metadata);
        LinkTarget? removed = null;
        if (fileRoutes.TryGetValue(path, out var previous))
        {
            if (previous == next)
                return default;
            removed = previous;
            fileRoutes.Remove(path);
            var files = routeFiles[previous];
            files.Remove(path);
            if (files.Count == 0)
                routeFiles.Remove(previous);
        }
        if (next is { } current)
        {
            fileRoutes[path] = current;
            if (!routeFiles.TryGetValue(current, out var files))
                routeFiles[current] = files = new(FileNames);
            files.Add(path);
        }
        return (next is not null || removed is not null, removed);
    }

    private void PublishDependents(string path, LinkTarget? previous)
    {
        HashSet<string> published = new(FileNames);
        NotifySources(new(path));
        if (previous is { } removed)
            NotifySources(removed);
        if (fileRoutes.TryGetValue(path, out var current))
            NotifySources(current);

        void NotifySources(LinkTarget target)
        {
            if (backlinks.TryGetValue(target, out var sources))
                foreach (var source in sources)
                    if (!FileNames.Equals(source, path) && published.Add(source) && liveDocuments.TryGetValue(source, out var document))
                        PublishLinks(document);
        }
    }
}
