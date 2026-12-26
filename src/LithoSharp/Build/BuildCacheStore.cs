using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LithoSharp.Quality;
using LithoSharp.Searching;

namespace LithoSharp;

internal sealed record StageCacheIndex(string CompilerVersion, string ConfigHash, FileStamp[] Inputs, FileStamp[] Outputs,
    string? ApiStamp, string? CardsStamp, string? MdxStamp)
{
    public string OpenApiStamp { get; init; } = "";
    public string Structure { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    public FileStamp[] Dependencies { get; init; } = [];
    public FileStamp[] Includes { get; init; } = [];
}

internal sealed record CachedArticle(string Path, string Title, string? Route, string Description,
    string[] Aliases, string[] Symbols, string Html, string[] Warnings, Heading[] Toc,
    SearchSection[] Sections, string[] Ids, Reference[] Links, Dictionary<string, string> Related, byte[] MarkdownUtf8)
{
    public VerifySnippet[]? Snippets { get; init; }
    public FileStamp[]? Includes { get; init; }
    public Dictionary<string, string?>? Targets { get; init; }

    internal static CachedArticle Capture(Article article, Dictionary<string, GuidePage>? destinations = null)
    {
        var page = article.Source;
        var facts = article.Facts;
        var links = facts.Links.Select(link => link with { Position = page.Position(Math.Max(0, link.Offset)) }).ToArray();
        Dictionary<string, string?>? targets = null;
        if (destinations is not null)
            foreach (var link in links)
            {
                var end = link.Value.AsSpan().IndexOfAny('?', '#');
                if (destinations.TryGetValue(end < 0 ? link.Value : link.Value[..end], out var target))
                    (targets ??= new(StringComparer.Ordinal))[target.Path] = target.Route;
            }
        return new(page.Path, page.Title, page.Route, page.Description, page.Aliases, page.Symbols, article.Body, article.Warnings,
            [.. facts.Toc], [.. facts.Sections], [.. facts.Ids], links, facts.Related, facts.MarkdownUtf8) { Targets = targets };
    }

    internal GuidePage Page() => new(Path, Title, Route, Description, "", 1, [],
        new Dictionary<Syntamark.MarkdownHeadingNode, Heading>(), Aliases, Symbols);

    internal Article Restore(GuidePage page, RouteGraph routes)
    {
        var facts = new ArticleFacts(page, routes) { MarkdownUtf8 = MarkdownUtf8, Related = Related };
        facts.Toc.AddRange(Toc);
        facts.Sections.AddRange(Sections);
        facts.Ids.UnionWith(Ids);
        facts.Links.AddRange(Links);
        return new(page, Html, facts, Warnings);
    }
}

internal sealed record MdxStage(CachedArticle[] Pages, Dictionary<string, byte[]> Assets);

internal static class BuildCacheStore
{
    internal static SiteJson Json { get; } = new(new JsonSerializerOptions(SiteJson.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });

    internal static string Key(string text) => AtomicPublisher.Hash(Encoding.UTF8.GetBytes(text));

    internal static bool Current(FileStamp[] dependencies, bool verifyHashes)
    {
        if (dependencies.Length == 0)
            return true;
        return Parallel.ForEach(dependencies, (dependency, loop) =>
        {
            var file = new FileInfo(dependency.Path);
            if (!file.Exists || !dependency.Matches(file)
                || verifyHashes && AtomicPublisher.Hash(File.ReadAllBytes(file.FullName)) != dependency.Sha256)
                loop.Stop();
        }).IsCompleted;
    }

    internal static T? Read<T>(string path, JsonTypeInfo<T> type) where T : class
    {
        if (!File.Exists(path))
            return null;
        try
        {
            GeneratedSiteInspector.EnsureSafeAncestors(path);
            var bytes = File.ReadAllBytes(path).AsSpan();
            var prefix = "{\"sha256\":\""u8;
            var separator = "\",\"value\":"u8;
            var end = prefix.Length + 64;
            if (bytes.Length <= end + separator.Length || !bytes.StartsWith(prefix) || !bytes[end..].StartsWith(separator)
                || bytes[^1] != '}')
                return null;
            var payload = bytes[(end + separator.Length)..^1];
            return Encoding.ASCII.GetString(bytes[prefix.Length..end]) == AtomicPublisher.Hash(payload)
                ? JsonSerializer.Deserialize(payload, type) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static void Write<T>(string path, T value, JsonTypeInfo<T> type) where T : class
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            GeneratedSiteInspector.EnsureSafeAncestors(path);
            var directory = Path.GetDirectoryName(path)!;
            if (!Directory.Exists(directory))
                Directory.CreateDirectory(directory);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, type);
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject();
                    writer.WriteString("sha256", AtomicPublisher.Hash(bytes));
                    writer.WritePropertyName("value");
                    writer.WriteRawValue(bytes, skipInputValidation: true);
                    writer.WriteEndObject();
                }
                File.Move(temporary, path, true);
            }
            catch
            {
                File.Delete(temporary);
                throw;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
