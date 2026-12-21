using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace LithoSharp.Analyzers.Tests;

public sealed partial class AnalyzerPackageHostTests
{
    [Test]
    public async Task MarkdownAdapterFrontMatterKeepsOriginalYamlOffsetsAndGeneratedOutput()
    {
        var source = ManifestModel + "\nclass Calls { void M() { Guides.Manifest.GetUrl(\"/missing/\"); } }";
        var evidence = new List<object>();
        foreach (var (name, content, invalid) in new[]
        {
            ("lf", "---\ntitle: Hello\ncount: 3\n---\n# Heading\n", false),
            ("bom-crlf", "\uFEFF---\r\ntitle: 😀\r\ncount: 3\r\n---\r\n# Heading\r\n", false),
            ("unsupported-body", "---\ntitle: Hello\n---\n<Component a={x} />\n<script>let x=1;</script>\n", false),
            ("schema-utf16-lf", "---\ntitle: 😀\nunknown: true\ncount: wrong\n---\nBody", true),
            ("schema-utf16-bom-crlf", "\uFEFF---\r\ntitle: 😀\r\nunknown: true\r\ncount: wrong\r\n---\r\nBody", true),
        })
        {
            ManifestInput[] inputs = [new(Content: content)];
            var current = ManifestGenerate(source, inputs);
            Check(GeneratedMarkdownSource(current.Compilation).Contains("StaticSiteManifest.Create", StringComparison.Ordinal) != invalid, "Only valid YAML/schema certifies the generated manifest: " + name);
            var diagnostics = await ManifestAnalyze(current.Compilation, inputs);
            if (invalid)
            {
                var unknown = current.Diagnostics.Single(d => d.Id == "LSG005");
                var conversion = current.Diagnostics.Single(d => d.Id == "LSG006");
                Check(current.Diagnostics.Length == 2 && current.Diagnostics.All(d => d.Severity == DiagnosticSeverity.Error), "Schema errors retain their IDs and severity: " + name);
                Check(unknown.GetMessage() == "Unknown YAML field 'unknown'.", "Unknown field message: " + name);
                Check(conversion.GetMessage() == "count: Value cannot be converted to the declared type.", "Conversion message: " + name);
                Check(unknown.Location.SourceSpan == new TextSpan(content.IndexOf("unknown", StringComparison.Ordinal), 7), "Unknown key full original UTF16 span: " + name);
                Check(conversion.Location.SourceSpan == new TextSpan(content.IndexOf("wrong", StringComparison.Ordinal), 5), "Conversion full original UTF16 span: " + name);
                Check(conversion.Location.GetLineSpan().Span == SourceText.From(content).Lines.GetLinePositionSpan(conversion.Location.SourceSpan),
                    "Conversion line and column belong to the same snapshot: " + name);
                Check(!diagnostics.Any(d => d.Id == "LSA1201"), "Schema error keeps lookup Open");
            }
            else
            {
                Check(current.Diagnostics.Length == 0, "Valid frontmatter despite body Unsupported: " + name);
                var missing = diagnostics.Single(d => d.Id == "LSA1201");
                Check(missing.Properties["currentFingerprint"] == missing.Properties["expectedFingerprint"], "Original input fingerprint fresh: " + name);
            }
            var scan = ParseCompilerMarkdown(content);
            var yaml = MarkdownProperty(scan, "YamlSpan")!;
            var start = (int)MarkdownProperty(yaml, "Start")!;
            var length = (int)MarkdownProperty(yaml, "Length")!;
            Check(content.Substring(start, length).StartsWith("title:", StringComparison.Ordinal) && !content.Substring(start, length).Contains("---", StringComparison.Ordinal), "YAML span excludes delimiter lines");
            Check((string)MarkdownProperty(scan, "ContractVersion")! == "frontmatter-scan/1", "Header-only scan contract");
            Check(MarkdownProperty(scan, "State")!.ToString() == "Closed" && MarkdownProperty(scan, "Status")!.ToString() == "Complete", "Known delimiters do not certify YAML/schema: " + name);
            var analyzerScan = ParseCompilerMarkdown(content, Packed.Value.Assembly);
            var dependency = AppDomain.CurrentDomain.GetAssemblies().Single(assembly => assembly.GetName().Name == "Syntamark");
            Check(scan.GetType().Assembly == dependency && analyzerScan.GetType().Assembly == dependency, "Both adapters use one packed Syntamark assembly");
            Check((string)MarkdownProperty(scan, "ParserVersion")! == dependency.GetName().Version!.ToString(3), "Parser version matches the packed assembly");
            Check(Equals(MarkdownProperty(scan, "YamlSpan"), MarkdownProperty(analyzerScan, "YamlSpan"))
                && Equals(MarkdownProperty(scan, "OptionsHash"), MarkdownProperty(analyzerScan, "OptionsHash")), "Both adapters use the same header profile");
            foreach (var property in new[] { "RawText", "FrontMatter", "RequestedParts", "Coverage", "Headings", "Sections", "Links", "Fences", "TextRegions", "Root", "UnsupportedSyntax", "SourceId", "ScopeId", "SourceVersion" })
                Check(scan.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) is null, "Header result carries no full-document projection: " + property);
            Check(scan.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Where(property => property.Name.EndsWith("Hash", StringComparison.Ordinal)).All(property => property.Name == "OptionsHash"), "Header result carries no document/body hash");
            Check(CompilerScanDiagnosticIds(scan) == string.Empty, "Body syntax does not produce header diagnostics: " + name);
            evidence.Add(new { name, content, yamlStart = start, yamlLength = length, generatedSha = Sha(System.Text.Encoding.UTF8.GetBytes(GeneratedMarkdownSource(current.Compilation))), generator = current.Diagnostics.Select(ManifestDiagnostic).ToArray(), analyzer = diagnostics.Select(ManifestDiagnostic).ToArray() });
        }
        Check(!AppDomain.CurrentDomain.GetAssemblies().Any(a => Forbidden(a.GetName().Name!)), "Compiler host never loads Core or unrelated runtime dependencies");
        Check(!CompilerMarkdownAssembly().GetReferencedAssemblies().Any(a => a.Name == "YamlDotNet")
            && !AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "YamlDotNet"), "Native compiler host has no YAML dependency");
        ManifestEvidence("adapter-frontmatter-output", evidence);
    }

    [Test]
    public async Task MarkdownAdapterUnavailableFrontMatterCannotClaimClosedManifest()
    {
        var source = ManifestModel + "\nclass Calls { void M() { Guides.Manifest.GetUrl(\"/missing/\"); } }";
        var evidence = new List<object>();
        foreach (var (name, content, id, expectedStart, expectedLength, expectedMessage) in new[]
        {
            ("missing","# No frontmatter","LSG005",0,3,"Markdown front matter is required."),
            ("unterminated-bom-crlf","\uFEFF---\r\ntitle: 😀\r\n","LSG005",6,3,"Front matter is not closed."),
            ("header-only","---","LSG005",0,3,"Front matter is not closed."),
            ("header-only-bom","\uFEFF---","LSG005",1,3,"Front matter is not closed."),
            ("empty","---\n---\nBody","LSG005",4,0,"Front matter must contain one YAML mapping."),
            ("invalid-yaml","---\ntitle: [\n---\nBody","LSG005",11,2,"Unterminated YAML flow collection."),
            ("header-input-budget","---\ntitle: "+new string('a',1048576)+"\n---\nBody","LSG002",-1,0,""),
            ("header-invalid-unicode","---\ntitle: \uD800\n---\nBody","LSG002",-1,0,""),
        })
        {
            ManifestInput[] inputs = [new(Content: content)];
            var current = ManifestGenerate(source, inputs);
            var diagnostic = current.Diagnostics.Single();
            Check(diagnostic.Id == id && diagnostic.Severity == DiagnosticSeverity.Error, "Unavailable/invalid frontmatter reports its owner: " + name + " " + diagnostic);
            if (expectedStart >= 0)
            {
                Check(diagnostic.Location.SourceSpan == new TextSpan(expectedStart, expectedLength), "Frontmatter diagnostic keeps its original UTF16 span: " + name);
                Check(diagnostic.GetMessage() == expectedMessage, "Frontmatter diagnostic message: " + name);
            }
            Check(!GeneratedMarkdownSource(current.Compilation).Contains("StaticSiteManifest.Create", StringComparison.Ordinal), "No silent Closed after unavailable frontmatter: " + name);
            var diagnostics = await ManifestAnalyze(current.Compilation, inputs);
            Check(!diagnostics.Any(d => d.Id == "LSA1201"), "Unavailable source cannot prove missing route: " + name);
            var scan = ParseCompilerMarkdown(content);
            if (name is "header-input-budget" or "header-invalid-unicode")
                CheckUnknownCompilerScan(scan, "Failed", name == "header-input-budget" ? "LMD002" : "LMD001", name);
            else if (name is "unterminated-bom-crlf" or "header-only" or "header-only-bom")
            {
                Check(MarkdownProperty(scan, "State")!.ToString() == "Unterminated" && MarkdownProperty(scan, "Status")!.ToString() == "Partial" && CompilerScanDiagnosticIds(scan) == "LMD004", "Confirmed EOF untermination: " + name);
                var failure = MarkdownProperty(scan, "FailureSpan")!;
                Check((int)MarkdownProperty(failure, "Start")! == content.Length && (int)MarkdownProperty(failure, "Length")! == 0 && (int)MarkdownProperty(scan, "FailureLine")! == (name == "unterminated-bom-crlf" ? 3 : 2), "Confirmed EOF retains original failure position: " + name);
            }
            else if (name is "empty" or "invalid-yaml")
                Check(MarkdownProperty(scan, "State")!.ToString() == "Closed" && MarkdownProperty(scan, "Status")!.ToString() == "Complete" && CompilerScanDiagnosticIds(scan) == string.Empty, "Closed delimiters still require strict YAML validation: " + name);
            evidence.Add(new { name, utf16Length = content.Length, generator = current.Diagnostics.Select(ManifestDiagnostic).ToArray(), analyzer = diagnostics.Select(ManifestDiagnostic).ToArray() });
        }
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = false;
        try
        {
            ParseCompilerMarkdown("---\ntitle: Hello\n---\n", token: cancellation.Token);
        }
        catch (TargetInvocationException failure) when (failure.InnerException is OperationCanceledException)
        {
            cancelled = true;
        }
        Check(cancelled, "Compiler adapter propagates cancellation");
        ManifestEvidence("adapter-frontmatter-boundaries", new { cases = evidence, cancelled });
    }

    [Test]
    public async Task MarkdownAdapterClosedHeaderIgnoresOversizedAndInvalidUnicodeBodies()
    {
        const string header = "---\ntitle: Hello\n---\n";
        var source = ManifestModel + "\nclass Calls { void M() { Guides.Manifest.GetUrl(\"/missing/\"); } }";
        var evidence = new List<object>();
        foreach (var (name, body, closed) in new[] { ("oversized-body", new string('a', 1048576), true), ("invalid-unicode-body", "\uD800", false) })
        {
            var content = header + body;
            var scan = ParseCompilerMarkdown(content);
            Check(MarkdownProperty(scan, "State")!.ToString() == "Closed" && MarkdownProperty(scan, "Status")!.ToString() == "Complete" && CompilerScanDiagnosticIds(scan) == string.Empty, "Body does not consume header input/scan/Unicode budget: " + name);
            var range = MarkdownProperty(scan, "BodySpan")!;
            Check((int)MarkdownProperty(range, "Start")! == header.Length && (int)MarkdownProperty(range, "Length")! == body.Length, "Body remains an original raw range: " + name);
            ManifestInput[] inputs = [new(Content: content)];
            var current = ManifestGenerate(source, inputs);
            Check(current.Diagnostics.Length == 0, "Known valid header reports no YAML/schema or LSG002 diagnostics: " + name);
            Check(GeneratedMarkdownSource(current.Compilation).Contains("StaticSiteManifest.Create", StringComparison.Ordinal) == closed, "Manifest preserves strict whole-input fingerprint ownership: " + name);
            var diagnostics = await ManifestAnalyze(current.Compilation, inputs);
            Check(diagnostics.Any(d => d.Id == "LSA1201") == closed, "Only a valid whole-input fingerprint certifies the route lookup: " + name);
            evidence.Add(new { name, bodyLength = body.Length, closed, generator = current.Diagnostics.Select(ManifestDiagnostic).ToArray(), analyzer = diagnostics.Select(ManifestDiagnostic).ToArray() });
        }
        ManifestEvidence("adapter-frontmatter-body-isolation", evidence);
    }

    private static object? MarkdownProperty(object value, string name) => value.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(value);
    private static string CompilerScanDiagnosticIds(object scan) => string.Join(",", ((IEnumerable)MarkdownProperty(scan, "Diagnostics")!).Cast<object>().Select(diagnostic => (string)MarkdownProperty(diagnostic, "Id")!));
    private static void CheckUnknownCompilerScan(object scan, string status, string diagnostic, string name)
    {
        Check(MarkdownProperty(scan, "State")!.ToString() == "Unknown" && MarkdownProperty(scan, "Status")!.ToString() == status && CompilerScanDiagnosticIds(scan) == diagnostic, "Unavailable header scan retains its cause: " + name);
        foreach (var property in new[] { "OpeningSpan", "YamlSpan", "ClosingSpan", "BodySpan", "HeaderSpan", "FailureSpan", "FailureLine" })
            Check(MarkdownProperty(scan, property) is null, "Unavailable scan does not claim a delimiter or EOF range: " + name + " " + property);
    }
    private static Assembly CompilerMarkdownAssembly()
    {
        _ = ManifestGenerators.Value;
        return AssemblyLoadContext.Default.Assemblies.Single(a => a.GetName().Name == "LithoSharp.Generators");
    }
    private static object ParseCompilerMarkdown(string raw, Assembly? host = null, CancellationToken token = default)
    {
        var adapter = (host ?? CompilerMarkdownAssembly()).GetType("LithoSharp.Generators.MarkdownSourceHostAdapter")!;
        return adapter.GetMethod("ParseForCompiler", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [SourceText.From(raw), token])!;
    }
    private static string GeneratedMarkdownSource(CSharpCompilation compilation) => string.Join("\n", compilation.SyntaxTrees.Where(t => t.FilePath != "canary.cs").OrderBy(t => t.FilePath, StringComparer.Ordinal).Select(t => t.ToString()));
}
