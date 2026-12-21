using LithoSharp;
using LithoSharp.Configuration;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using Syntamark.Compilation;

namespace LithoSharp.Tests;

/// <summary>
/// C13: the internal Markdown compiler adapter preserves output and
/// invalidates caches when settings change. The Litho frontend is the only
/// compiler; no Markdig assembly may load in the normal suite.
/// </summary>
public sealed class MarkdownCompilerTests
{
    [Test]
    public async Task DefaultCompiler_PreservesBaselineOutput()
    {
        var html = new LithoMarkdownCompiler().Compile("## Shared\n\nBody text.").Html;

        await Assert.That(html).Contains("<h2");
        await Assert.That(html).Contains("id=\"");
        await Assert.That(html).Contains("Body text.");

        var again = new LithoMarkdownCompiler().Compile("## Shared\n\nBody text.").Html;
        await Assert.That(again).IsEqualTo(html);
    }

    [Test]
    public async Task NoMarkdigAssemblyLoads()
    {
        _ = new LithoMarkdownCompiler().Compile("## Probe\n\nBody text.");
        var loaded = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => assembly.GetName().Name?.StartsWith("Markdig", StringComparison.Ordinal) == true)
            .Select(assembly => assembly.GetName().Name)
            .ToArray();

        await Assert.That(string.Join(",", loaded)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Fingerprint_ReflectsFrontendAndSettings()
    {
        var @default = new LithoMarkdownCompiler();
        var repeated = new LithoMarkdownCompiler(MarkdownCompilerOptions.Default);
        var changed = new LithoMarkdownCompiler(
            MarkdownCompilerOptions.Default with { SyntaxProfile = "commonmark" });

        await Assert.That(LithoMarkdownCompiler.SpecVersion).IsEqualTo("commonmark-0.31.2+gfm-0.29");
        await Assert.That(@default.Frontend).IsEqualTo("lithosharp");
        await Assert.That(@default.Fingerprint.StartsWith($"lithosharp/{LithoMarkdownCompiler.ImplementationVersion}/", StringComparison.Ordinal)).IsTrue();
        await Assert.That(@default.Fingerprint).Contains($"/spec={LithoMarkdownCompiler.SpecVersion}/");
        await Assert.That(@default.Fingerprint).Contains($"/parser={MdParserVersion.Value}/runtime={typeof(LithoBlockParser).Module.ModuleVersionId:N}/profile=lithosharp-markdown/1/");
        await Assert.That(repeated.Fingerprint).IsEqualTo(@default.Fingerprint);
        await Assert.That(changed.Fingerprint == @default.Fingerprint).IsFalse();
    }
}
