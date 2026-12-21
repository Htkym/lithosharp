using LithoSharp.Configuration;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.Inspection;
using System.Text.Json;

namespace LithoSharp.Tests;

public sealed class MarkdownComponentTests
{
    private const string Badge = ":::component name=\"version-badge\" version=\"<3&>\" stability=\"Stable\"\n:::";

    [Test]
    public async Task RegisteredComponentsBindTypedPropsAndPreserveGenericContainers()
    {
        var compiler = Compiler(Registry);
        var result = compiler.Analyze(Badge, new DocumentSource("page.md", 0), CancellationToken.None, null,
            ComponentRenderingContext.Create(new SiteSettings()));
        await Assert.That(result.Html).Contains("<span class=\"version-badge\" data-stability=\"Stable\">Version &lt;3&amp;&gt;</span>");
        await Assert.That(result.Semantics!.Diagnostics.Count).IsEqualTo(0);
        await Assert.That(result.Semantics.Components.Single().Name).IsEqualTo("version-badge");
        await Assert.That(compiler.ParseCount).IsEqualTo(1);
        var generic = compiler.Compile(":::feature\nOrdinary container\n:::", ComponentRenderingContext.Create(new SiteSettings()));
        await Assert.That(generic.Html).Contains("<div class=\"feature\">\n<p>Ordinary container</p>");
        var literal = compiler.Compile(Badge.Replace("<3&>", "{1 + 2}", StringComparison.Ordinal),
            ComponentRenderingContext.Create(new SiteSettings()));
        await Assert.That(literal.Html).Contains("Version {1 + 2}");
        var unregistered = new LithoMarkdownCompiler(MarkdownCompilerOptions.Default with
        {
            Markdown = new MarkdownOptions { ProfileId = MarkdownOptions.DocumentationProfile },
        }).Analyze(Badge, new DocumentSource("page.md", 0), CancellationToken.None, null,
            ComponentRenderingContext.Create(new SiteSettings()));
        await Assert.That(unregistered.Semantics!.Diagnostics.Single().Id).IsEqualTo(MarkdownComponentDiagnosticIds.UnknownComponent);
    }

    [Test]
    public async Task InvalidComponentPropsReportTheirNativeAttributeLocations()
    {
        foreach (var (body, id, token) in new[]
        {
            (Badge.Replace("version-badge", "missing", StringComparison.Ordinal), MarkdownComponentDiagnosticIds.UnknownComponent, "missing"),
            (Badge.Replace("Stable", "Future", StringComparison.Ordinal), ContentFrontMatterDiagnosticIds.InvalidValue, "Future"),
            (Badge.Replace("stability=\"Stable\"", "extra=\"unknown\"", StringComparison.Ordinal), ContentFrontMatterDiagnosticIds.UnknownField, "extra"),
            (Badge.Replace("version=\"<3&>\" ", "", StringComparison.Ordinal), ContentFrontMatterDiagnosticIds.MissingRequiredField, "component"),
            (Badge.Replace("\n:::", "\nChild content\n:::", StringComparison.Ordinal), MarkdownComponentDiagnosticIds.InvalidInvocation, "Child content"),
        })
        {
            var raw = "😀\r\n\r\n" + body.Replace("\n", "\r\n", StringComparison.Ordinal);
            var result = Compiler(Registry).Analyze(raw,
                new DocumentSource("original.md", 27) { BodyStartLine = 6 }, CancellationToken.None, null,
                ComponentRenderingContext.Create(new SiteSettings()));
            var failure = result.Semantics!.Diagnostics.Single(diagnostic => diagnostic.Severity == SiteDiagnosticSeverity.Error);
            await Assert.That(failure.Id).IsEqualTo(id);
            var prefix = raw[..raw.IndexOf(token, StringComparison.Ordinal)];
            await Assert.That(failure.Location!.FilePath).IsEqualTo("original.md");
            await Assert.That(failure.Location.Line).IsEqualTo(6 + prefix.Count(static character => character == '\n'));
            await Assert.That(failure.Location.Column).IsEqualTo(prefix.Length - prefix.LastIndexOf('\n'));
        }
    }

