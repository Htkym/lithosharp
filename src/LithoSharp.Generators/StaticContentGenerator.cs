using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using LithoSharp.Routing;
using LithoSharp.Internal;
using LithoSharp.Content;

namespace LithoSharp.Generators;

/// <summary>Generates binders, schemas, and references for explicitly declared static content.</summary>
[Generator(LanguageNames.CSharp)]
public sealed class StaticContentGenerator : IIncrementalGenerator
{
    internal static readonly DiagnosticDescriptor InvalidDeclaration = Rule("LSG001", "Invalid static collection declaration");
    private static readonly DiagnosticDescriptor MissingInput = Rule("LSG002", "Invalid static collection input");
    private static readonly DiagnosticDescriptor DuplicateId = Rule("LSG003", "Duplicate static collection identity");
    private static readonly DiagnosticDescriptor InvalidRoute = Rule("LSG004", "Invalid static collection route");

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var fixedSites = context.SyntaxProvider.ForAttributeWithMetadataName("LithoSharp.Content.FixedHtmlSiteAttribute",
            static (node, _) => node is ClassDeclarationSyntax, static (attribute, _) => (INamedTypeSymbol)attribute.TargetSymbol);
        context.RegisterSourceOutput(fixedSites.Combine(context.CompilationProvider).Combine(context.AdditionalTextsProvider.Collect())
            .Combine(context.AnalyzerConfigOptionsProvider), static (output, input) =>
        {
            var model = FixedHtmlPlanModel.Read(input.Left.Left.Left, output.CancellationToken);
            if (model is null || model.Symbol.GetMembers("FixedHtmlPlan").Length != 0)
            {
                Report(output, InvalidDeclaration, input.Left.Left.Left.Locations.First(), "Invalid fixed HTML site or FixedHtmlPlan member collision.");
                return;
            }
            var fingerprint = FixedHtmlPlanModel.Fingerprint(input.Left.Left.Right, input.Left.Right, input.Right, output.CancellationToken);
            output.AddSource(model.Hint.Replace("@", string.Empty),
                SourceText.From(CSharpSource.FixedHtml(model, fingerprint ?? "Unavailable"), Encoding.UTF8));
        });
        var inspected = context.SyntaxProvider.ForAttributeWithMetadataName(
            "LithoSharp.Content.StaticContentCollectionAttribute", static (node, _) => node is ClassDeclarationSyntax,
            static (attribute, cancellation) => Inspect(attribute, cancellation)).Collect();
        var declarations = inspected.SelectMany(static (items, _) => Resolve(items));
        context.RegisterSourceOutput(declarations.Where(static item => item.Error is not null),
            static (output, item) => output.ReportDiagnostic(item.Error!));
        var files = context.AdditionalTextsProvider
            .Select(static (file, cancellation) => (File: file, Text: ReadContent(file, cancellation)))
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Select(static (pair, _) => ReadInput(pair.Left.File, pair.Left.Text, pair.Right));
        var catalog = declarations.Select(static (item, _) => item.Model).Collect().Combine(files.Collect())
            .Select(static (input, cancellation) => ReadCatalog(input.Left, input.Right, cancellation))
            .WithTrackingName("StaticContentCatalog");
        var provenance = inspected.Select(static (items, _) => items.FirstOrDefault(item => item.ManifestCompilation is not null)?.ManifestCompilation)
            .Combine(context.AdditionalTextsProvider.Collect()).Combine(context.AnalyzerConfigOptionsProvider)
            .Select(static (input, cancellation) => input.Left.Left is { } compilation
                ? StaticManifestFingerprint.Create(compilation, input.Left.Right, input.Right, cancellation) : null);
        context.RegisterSourceOutput(catalog.Combine(provenance),
            static (output, input) => Generate(output, input.Left, input.Right));
    }

    private static SourceText? ReadContent(AdditionalText file, CancellationToken cancellation) =>
        file.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || file.Path.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase)
            ? file.GetText(cancellation) : null;

    private static Input ReadInput(AdditionalText file, SourceText? text, AnalyzerConfigOptionsProvider provider)
    {
        var metadata = provider.GetOptions(file);
        string Get(string key) => metadata.TryGetValue("build_metadata.AdditionalFiles." + key, out var value) ? value : string.Empty;
        provider.GlobalOptions.TryGetValue("build_property.MSBuildProjectDirectory", out var projectDirectory);
        return new Input(file.Path, text,
            Get("LithoSharpCollection"), Get("LithoSharpId"), Get("LithoSharpRoute"),
            Get("LithoSharpSite"), Get("LithoSharpVariant"), projectDirectory ?? string.Empty);
    }

    private static Inspection Inspect(GeneratorAttributeSyntaxContext attribute, CancellationToken cancellation)
    {
        var location = attribute.TargetNode.GetLocation();
        Inspection Invalid(string message, Location? member = null) => new(null, member ?? location, message, null);

        if (attribute.TargetSymbol is not INamedTypeSymbol symbol || !symbol.IsStatic || symbol.IsFileLocal || symbol.ContainingType is not null
            || symbol.Arity != 0 || !symbol.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax(cancellation) is ClassDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)))
        {
            return Invalid("The declaration must be a top-level, nongeneric static partial class.");
        }
        var arguments = attribute.Attributes[0].ConstructorArguments;
        if (arguments.Length != 3 || arguments[0].Value is not INamedTypeSymbol front || arguments[1].Value is not ITypeSymbol page || arguments[2].Value is not string rawId)
        {
            return Invalid("The attribute requires front matter and page types and a collection ID.");
        }
        if (!TryId(rawId, out var id) || GeneratorModel.IsScalar(front) || front.IsUnboundGenericType || front.IsRefLikeType
            || front.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            || GeneratorModel.IsList(front) || GeneratorModel.IsDictionary(front)
            || page.SpecialType == SpecialType.System_Void || page.TypeKind is TypeKind.Pointer or TypeKind.Error
            || page is INamedTypeSymbol { IsUnboundGenericType: true } or { IsRefLikeType: true }
            || page.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return Invalid("The collection ID or declared types are invalid.");
        }
        var named = attribute.Attributes[0].NamedArguments;
        var site = named.FirstOrDefault(pair => pair.Key == "Site").Value.Value as string ?? string.Empty;
        var variant = named.FirstOrDefault(pair => pair.Key == "Variant").Value.Value as string ?? string.Empty;
        if (named.Any(pair => (pair.Key is "Site" or "Variant") && pair.Value.Value is not string)
            || !TryScope(site, out site) || !TryScope(variant, out variant))
        {
            return Invalid("Site and variant identities must be empty or valid IDs.");
        }
        try
        {
            var emitSchema = named.Any(pair => pair.Key == "EmitJsonSchema" && pair.Value.Value is true);
            var emitManifest = named.Any(pair => pair.Key == "EmitStaticSiteManifest" && pair.Value.Value is true);
            var generatedNames = new[] { "Binder", "SchemaJson", "Catalog", "Pages", "Entries", "Ids", "BinderImpl" }
                .Concat(emitManifest ? new[] { "Manifest" } : Array.Empty<string>())
                .Concat(emitSchema ? new[] { "WriteJsonSchema" } : Array.Empty<string>());
            var collision = generatedNames.FirstOrDefault(name => symbol.Name == name || symbol.GetMembers(name).Length != 0);
            if (collision is not null)
            {
                var memberLocation = symbol.GetMembers(collision).SelectMany(member => member.Locations).FirstOrDefault(item => item.IsInSource);
                return Invalid("Generated member '" + collision + "' conflicts with the collection type name or an existing member. Rename the declaration or member.",
                    memberLocation);
            }
            var emitter = new BinderEmitter(front);
            if (named.Any(pair => pair.Key == "InputRoot" && pair.Value.Value is not string))
                throw new InvalidOperationException("The input root must be a non-null relative path or empty for legacy declarations.");
            var inputRoot = named.FirstOrDefault(pair => pair.Key == "InputRoot").Value.Value as string ?? string.Empty;
            if (inputRoot.Length != 0)
            {
                _ = ContentInputPolicy.NormalizePath(inputRoot);
                inputRoot = inputRoot.Replace('\\', '/');
            }
            var inputProfile = (ContentInputProfile)(named.FirstOrDefault(pair => pair.Key == "InputProfile").Value.Value as int? ?? 0);
            if (!Enum.IsDefined(typeof(ContentInputProfile), inputProfile))
                throw new InvalidOperationException("The input profile is invalid.");
            if (inputProfile == ContentInputProfile.OpenKnowledgeFormat && inputRoot.Length == 0)
                throw new InvalidOperationException("An OKF collection requires an explicit bundle InputRoot.");
            var body = named.FirstOrDefault(pair => pair.Key == "BodyType").Value.Value as ITypeSymbol;
            if (body is not null && (body.SpecialType == SpecialType.System_Void || body.TypeKind is TypeKind.Pointer or TypeKind.Error || body is INamedTypeSymbol { IsUnboundGenericType: true } or { IsRefLikeType: true }))
                throw new InvalidOperationException("The content body must be a closed, non-ref type.");
            var model = new Declaration(symbol.Name, symbol.ToDisplayString(),
                symbol.ContainingNamespace.IsGlobalNamespace ? null : CSharpSource.Namespace(symbol.ContainingNamespace),
                symbol.DeclaredAccessibility == Accessibility.Public, CSharpSource.GeneratedTypeAttributes(symbol),
                GeneratorModel.Display(front), GeneratorModel.Display(page), body is null ? "string" : GeneratorModel.Display(body),
                id, site, variant, emitSchema, emitManifest, inputRoot, inputProfile, emitter.Emit(front, symbol),
                SchemaEmitter.Emit(front, emitter.ObjectTypes), new StaticYamlValidation(front));
            return new(model, location, null, emitManifest ? attribute.SemanticModel.Compilation : null);
        }
        catch (Exception failure) when (failure is InvalidOperationException or ArgumentException)
        {
            return Invalid(failure.Message);
        }
    }

    private static IEnumerable<(Declaration? Model, Diagnostic? Error)> Resolve(ImmutableArray<Inspection> items)
    {
        var identities = new HashSet<(string Id, string Site, string Variant)>();
        foreach (var item in items)
        {
            if (item.Model is not { } model)
                yield return (null, Diagnostic.Create(InvalidDeclaration, item.Location, item.Error));
            else if (!identities.Add((model.Id, model.Site, model.Variant)))
                yield return (null, Diagnostic.Create(DuplicateId, item.Location, "Duplicate collection ID '" + model.Id + "'."));
            else
                yield return (model, null);
        }
    }

    private static Catalog ReadCatalog(ImmutableArray<Declaration?> declarations, ImmutableArray<Input> files, CancellationToken cancellation)
    {
        var diagnostics = new List<Diagnostic>();
        void Fail(DiagnosticDescriptor rule, Location location, string message) =>
            diagnostics.Add(Diagnostic.Create(rule, location, message));
        var collections = declarations.OfType<Declaration>().Select(model => new Collection(model)).ToList();
        var routes = new List<(string Site, string Variant, SiteRoute Route)>();
        foreach (var input in files)
        {
            cancellation.ThrowIfCancellationRequested();
            if (input.Collection.Length == 0 && input.Id.Length == 0 && input.Route.Length == 0 && input.Site.Length == 0 && input.Variant.Length == 0)
                continue;
            var collection = TryId(input.Collection, out var collectionId) && TryScope(input.Site, out var site) && TryScope(input.Variant, out var variant)
                ? collections.FirstOrDefault(item => item.Model.Id == collectionId && item.Model.Site == site && item.Model.Variant == variant) : null;
            if (collection is null)
            {
                Fail(MissingInput, input.Location, "The input requires an existing collection in its site/variant scope, readable content, a valid entry ID, and a route.");
                continue;
            }
            string name;
            string sourcePath;
            string inputPath;
            ContentInputKind? kind;
            try
            {
                var physicalSourcePath = ContentInputPolicy.ProjectRelativePath(input.Path, input.ProjectDirectory);
                sourcePath = ContentInputPolicy.NormalizePath(physicalSourcePath);
                inputPath = ContentInputPolicy.RelativeToDeclaredRoot(physicalSourcePath, collection.Model.InputRoot);
                kind = ContentInputPolicy.Classify(inputPath, collection.Model.InputProfile);
                // Legacy explicit MDX inputs do not belong to checked Markdown directory discovery.
                if (kind is null && collection.Model.InputRoot.Length == 0 && collection.Model.InputProfile == ContentInputProfile.Markdown
                    && inputPath.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase) && !ContentInputPolicy.IsPartial(inputPath))
                    kind = ContentInputKind.Markdown;
                if (kind is null)
                    continue;
                name = InputName(sourcePath);
            }
            catch (ArgumentException failure)
            {
                Fail(MissingInput, input.Location, failure.Message);
                continue;
            }
            if ((kind != ContentInputKind.Auxiliary && input.Text is null) || !TryId(input.Id, out var entryId) || input.Route.Length == 0)
            {
                Fail(MissingInput, input.Location, "The input requires readable content, a valid entry ID, and a route.");
                continue;
            }
            if (collection.Entries.Any(entry => ContentInputPolicy.PathComparer.Equals(entry.InputPath, inputPath)))
            {
                Fail(DuplicateId, input.Location, "Static inputs collide at normalized relative path '" + inputPath + "'.");
                continue;
            }
            if (name is "Pages" or "Entries" or "Ids" or "Catalog" || collection.Entries.Any(entry => entry.Id == entryId || entry.Name == name))
            {
                Fail(DuplicateId, input.Location, "Duplicate entry ID or generated member name '" + name + "'.");
                continue;
            }
            SiteRoute route;
            try
            {
                route = input.Route.EndsWith("/", StringComparison.Ordinal)
                    ? SiteRoute.ForDirectoryIndex(input.Route) : SiteRoute.ForFile(input.Route);
            }
            catch (Exception failure) when (failure is ArgumentException or UriFormatException)
            {
                Fail(InvalidRoute, input.Location, failure.Message);
                continue;
            }
            if (routes.Any(existing => existing.Site == collection.Model.Site && existing.Variant == collection.Model.Variant
                && Conflicts(existing.Route.RelativeOutputPath, route.RelativeOutputPath)))
            {
                Fail(InvalidRoute, input.Location, "The route conflicts with another static entry's output: " + route.RelativeOutputPath);
                continue;
            }
            routes.Add((collection.Model.Site, collection.Model.Variant, route));
            if (collection.Model.InputProfile == ContentInputProfile.Markdown)
            {
                var raw = input.Text!;
                var markdown = MarkdownSourceHostAdapter.ParseForCompiler(raw, cancellation);
                if (!collection.Model.Validation.Validate(input.Path, raw, markdown, diagnostics.Add, cancellation))
                    Fail(MissingInput, input.Location, "Markdown front matter could not be verified ("
                        + string.Join(", ", markdown.Diagnostics.Select(diagnostic => diagnostic.Id)) + ").");
            }
            collection.Entries.Add(new Entry(name, entryId, sourcePath, input.Route, route.PublicPath.EndsWith("/", StringComparison.Ordinal), inputPath, kind.Value));
        }
        return new(collections, diagnostics, declarations.Length == collections.Count
            && !diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    private static void Generate(SourceProductionContext output, Catalog catalog, string? fingerprint)
    {
        foreach (var diagnostic in catalog.Diagnostics)
            output.ReportDiagnostic(diagnostic);
        foreach (var collection in catalog.Collections)
        {
            output.CancellationToken.ThrowIfCancellationRequested();
            var source = Render(collection.Model, collection.Entries, fingerprint, catalog.Complete);
            using var hash = SHA256.Create();
            var suffix = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(collection.Model.QualifiedName))).Replace("-", string.Empty);
            output.AddSource(collection.Model.Name + "." + suffix + ".g.cs", SourceText.From(source, Encoding.UTF8));
        }
    }

    private static string Render(Declaration collection, List<Entry> entries, string? fingerprint, bool complete)
    {
        var text = new StringBuilder("// <auto-generated />\n#nullable enable\n");
        if (collection.Namespace is not null)
            text.AppendLine("namespace " + collection.Namespace + ";");
        text.Append(collection.Attributes);
        text.AppendLine((collection.Public ? "public" : "internal")
            + " static partial class " + CSharpSource.Identifier(collection.Name));
        text.AppendLine("{");
        var front = collection.Front;
        var page = collection.Page;
        text.AppendLine("/// <summary>Binds front matter using generated member assignments.</summary>");
        text.AppendLine($"public static global::LithoSharp.Content.IContentFrontMatterBinder<{front}> Binder {{ get; }} = new BinderImpl();");
        text.AppendLine("/// <summary>JSON Schema for this collection's front matter.</summary>");
        text.AppendLine("public const string SchemaJson = " + GeneratorModel.Literal(collection.Schema) + ";");
        if (collection.EmitSchema)
        {
            text.AppendLine("/// <summary>Writes the schema to an explicitly selected file.</summary>");
            text.AppendLine("public static void WriteJsonSchema(string outputPath) => global::System.IO.File.WriteAllText(outputPath, SchemaJson, new global::System.Text.UTF8Encoding(false));");
        }
        text.AppendLine("/// <summary>Declared inputs shared by references and explicit runtime route registration.</summary>");
        text.AppendLine("public static global::LithoSharp.Content.StaticContentCatalog Catalog { get; } = new(");
        text.AppendLine("new global::LithoSharp.Content.ContentCollectionId(" + GeneratorModel.Literal(collection.Id) + "),");
        text.AppendLine("new global::LithoSharp.Content.StaticContentCatalogEntry[] {");
        foreach (var entry in entries.OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            var route = "global::LithoSharp.Routing.SiteRoute." + (entry.Directory ? "ForDirectoryIndex" : "ForFile") + "(" + GeneratorModel.Literal(entry.Route) + ")";
            text.AppendLine("new(new global::LithoSharp.Content.ContentEntryId(" + GeneratorModel.Literal(entry.Id) + "), "
                + GeneratorModel.Literal(entry.SourcePath) + ", " + route + ", " + GeneratorModel.Literal(entry.InputPath)
                + ", global::LithoSharp.Content.ContentInputKind." + entry.Kind + "),");
        }
        text.AppendLine("}, " + GeneratorModel.Literal(collection.InputRoot) + ", global::LithoSharp.Content.ContentInputProfile."
            + collection.InputProfile + ", " + GeneratorModel.Literal(collection.Site) + ", " + GeneratorModel.Literal(collection.Variant) + ");");
        if (collection.EmitManifest)
        {
            // Discovery preserves OKF roles; ordinary typed-schema validation cannot certify them.
            var closed = complete && fingerprint is not null && collection.InputProfile == ContentInputProfile.Markdown;
            var paths = entries.OrderBy(entry => entry.Name, StringComparer.Ordinal).Select(entry =>
                entry.Directory ? SiteRoute.ForDirectoryIndex(entry.Route).PublicPath : SiteRoute.ForFile(entry.Route).PublicPath);
            text.AppendLine("/// <summary>Explicit immutable route lookup; anchors/assets and site publication are not certified.</summary>");
            text.AppendLine("[global::LithoSharp.Content.StaticSiteManifestSource(" + GeneratorModel.Literal(StaticManifestFingerprint.Contract) + ", "
                + GeneratorModel.Literal(fingerprint ?? "") + ", " + GeneratorModel.Literal(closed ? "Closed" : "Open") + ", "
                + GeneratorModel.Literal(collection.Site) + ", " + GeneratorModel.Literal(collection.Variant) + ", new string[] {"
                + string.Join(", ", paths.Select(GeneratorModel.Literal)) + "})]");
            text.AppendLine("public static global::LithoSharp.Content.StaticSiteManifest Manifest { get; } = "
                + (closed ? "global::LithoSharp.Content.StaticSiteManifest.Create(Catalog, " + GeneratorModel.Literal(fingerprint!) + ")"
                    : "global::LithoSharp.Content.StaticSiteManifest.Open(Catalog)") + ";");
        }
        foreach (var group in new[] { "Pages", "Entries", "Ids" })
        {
            text.AppendLine("/// <summary>References derived from declared static content paths.</summary>");
            text.Append(CSharpSource.GeneratedTypeAttributes());
            text.AppendLine("public static class " + group + " {");
            foreach (var entry in entries.OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                var id = "new global::LithoSharp.Content.ContentEntryId(" + GeneratorModel.Literal(entry.Id) + ")";
                var catalogEntry = "Catalog.GetEntry(" + id + ")";
                var route = catalogEntry + ".Route";
                var pageId = $"page:collection:{collection.Id.Length}:{collection.Id}:{entry.Id.Length}:{entry.Id}";
                var type = group == "Pages" ? $"global::LithoSharp.Pages.PageRef<{page}>"
                    : group == "Entries" ? $"global::LithoSharp.Content.ContentRef<global::LithoSharp.Content.ContentEntry<{front}, {collection.Body}>>"
                    : "global::LithoSharp.Content.ContentEntryId";
                var value = group == "Pages" ? "new(new global::LithoSharp.Pages.PageId(" + GeneratorModel.Literal(pageId) + "), " + route + ")"
                    : group == "Entries" ? "new(Catalog.CollectionId, " + catalogEntry + ".Id, " + route + ")" : catalogEntry + ".Id";
                text.AppendLine("/// <summary>A reference to a declared static content input.</summary>");
                text.AppendLine("public static " + type + " " + entry.Name + " { get; } = " + value + ";");
            }
            text.AppendLine("}");
        }
        text.Append(collection.Binder);
        return text.AppendLine("}").ToString();
    }

    private static bool TryId(string value, out string id) => ContentInputPolicy.TryIdentity(value, out id);

    private static bool TryScope(string value, out string id)
    {
        return ContentInputPolicy.TryScope(value, out id);
    }

    private static string InputName(string relative)
    {
        var dot = relative.LastIndexOf('.');
        if (dot > relative.LastIndexOf('/'))
            relative = relative.Substring(0, dot);
        var parts = relative.Split(new[] { '/', '-', '_', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var name = string.Join("_", parts.Select(part => char.ToUpperInvariant(part[0]) + part.Substring(1)));
        name = string.Concat(name.Select(character => SyntaxFacts.IsIdentifierPartCharacter(character) ? character : '_'));
        if (name.Length == 0 || !SyntaxFacts.IsIdentifierStartCharacter(name[0]))
            name = "_" + name;
        return CSharpSource.Identifier(name);
    }

    private static bool Conflicts(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase)
        || left.StartsWith(right + "/", StringComparison.OrdinalIgnoreCase) || right.StartsWith(left + "/", StringComparison.OrdinalIgnoreCase);
    private static DiagnosticDescriptor Rule(string id, string title) => new(id, title, "{0}", "LithoSharp", DiagnosticSeverity.Error, true);
    private static void Report(SourceProductionContext output, DiagnosticDescriptor rule, Location location, string message) => output.ReportDiagnostic(Diagnostic.Create(rule, location, message));

    private sealed record Inspection(Declaration? Model, Location Location, string? Error, Compilation? ManifestCompilation);
    private sealed record Declaration(string Name, string QualifiedName, string? Namespace, bool Public, string Attributes,
        string Front, string Page, string Body, string Id, string Site, string Variant, bool EmitSchema, bool EmitManifest,
        string InputRoot, ContentInputProfile InputProfile, string Binder, string Schema, StaticYamlValidation Validation);
    private sealed record Catalog(List<Collection> Collections, List<Diagnostic> Diagnostics, bool Complete);
    private sealed class Collection(Declaration model)
    {
        public Declaration Model { get; } = model;
        public List<Entry> Entries { get; } = new();
    }

    private sealed record Entry(string Name, string Id, string SourcePath, string Route, bool Directory, string InputPath, ContentInputKind Kind);
    private sealed record Input(string Path, SourceText? Text, string Collection, string Id, string Route, string Site, string Variant, string ProjectDirectory)
    {
        public Location Location => Location.Create(Path, default, new LinePositionSpan(default, default));
    }
}
