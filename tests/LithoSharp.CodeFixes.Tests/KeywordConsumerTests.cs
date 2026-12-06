#if NET11_0_OR_GREATER
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CSharp;

namespace LithoSharp.Analyzers.Tests;

public sealed partial class AnalyzerPackageHostTests
{
    [Test]
    [Arguments(LanguageVersion.CSharp14)]
    [Arguments(LanguageVersion.CSharp15)]
    public async Task PackedToolsHandleContextualNamesAndDiagnoseOnlyTheKnownRoute(LanguageVersion languageVersion)
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var source = await File.ReadAllTextAsync(Path.Combine(fixtures, "KeywordConsumer.cs"));
        source += languageVersion == LanguageVersion.CSharp15 ? """

            internal union Selection(string, int);
            internal closed class Choice;
            internal sealed class Known(string path) : Choice
            {
                internal string Path { get; } = path;
            }
            internal static class ChoiceExtensions
            {
                extension(Choice choice)
                {
                    public SiteUrl this[Selection selection] => selection switch
                    {
                        string => @union.Manifest.GetUrl("/intro/"),
                        int => @union.Manifest.GetUrl(choice switch { Known item => item.Path })
                    };
                }
            }
            internal static class Lookup
            {
                internal static SiteUrl Pick(string path, Selection selection) => ((Choice)new Known(path))[selection];
            }
            """ : """

            internal static class Lookup
            {
                internal static SiteUrl Pick(string path, bool known) => known
                    ? @union.Manifest.GetUrl("/intro/") : @union.Manifest.GetUrl(path);
            }
            """;
        using var workspace = new AdhocWorkspace();
        var document = await AddFixProject(workspace, "Keywords", source, languageVersion, [],
            await File.ReadAllTextAsync(Path.Combine(fixtures, "intro.md")));
        var project = document.Project;
        var compilation = (await project.GetCompilationAsync())!;
        using var assembly = new MemoryStream();
        var emit = compilation.Emit(assembly);
        Check(emit.Success, string.Join("\n", emit.Diagnostics));

        var generated = project.Documents.Where(item => item.Name.EndsWith(".g.cs", StringComparison.Ordinal)).ToArray();
        var fixedHtml = generated.Single(item => item.Name.EndsWith(".FixedHtml.g.cs", StringComparison.Ordinal));
        var collection = generated.Single(item => item.Id != fixedHtml.Id
            && item.Name.StartsWith("union.", StringComparison.Ordinal));
        var collectionSource = (await collection.GetTextAsync()).ToString();
        foreach (var spelling in new[] { "namespace @union.@with;", "static partial class @union", "instance.@union",
            "instance.@closed", "instance.@with", "instance.@value", "case \"value\":",
            "instance.@args", "instance.@nint", "instance.@notnull", "instance.@nuint", "instance.@safe",
            "global::@union.@with.@closed<global::@union.@with.@field>", "Name = \"set_with\"" })
            Check(collectionSource.Contains(spelling, StringComparison.Ordinal), "Expected generated source to contain " + spelling);
        var dynamicCollection = generated.Single(item => item.Name.StartsWith("dynamic.", StringComparison.Ordinal));
        var dynamicSource = (await dynamicCollection.GetTextAsync()).ToString();
        Check(dynamicSource.Contains("static partial class @dynamic", StringComparison.Ordinal)
            && dynamicSource.Contains("global::@union.@with.@dynamic.SchemaJson", StringComparison.Ordinal),
            "The collection declaration and type reference escape dynamic");
        var htmlSource = (await fixedHtml.GetTextAsync()).ToString();
        Check(htmlSource.Contains("namespace @union.@with {", StringComparison.Ordinal)
            && htmlSource.Contains("@closed().ToHtmlString()", StringComparison.Ordinal), "Fixed HTML uses escaped source names");

        var diagnostics = await FixProjectDiagnostics(project);
        Check(diagnostics.Length == 1 && diagnostics[0].Id == "LSA1401" && diagnostics[0].Severity == DiagnosticSeverity.Info,
            "Expected exactly one typed reference recommendation: " + string.Join("\n", diagnostics));
        var diagnostic = diagnostics[0];
        Check(diagnostic.Location.SourceTree == await document.GetSyntaxTreeAsync()
            && source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length) == "\"/intro/\"",
            "Report the original literal");
        var action = (await Actions(document, diagnostic)).Single();
        var operation = (await action.GetOperationsAsync(CancellationToken.None)).OfType<ApplyChangesOperation>().Single();
        var changed = operation.ChangedSolution.GetDocument(document.Id)!;
        const string newArgument = "global::@union.@with.@union.Pages.Intro.Route.PublicPath";
        Check((await changed.GetTextAsync()).ToString() == source.Replace("\"/intro/\"", newArgument, StringComparison.Ordinal),
            "The fix replaces only the known route with an escaped generated reference");
        Check(workspace.TryApplyChanges(operation.ChangedSolution), "Apply the fix to the workspace");
        await GenerateFixProject(workspace, project.Id);
        var fixedProject = workspace.CurrentSolution.GetProject(project.Id)!;
        var fixedCompilation = (await fixedProject.GetCompilationAsync())!;
        var compilerDiagnostics = fixedCompilation.GetDiagnostics();
        Check(!compilerDiagnostics.Any(item => item.Severity == DiagnosticSeverity.Error), string.Join("\n", compilerDiagnostics));
        Check((await FixProjectDiagnostics(fixedProject)).IsEmpty, "The fixed program has no analyzer reports");
    }
}
#endif