    [Test]
    public async Task StaticComponentInspectionDoesNotRunBindersOrComponents()
    {
        var registry = new MarkdownComponentRegistry([
            MarkdownComponentRegistration.Create("version-badge", new NeverRender(), new NeverBind(), "static-inspection:v1")
        ]);
        var compiler = Compiler(registry);
        var result = compiler.AnalyzeForInspection(Badge.Replace("Stable", "Future", StringComparison.Ordinal), new DocumentSource("editor.md", 0));
        await Assert.That(result.Html).IsEqualTo(string.Empty);
        await Assert.That(result.Semantics!.Diagnostics.Single().Id).IsEqualTo(ContentFrontMatterDiagnosticIds.InvalidValue);
        await Assert.That(result.Semantics.Components.Single().Name).IsEqualTo("version-badge");
        var raw = "---\ntitle: Editor\n---\n" + Badge;
        var document = DocumentInspection.Inspect("editor.md", raw, new DocumentInspectionOptions
        {
            Markdown = new MarkdownOptions { ProfileId = MarkdownOptions.DocumentationProfile, Components = registry },
        });
        var descriptors = JsonSerializer.Deserialize<MarkdownComponentSchema[]>(JsonSerializer.Serialize(registry.Schemas))!;
        var values = MarkdownComponentEditing.Complete(document, raw.IndexOf("Stable", StringComparison.Ordinal) + 2, descriptors);
        await Assert.That(values.Select(static value => value.Label)).IsEquivalentTo(new[] { "Preview", "Stable" });
        var names = MarkdownComponentEditing.Complete(document, raw.IndexOf("version-badge", StringComparison.Ordinal) + 2, descriptors);
        await Assert.That(names.Single().Label).IsEqualTo("version-badge");
        await Assert.That(MarkdownComponentEditing.Hover(document, raw.IndexOf("stability", StringComparison.Ordinal) + 2, descriptors)!.Contents)
            .Contains("stability: enum");
    }

    private static readonly MarkdownComponentRegistry Registry = new([
        MarkdownComponentRegistration.Create("version-badge", new BadgeComponent(), GeneratedVersionBadges.Binder, "badge:v1")
    ]);

    private sealed class BadgeComponent : ISiteComponent<VersionBadgeProps>
    {
        public IHtmlContent Render(VersionBadgeProps props, ComponentRenderingContext context) =>
            Html.UnsafeRaw(DocsSampleComponents.Render("version-badge", new Dictionary<string, object?>
            {
                ["version"] = props.Version,
                ["stability"] = props.Stability.ToString()
            }).ToHtml());
    }

    private static LithoMarkdownCompiler Compiler(MarkdownComponentRegistry registry) => new(
        MarkdownCompilerOptions.Default with { Markdown = new MarkdownOptions { ProfileId = MarkdownOptions.DocumentationProfile, Components = registry } });

    private sealed class NeverBind : IContentFrontMatterBinder<VersionBadgeProps>, IContentFrontMatterSchemaProvider
    {
        public string SchemaJson => ((IContentFrontMatterSchemaProvider)GeneratedVersionBadges.Binder).SchemaJson;
        public ContentParseResult<VersionBadgeProps> Bind(IReadOnlyDictionary<string, object?> values, SiteSourceLocation? sourceLocation = null) =>
            throw new InvalidOperationException("The editor must not invoke a component binder.");
    }

    private sealed class NeverRender : ISiteComponent<VersionBadgeProps>
    {
        public IHtmlContent Render(VersionBadgeProps props, ComponentRenderingContext context) =>
            throw new InvalidOperationException("The editor must not invoke component rendering.");
    }
}
