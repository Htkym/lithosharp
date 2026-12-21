using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.CodeAnalysis.Text;
using Syntamark;

var runtime = typeof(MarkdownParser).Assembly;
var host = Assembly.GetExecutingAssembly();
if (runtime.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName != AppContext.TargetFrameworkName)
    throw new InvalidDataException("The runtime parser must target the host framework.");
var context = new AssemblyLoadContext("Roslyn");
var portable = context.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "Portable", "Syntamark.dll"));
if (portable.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName != ".NETStandard,Version=v2.0"
    || portable.FullName != runtime.FullName)
    throw new InvalidDataException("Expected the matching netstandard2.0 parser in the compiler host.");
var generator = context.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "LithoSharp.Generators.dll"));
var scan = generator.GetType("LithoSharp.Generators.MarkdownSourceHostAdapter", true)!
    .GetMethod("ParseForCompiler", BindingFlags.Static | BindingFlags.NonPublic)!;
if (scan.ReturnType.Assembly != portable)
    throw new InvalidDataException("The generator resolved a different parser.");
var check = context.LoadFromAssemblyPath(host.Location).GetType(typeof(Consumer).FullName!, true)!
    .GetMethod(nameof(Consumer.Read))!;
foreach (var (newline, bom) in new[] { ("\n", ""), ("\r\n", "\uFEFF") })
{
    var header = $"{bom}---{newline}title: 日本語😀{newline}---{newline}";
    var body = "# 手順\n\n# 手順\n\n[案内][ref]\n\n[ref]: /docs?a=1&amp;b=2\n\n```csharp title=\"Case\"\nx\n```\n"
        .Replace("\n", newline, StringComparison.Ordinal);
    var raw = header + body;
    var expected = Consumer.Read(raw);
    if (!expected.Equals(check.Invoke(null, [raw])))
        throw new InvalidDataException("The runtime and portable parsers disagree on document facts or positions.");
    foreach (var input in new[] { raw, header + "\uD800" + new string('x', 1024 * 1024), bom + "---", "body" })
    {
        var actual = scan.Invoke(null, [SourceText.From(input), CancellationToken.None])!;
        var reference = MarkdownParser.ScanFrontMatter(input, new MarkdownParseOptions(
            profileId: MarkdownProfile.Documentation, features: MarkdownFeatures.FrontMatter));
        if (JsonSerializer.Serialize(actual) != JsonSerializer.Serialize(reference))
            throw new InvalidDataException("Roslyn and the runtime disagree on the header boundaries.");
    }
}
Console.WriteLine($"Verified Syntamark {SyntamarkInfo.ParserVersion} on {AppContext.TargetFrameworkName} and the Roslyn target.");

internal static class Consumer
{
    public static string Read(string raw)
    {
        var parsed = MarkdownParser.ParseWithSyntax(raw, "consumer", "docs/guide.md",
            options: new MarkdownParseOptions(profileId: MarkdownProfile.Documentation));
        var facts = parsed.Facts;
        if (facts.Status != MarkdownParseStatus.Complete || parsed.Root is null
            || facts.FrontMatter.YamlSyntax?.Root?.Entries.Single().Value is not { Value: "日本語😀" } title
            || raw.Substring(title.RawSpan.Start, title.RawSpan.Length) != title.Value
            || facts.ResolveAnchor("#手順-1") != facts.Headings[1]
            || facts.Links.First().Target != "/docs?a=1&b=2"
            || parsed.Root.Children.OfType<MarkdownCodeNode>().Single().Meta?.Title != "Case")
            throw new InvalidDataException("The consumer lost YAML, anchors, references or code metadata.");
        return JsonSerializer.Serialize(new
        {
            facts.ParserVersion, facts.OptionsHash, facts.BodySpan, title.RawSpan,
            Headings = facts.Headings.Select(h => new { h.Slug, h.RawSpan }),
            Links = facts.Links.Select(l => new { l.Target, l.RawSpan, l.TargetRawSpan }),
            Blocks = parsed.Root.Children.Select(node => new { node.Kind, node.RawSpan })
        });
    }
}
