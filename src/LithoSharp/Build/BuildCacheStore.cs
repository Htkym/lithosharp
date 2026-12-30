using System.Buffers;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using LithoSharp.Build;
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
    public string?[] PagePacks { get; init; } = [];
}

internal sealed record CachedArticle(string Path, string Title, string? Route, string Description,
    string[] Aliases, string[] Symbols, string Html, string[] Warnings, Heading[] Toc,
    SearchSection[] Sections, string[] Ids, Reference[] Links, Dictionary<string, string> Related, byte[] MarkdownUtf8)
{
    public VerifySnippet[]? Snippets { get; init; }
    public FileStamp[]? Includes { get; init; }
    public Dictionary<string, string?>? Targets { get; init; }
    public List<MarkdownDestination>? Destinations { get; init; }
    public Dictionary<string, string>? MarkdownAnchors { get; init; }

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
            [.. facts.Toc], [.. facts.Sections], [.. facts.Ids], links, facts.Related, facts.MarkdownUtf8)
        { Targets = targets, Destinations = facts.Destinations, MarkdownAnchors = facts.MarkdownAnchors };
    }

    internal GuidePage Page() => new(Path, Title, Route, Description, "", 1, [],
        new Dictionary<Syntamark.MarkdownHeadingNode, Heading>(), Aliases, Symbols);

    internal Article Restore(GuidePage page, RouteGraph routes)
    {
        var facts = new ArticleFacts(page, routes)
        {
            MarkdownUtf8 = MarkdownUtf8,
            Related = Related,
            Destinations = Destinations,
            MarkdownAnchors = MarkdownAnchors
        };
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
    private static ReadOnlySpan<byte> Prefix => "{\"sha256\":\""u8;
    private static ReadOnlySpan<byte> Separator => "\",\"value\":"u8;

    private sealed class MarkdownConverter : JsonConverter<byte[]>
    {
        public override byte[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var length = reader.HasValueSequence ? checked((int)reader.ValueSequence.Length) : reader.ValueSpan.Length;
            var buffer = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                return buffer.AsSpan(0, reader.CopyString(buffer)).ToArray();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    private static SiteJson Json { get; } = new(new JsonSerializerOptions(SiteJson.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new MarkdownConverter() }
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
            var end = Prefix.Length + 64;
            if (bytes.Length <= end + Separator.Length || !bytes.StartsWith(Prefix) || !bytes[end..].StartsWith(Separator)
                || bytes[^1] != '}')
                return null;
            var payload = bytes[(end + Separator.Length)..^1];
            return Encoding.ASCII.GetString(bytes[Prefix.Length..end]) == AtomicPublisher.Hash(payload)
                ? JsonSerializer.Deserialize(payload, type) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static bool PreparePages(string root)
    {
        try
        {
            GeneratedSiteInspector.EnsureSafeAncestors(root);
            Directory.CreateDirectory(root);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static CachedArticle[]? ReadPages(string root, int shard, string hash)
    {
        try
        {
            var path = PackPath(root, shard);
            if (!File.Exists(path))
                return null;
            GeneratedSiteInspector.EnsureEntryType(path, false);
            using var input = File.OpenRead(path);
            BuildInputFingerprint.VerifyOpenedContainedFile(root, path, input.SafeFileHandle);
            var length = input.Length;
            if (length > Array.MaxLength)
                return null;
            var bytes = ArrayPool<byte>.Shared.Rent((int)length);
            try
            {
                var data = bytes.AsSpan(0, (int)length);
                input.ReadExactly(data);
                if (AtomicPublisher.Hash(data) != hash)
                    return null;
                using var packed = new MemoryStream(bytes, 0, data.Length, writable: false);
                using var stream = new BrotliStream(packed, CompressionMode.Decompress);
                return JsonSerializer.Deserialize(stream, Json.CachedArticleArray);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(bytes);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    internal static string? WritePages(string root, int shard, CachedArticle[] pages, ArrayBufferWriter<byte> buffer)
    {
        buffer.ResetWrittenCount();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = Json.Options.Encoder }))
            JsonSerializer.Serialize(writer, pages, Json.CachedArticleArray);
        var packed = ArrayPool<byte>.Shared.Rent(BrotliEncoder.GetMaxCompressedLength(buffer.WrittenCount));
        try
        {
            if (!BrotliEncoder.TryCompress(buffer.WrittenSpan, packed, out var length, quality: 2, window: 22))
                return null;
            Replace(PackPath(root, shard), file => file.Write(packed, 0, length));
            return AtomicPublisher.Hash(packed.AsSpan(0, length));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packed);
        }
    }

    private static string PackPath(string root, int shard)
    {
        var path = Path.Combine(root, $"{shard:x2}.pack");
        GeneratedSiteInspector.EnsureSafeAncestors(path);
        return path;
    }

    internal static void Write<T>(string path, T value, JsonTypeInfo<T> type) where T : class
    {
        try
        {
            GeneratedSiteInspector.EnsureSafeAncestors(path);
            var directory = Path.GetDirectoryName(path)!;
            if (!Directory.Exists(directory))
                Directory.CreateDirectory(directory);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, type);
            Replace(path, stream =>
            {
                stream.Write(Prefix);
                stream.Write(Encoding.ASCII.GetBytes(AtomicPublisher.Hash(bytes)));
                stream.Write(Separator);
                stream.Write(bytes);
                stream.WriteByte((byte)'}');
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Replace(string path, Action<Stream> write)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                write(stream);
            File.Move(temporary, path, true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
