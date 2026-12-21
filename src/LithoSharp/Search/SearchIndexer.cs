using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LithoSharp.Searching;

internal sealed record SearchSection(string Url, string Title, string Heading, string Text);

internal static partial class SearchIndexer
{
    private const int GroupSize = 4;

    internal static string Script
    {
        get
        {
            using var reader = new StreamReader(typeof(SearchIndexer).Assembly.GetManifestResourceStream("LithoSharp.Search.client.mjs")!);
            return reader.ReadToEnd();
        }
    }

    internal static Dictionary<string, byte[]> Build(IReadOnlyList<SearchSection> sections, int pageCount)
    {
        var rows = sections.OrderBy(s => s.Url, StringComparer.Ordinal).ToArray();
        var terms = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var id = 0; id < rows.Length; id++)
        {
            var section = rows[id];
            Index(terms, section.Heading, id * 4 + 3);
            Index(terms, section.Title, id * 4 + 2);
            Index(terms, section.Text, id * 4 + 1);
        }

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var output = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(output, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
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
            while (bucketCount < 16384 && bucketCount * 8 < terms.Count)
                bucketCount *= 2;

            var occupied = new byte[bucketCount / 8];
            foreach (var group in terms.GroupBy(pair => Bucket(pair.Key, bucketCount)))
            {
                occupied[group.Key / 8] |= (byte)(1 << (group.Key % 8));
                WriteTerms(group);
                Save($"search/i{group.Key}.json");
            }

            for (var first = 0; first < rows.Length; first += GroupSize)
            {
                WriteEntries(rows.AsSpan(first, Math.Min(rows.Length - first, GroupSize)));
                Save($"search/s{first / GroupSize}.json");
            }

            writer.WriteStartObject();
            writer.WriteNumber("pages", pageCount);
            writer.WriteNumber("group", GroupSize);
            writer.WriteBase64String("buckets", occupied);
            writer.WriteEndObject();
        }

        Save("search-index.json");
        return files;

        void Save(string name)
        {
            writer.Flush();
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
                writer.WriteStringValue(Excerpt(entry.Text));
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
        }

        void WriteTerms(IEnumerable<KeyValuePair<string, List<int>>> postings)
        {
            writer.WriteStartObject();
            foreach (var (token, matches) in postings)
            {
                writer.WritePropertyName(token);
                if (matches.Count * 8 >= rows.Length)
                {
                    var weights = new byte[(rows.Length + 3) / 4];
                    foreach (var packed in matches)
                        weights[packed >> 4] |= (byte)((packed & 3) << ((packed >> 1) & 6));
                    writer.WriteBase64StringValue(weights);
                }
                else
                {
                    writer.WriteStartArray();
                    foreach (var packed in matches)
                        writer.WriteNumberValue(packed);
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
                var part = 0;
                for (var i = 1; i < spelling.Length; i++)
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

    private static int Bucket(string token, int count)
    {
        uint hash = 2166136261;
        foreach (var c in token)
            hash = unchecked((hash ^ c) * 16777619);
        return (int)(hash & (count - 1));
    }

    private static string Excerpt(string text)
    {
        if (text.Length <= 180)
            return text;

        var end = 0;
        var boundary = 0;
        while (end < 179)
        {
            var next = end + StringInfo.GetNextTextElementLength(text.AsSpan(end));
            if (next > 179)
                break;
            end = next;
            if (char.IsWhiteSpace(text[end - 1]) || text[end - 1] is '。' or '！' or '？')
                boundary = end;
        }

        return text[..(boundary >= 140 ? boundary : end)].TrimEnd() + "…";
    }
}
