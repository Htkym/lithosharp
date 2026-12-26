using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LithoSharp.Searching;

internal sealed record SearchSection(string Url, string Title, string Heading, string Text, string? Symbols = null);

internal static class SearchIndexer
{
    internal static string Script
    {
        get
        {
            using var reader = new StreamReader(typeof(SearchIndexer).Assembly.GetManifestResourceStream("LithoSharp.Search.client.mjs")!);
            return reader.ReadToEnd();
        }
    }

    internal static Dictionary<string, byte[]> Build(IReadOnlyList<SearchSection> sections, int pageCount) =>
        new SearchSession().Build(sections, pageCount);
}

internal sealed record IndexedSection(string Url, string Stamp);
internal sealed record SearchChunk(string Hash, byte[] Bytes);
internal sealed record SearchSnapshot(IndexedSection[] Rows, Dictionary<string, byte[]> Matches, Dictionary<string, SearchChunk> Chunks);

internal sealed partial class SearchSession
{
    private const int GroupSize = 16;
    private readonly Dictionary<string, List<int>> terms = new(StringComparer.Ordinal);
    private SearchSection[] previous = [];
    private Dictionary<string, SearchChunk> chunks = new(StringComparer.Ordinal);

    internal Dictionary<string, byte[]> Build(IReadOnlyList<SearchSection> sections, int pageCount, string? cachePath = null,
        SearchSnapshot? saved = null)
    {
        var rows = sections.OrderBy(s => s.Url, StringComparer.Ordinal).ToArray();
        var indexed = cachePath is null ? null : new IndexedSection[rows.Length];
        if (indexed is not null)
            Parallel.For(0, rows.Length, i =>
            {
                var row = rows[i];
                indexed[i] = new(row.Url, BuildCacheStore.Key(
                    $"{row.Title.Length}:{row.Title}{row.Heading.Length}:{row.Heading}{row.Text.Length}:{row.Text}{row.Symbols}"));
            });
        if (saved is not null)
        {
            terms.Clear();
            foreach (var (term, bytes) in saved.Matches)
                terms.Add(term, [.. MemoryMarshal.Cast<byte, int>(bytes)]);
            chunks = saved.Chunks;
        }
        int changedCount;
        try
        {
            var changed = Remap(rows, saved?.Rows, indexed);
            changedCount = changed.Count;
            var partitions = Math.Clamp(changed.Count / 24, 1, Environment.ProcessorCount);
            if (partitions == 1)
            {
                if (changed.Count != 0)
                    Merge(Prepare(0));
            }
            else
            {
                var batches = new Dictionary<string, List<int>>[partitions];
                Parallel.For(0, partitions, partition => batches[partition] = Prepare(partition));
                foreach (var batch in batches)
                    Merge(batch);
            }
            previous = rows;

            Dictionary<string, List<int>> Prepare(int partition)
            {
                var batch = new Dictionary<string, List<int>>(StringComparer.Ordinal);
                for (var i = partition * changed.Count / partitions; i < (partition + 1) * changed.Count / partitions; i++)
                {
                    var id = changed[i];
                    var section = rows[id];
                    Index(batch, section.Heading, id * 4 + 3);
                    if (section.Symbols is not null)
                        Index(batch, section.Symbols, id * 4 + 3);
                    Index(batch, section.Title, id * 4 + 2);
                    Index(batch, section.Text, id * 4 + (section.Text.Length < 180 ? 2 : 1));
                }
                return batch;
            }
        }
        catch
        {
            previous = [];
            terms.Clear();
            throw;
        }

        var files = Write(rows, pageCount);
        if (cachePath is not null && (saved is null || changedCount > rows.Length / 10))
        {
            var matches = terms.ToDictionary(pair => pair.Key, pair =>
                MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(pair.Value)).ToArray(), StringComparer.Ordinal);
            BuildCacheStore.Write(cachePath, new SearchSnapshot(indexed!, matches, chunks), SiteJson.Default.SearchSnapshot);
        }
        return files;
    }

    private List<int> Remap(SearchSection[] rows, IndexedSection[]? saved, IndexedSection[]? indexed)
    {
        var changed = new List<int>();
        var ids = new int[saved?.Length ?? previous.Length];
        Array.Fill(ids, -1);
        var old = 0;
        for (var id = 0; id < rows.Length; id++)
        {
            while (old < ids.Length && string.CompareOrdinal(saved?[old].Url ?? previous[old].Url, rows[id].Url) < 0)
                old++;
            if (old < ids.Length && (saved is null ? previous[old] == rows[id] : saved[old] == indexed![id]))
                ids[old++] = id;
            else
                changed.Add(id);
        }
        foreach (var (term, entries) in terms)
        {
            var next = 0;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var id = ids[entry >> 2];
                if (id != -1)
                    entries[next++] = id * 4 + (entry & 3);
            }
            if (next == 0)
                terms.Remove(term);
            else
                entries.RemoveRange(next, entries.Count - next);
        }
        return changed;
    }

    private void Merge(Dictionary<string, List<int>> batch)
    {
        foreach (var (term, additions) in batch)
        {
            if (terms.TryAdd(term, additions))
                continue;
            var entries = terms[term];
            var keepOrder = entries[^1] < additions[0];
            entries.AddRange(additions);
            if (!keepOrder)
                entries.Sort();
        }
    }

    private Dictionary<string, byte[]> Write(SearchSection[] rows, int pageCount)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var output = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(output, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var pending = new List<(string Name, byte[] Bytes)>();
        if (pageCount <= 100)
        {
            writer.WriteStartObject();
            writer.WriteNumber("pages", pageCount);
            writer.WritePropertyName("terms");
            WriteTerms(terms);
            writer.WritePropertyName("entries");
            WriteEntries(rows);
            writer.WriteEndObject();
        }
        else
        {
            var bucketCount = 16;
            while (bucketCount < 16384 && bucketCount * 4 < terms.Count)
                bucketCount *= 2;

            var occupied = new byte[bucketCount / 8];
            foreach (var group in terms.GroupBy(pair => Bucket(pair.Key, bucketCount)))
            {
                occupied[group.Key / 8] |= (byte)(1 << (group.Key % 8));
                WriteTerms(group);
                Save($"search/i{group.Key}.bin");
            }

            for (var first = 0; first < rows.Length; first += GroupSize)
            {
                WriteEntries(rows.AsSpan(first, Math.Min(rows.Length - first, GroupSize)));
                Save($"search/s{first / GroupSize}.bin");
            }

            writer.WriteStartObject();
            writer.WriteNumber("pages", pageCount);
            writer.WriteNumber("group", GroupSize);
            writer.WriteBase64String("buckets", occupied);
            writer.WriteEndObject();
        }

        Save("search-index.json");
        if (pending.Count > 0)
        {
            var compressed = new SearchChunk[pending.Count];
            Parallel.For(0, pending.Count, i =>
            {
                var hash = AtomicPublisher.Hash(pending[i].Bytes);
                if (chunks.TryGetValue(pending[i].Name, out var cached) && cached.Hash == hash)
                {
                    compressed[i] = cached;
                    return;
                }
                using var stream = new MemoryStream();
                using (var gzip = new GZipStream(stream, CompressionLevel.Optimal, leaveOpen: true))
                    gzip.Write(pending[i].Bytes);
                compressed[i] = new(hash, stream.ToArray());
            });
            chunks = new(pending.Count, StringComparer.Ordinal);
            for (var i = 0; i < pending.Count; i++)
            {
                chunks.Add(pending[i].Name, compressed[i]);
                files.Add(pending[i].Name, compressed[i].Bytes);
            }
        }
        return files;

        void Save(string name)
        {
            writer.Flush();
            if (name.EndsWith(".bin", StringComparison.Ordinal))
                pending.Add((name, output.WrittenSpan.ToArray()));
            else
                files.Add(name, output.WrittenSpan.ToArray());
            output.ResetWrittenCount();
            writer.Reset(output);
        }

        void WriteEntries(ReadOnlySpan<SearchSection> entries)
        {
            writer.WriteStartArray();
            foreach (var entry in entries)
            {
                writer.WriteStartArray();
                writer.WriteStringValue(entry.Url);
                writer.WriteStringValue(entry.Title);
                writer.WriteStringValue(entry.Heading);
                writer.WriteStringValue(Excerpt(entry.Text, pageCount <= 100 ? 180 : 84));
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
        }

        void WriteTerms(IEnumerable<KeyValuePair<string, List<int>>> postings)
        {
            writer.WriteStartObject();
            foreach (var (token, matches) in postings.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WritePropertyName(token);
                if (matches.Count * 8 >= rows.Length)
                {
                    var weights = new byte[(rows.Length + 3) / 4];
                    foreach (var packed in matches)
                    {
                        var id = packed / 4;
                        var weight = packed % 4;
                        weights[id / 4] |= (byte)(weight << (id % 4 * 2));
                    }
                    writer.WriteBase64StringValue(weights);
                }
                else
                {
                    writer.WriteStartArray();
                    var last = 0;
                    foreach (var packed in matches)
                    {
                        writer.WriteNumberValue(packed - last);
                        last = packed;
                    }
                    writer.WriteEndArray();
                }
            }
            writer.WriteEndObject();
        }
    }

    private static void Index(Dictionary<string, List<int>> terms, string text, int packed)
    {
        var original = text.Normalize(NormalizationForm.FormKC);
        var lower = original.ToLowerInvariant();
        var lookup = terms.GetAlternateLookup<ReadOnlySpan<char>>();
        var previousScript = 0;
        var previous = 0;
        var start = 0;
        for (var i = 0; i < lower.Length;)
        {
            var rune = Rune.GetRuneAt(lower, i);
            var script = ScriptOf(rune.Value);
            var end = i + rune.Utf16SequenceLength;
            if (script != 0)
            {
                if (start < i)
                    IndexWords(start, i);
                Add(lower.AsSpan(i, end - i));
                if (previousScript == script)
                    Add(lower.AsSpan(previous, end - previous));
                start = end;
            }
            previousScript = script;
            previous = i;
            i = end;
        }
        IndexWords(start, lower.Length);

        void IndexWords(int from, int to)
        {
            var value = lower.AsSpan(from, to - from);
            foreach (var match in Words().EnumerateMatches(value))
            {
                var word = value.Slice(match.Index, match.Length);
                Add(word);
                var spelling = original.AsSpan(from + match.Index, match.Length);
                var part = word.StartsWith("--", StringComparison.Ordinal) ? 2 : 0;
                for (var i = part + 1; i < spelling.Length; i++)
                {
                    var split = char.IsUpper(spelling[i]) && (char.IsLower(spelling[i - 1]) || char.IsDigit(spelling[i - 1])
                        || (i + 1 < spelling.Length && char.IsLower(spelling[i + 1]) && char.IsUpper(spelling[i - 1])));
                    if (split || spelling[i] is '_' or '-')
                    {
                        Add(word[part..i]);
                        part = split ? i : i + 1;
                    }
                }
                if (part != 0)
                    Add(word[part..]);
            }
        }

        void Add(ReadOnlySpan<char> key)
        {
            if (key.IsEmpty)
                return;
            if (!lookup.TryGetValue(key, out var ids))
            {
                ids = [];
                terms.Add(key.ToString(), ids);
            }
            if (ids.Count == 0 || ids[^1] / 4 != packed / 4)
                ids.Add(packed);
        }
    }

    internal static string[] QueryTerms(string query)
    {
        var terms = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        Index(terms, query.ToLowerInvariant(), 1);
        return terms.Keys.ToArray();
    }

    private static int ScriptOf(int value) => value switch
    {
        >= 0x3040 and <= 0x309f => 1,
        >= 0x30a0 and <= 0x30ff or >= 0x31f0 and <= 0x31ff => 2,
        0x3005 or 0x3007 or >= 0x3400 and <= 0x4dbf or >= 0x4e00 and <= 0x9fff
            or >= 0xf900 and <= 0xfaff or >= 0x20000 and <= 0x323af => 3,
        >= 0xac00 and <= 0xd7a3 => 4,
        _ => 0
    };

    [GeneratedRegex(@"(?:--|@|(?<![a-z0-9_])\.)?[\p{L}\p{N}_]+(?:-[\p{L}\p{N}_]+)*(?:#|\+\+)?")]
    private static partial Regex Words();

    internal static int Bucket(string token, int count)
    {
        uint hash = 2166136261;
        foreach (var c in token)
            hash = unchecked((hash ^ c) * 16777619);
        return (int)(hash & (count - 1));
    }

    private static string Excerpt(string text, int limit)
    {
        if (text.Length <= limit)
            return text;

        var end = 0;
        var boundary = 0;
        while (end < limit - 1)
        {
            var next = end + StringInfo.GetNextTextElementLength(text.AsSpan(end));
            if (next >= limit)
                break;
            end = next;
            if (char.IsWhiteSpace(text[end - 1]) || text[end - 1] is '。' or '！' or '？')
                boundary = end;
        }

        return text[..(boundary >= limit * 3 / 4 ? boundary : end)].TrimEnd() + "…";
    }
}
