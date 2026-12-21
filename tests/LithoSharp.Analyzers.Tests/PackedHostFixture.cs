using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using LithoSharp.HtmlPortability;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace LithoSharp.Analyzers.Tests;

public sealed partial class AnalyzerPackageHostTests
{
    private static readonly Lazy<PackageArtifact> Packed = new(PackageArtifact.Open);

    private static CSharpCompilation Compile(string source, bool core, string file = "canary.cs",
        LanguageVersion languageVersion = LanguageVersion.CSharp13)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "System.Private.CoreLib.dll", "System.Runtime.dll", "netstandard.dll" };
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(System.IO.Path.PathSeparator)
            .Where(p => names.Contains(System.IO.Path.GetFileName(p))).Select(p => MetadataReference.CreateFromFile(p)).Cast<MetadataReference>().ToList();
        if (core)
            references.Add(MetadataReference.CreateFromFile(Required("RA01_CORE_METADATA")));
        return CSharpCompilation.Create("CanaryUser", new[] { CSharpSyntaxTree.ParseText(source,
            new CSharpParseOptions(languageVersion), file) }, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static async Task<ImmutableArray<Diagnostic>> Analyze(CSharpCompilation compilation, CancellationToken cancellation = default)
    {
        var diagnostics = await compilation.WithAnalyzers(Packed.Value.Analyzers).GetAnalyzerDiagnosticsAsync(cancellation);
        Check(!diagnostics.Any(d => d.Id is "AD0001" or "CS8032" or "CS9057"), "Analyzer crash/load failure is never warning0 success");
        return diagnostics;
    }

    private static bool Forbidden(string name) => name is "LithoSharp" or "Syntamark" or "AngleSharp" or "SkiaSharp" or "YamlDotNet" or "Node"
        || name.StartsWith("Microsoft.Build", StringComparison.Ordinal) || name.Contains("Workspaces", StringComparison.Ordinal);
    private static string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
        ? value : throw new InvalidOperationException("Explicit canary input missing: " + key);
    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed record PackageArtifact(string Path, string Version, string Sha256, Assembly Assembly,
        ImmutableArray<DiagnosticAnalyzer> Analyzers, string Generator, string CodeFix)
    {
        internal static PackageArtifact Open()
        {
            var path = Required("RA01_NUPKG");
            var bytes = File.ReadAllBytes(path);
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var version = Required("RA01_EXPECTED_PACKAGE_VERSION");
            var analyzer = CompilerPackage.Analyzer(zip, version);
            var folder = Directory.CreateDirectory(Required("RA01_PAYLOAD_DIR")).FullName;
            string Extract(ZipArchiveEntry entry)
            {
                var destination = System.IO.Path.Combine(folder, entry.Name);
                entry.ExtractToFile(destination, overwrite: true);
                return destination;
            }
            var framework = $"net{Environment.Version.Major}.0";
            using var metadata = zip.GetEntry($"lib/{framework}/LithoSharp.dll")!.Open();
            Check(Convert.ToHexString(SHA256.HashData(metadata)).ToLowerInvariant() == Sha(File.ReadAllBytes(Required("RA01_CORE_METADATA"))),
                "Core metadata must come from the same candidate and target framework as the compiler extensions.");
            Check(!zip.Entries.Any(entry => entry.FullName.Contains("YamlDotNet", StringComparison.OrdinalIgnoreCase)),
                "Compiler extensions have no YAML dependency payload");
            var reference = new AnalyzerFileReference(Extract(analyzer), new Loader());
            var failed = false;
            reference.AnalyzerLoadFailed += (_, _) => failed = true;
            var analyzers = reference.GetAnalyzers(LanguageNames.CSharp);
            Check(!failed && analyzers.Length == 1 && analyzers[0].GetType().FullName == "LithoSharp.Analyzers.StaticUrlAnalyzer", "Actual packed analyzer discovery; load errors fail closed");
            using var contractStream = zip.GetEntry("static-value-contract.json")!.Open();
            using var contract = JsonDocument.Parse(contractStream);
            var flow = analyzers[0].GetType().Assembly.GetType("LithoSharp.Analyzers.StaticValueFlow")!;
            foreach (var (key, field) in new[] { ("candidates", "MaxCandidates"), ("blocksPerGraph", "MaxBlocks"),
                ("operationsPerGraph", "MaxOperations"), ("evaluationDepth", "MaxDepth"),
                ("stringUtf16Length", "MaxStringLength"), ("nestedGraphsPerRoot", "MaxNestedGraphs") })
                Check(contract.RootElement.GetProperty("budgets").GetProperty(key).GetInt32()
                    == (int)flow.GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!,
                    "Packed flow budget manifest must match executable analyzer: " + key);
            foreach (var (key, type, field) in new[] { ("sourceUtf16Length", "HtmlTemplateAnalysis", "MaxTemplateLength"),
                ("decodedUtf16Length", "HtmlTemplateAnalysis", "MaxTemplateLength"),
                ("holes", "HtmlTemplateAnalysis", "MaxHoles"), ("nameLength", "HtmlContextCursor", "MaxNameLength") })
                Check(contract.RootElement.GetProperty("htmlTemplates").GetProperty("budgets").GetProperty(key).GetInt32()
                    == (int)analyzers[0].GetType().Assembly.GetType("LithoSharp.Analyzers." + type)!
                        .GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!,
                    "Packed HTML budget manifest matches executable analyzer: " + key);
            var literal = analyzers[0].GetType().Assembly.GetType("LithoSharp.Analyzers.HtmlLiteralAnalysis")!;
            foreach (var (key, field) in new[] { ("decodedUtf16Length", "MaxInputLength"), ("sourceUtf16Length", "MaxSourceLength"),
                ("nodes", "MaxNodes"), ("depth", "MaxDepth"), ("operations", "MaxOperations") })
                Check(contract.RootElement.GetProperty("literalHtml").GetProperty("budgets").GetProperty(key).GetInt32()
                    == (int)literal.GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!,
                    "Packed literal HTML budget manifest matches executable analyzer: " + key);
            return new(path, version, Sha(bytes), analyzers[0].GetType().Assembly, analyzers,
                Extract(zip.GetEntry("analyzers/dotnet/cs/LithoSharp.Generators.dll")!),
                Extract(zip.GetEntry("analyzers/dotnet/cs/LithoSharp.CodeFixes.dll")!));
        }
    }

    private sealed class Loader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) { }
        public Assembly LoadFromPath(string fullPath) => AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);
    }
}
