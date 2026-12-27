using System.IO.Compression;
using System.Text.Json;
using LithoSharp.Diagnostics;
using LithoSharp.Documentation;
using LithoSharp.Internal;
using LithoSharp.Quality;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace LithoSharp.Tool;

internal static partial class ApiDiffCommand
{
    private sealed record ApiSnapshot(ApiMember[] Members, CSharpCompilation? Compilation, Dictionary<string, string> Groups);
    private sealed record Impact(string Path, int Line, int Column, string Id, string Kind);
    private sealed record AssemblyInput(string Path, byte[] Dll, byte[] Xml);

    internal static async Task<int> RunAsync(CommandOptions options, CancellationToken token)
    {
        var baseline = options.Value("baseline") ?? throw new CliUsageException("api-diff requires --baseline <dll|nupkg|openapi.json>.");
        var site = DocumentationProject.Open(options.Project);
        var before = await ReadAsync([Path.GetFullPath(baseline)], token);
        string[] current;
        if (options.Value("current") is { } path)
        {
            var full = Path.GetFullPath(path);
            current = Path.GetExtension(full).ToLowerInvariant() is ".csproj" or ".slnx"
                ? await (site with { Projects = ApiProject.Expand(site.Root, [full]).ToArray() }).BuildAssembliesAsync("Release", token)
                : [full];
        }
        else
            current = before.Compilation is null ? site.Site.Api.OpenApi.Select(file => Path.GetFullPath(file, site.Root)).ToArray()
                : await site.BuildAssembliesAsync("Release", token);
        if (current.Length == 0)
            throw new CliUsageException("Specify --current or configure the corresponding api.projects or api.openapi inputs.");
        var after = await ReadAsync(current, token);
        if ((before.Compilation is null) != (after.Compilation is null))
            throw new CliUsageException("Select two .NET inputs or two OpenAPI inputs.");
        var members = before.Members.Concat(after.Members).Where(m => m.Symbol is null ||
            m.Symbol.Visibility is ApiVisibility.Public or ApiVisibility.Protected or ApiVisibility.ProtectedInternal)
            .DistinctBy(m => m.Id, StringComparer.Ordinal).ToDictionary(m => m.Id, StringComparer.Ordinal);
        var changes = ApiReferenceSite.Compare(before.Members.Where(m => members.ContainsKey(m.Id)), after.Members.Where(m => members.ContainsKey(m.Id)));
        var impacts = await FindImpactsAsync(site, changes, members, before, after, token);
        static bool Breaking(string kind) => kind is "removed" or "signature" or "visibility";
        var fail = options.Has("fail-on-breaking") && impacts.Any(i => Breaking(i.Kind));
        var exit = fail ? 1 : 0;
        switch (options.Value("format"))
        {
            case "json":
                var response = SiteCommands.Envelope(!fail, exit);
                response["changes"] = JsonSerializer.SerializeToNode(changes, JsonSerializerOptions.Web);
                response["impacts"] = JsonSerializer.SerializeToNode(impacts, JsonSerializerOptions.Web);
                Console.WriteLine(response.ToJsonString());
                break;
            case "sarif":
                var diagnostics = new List<SiteDiagnostic>();
                foreach (var change in changes)
                {
                    var matches = impacts.Where(i => i.Id == change.Id && i.Kind == change.Kind);
                    var message = $"{change.Kind}: {change.Id}";
                    if (!matches.Any())
                        diagnostics.Add(new("LSAPI002", SiteDiagnosticSeverity.Info, message));
                    foreach (var impact in matches)
                        diagnostics.Add(new("LSAPI002", fail && Breaking(impact.Kind) ? SiteDiagnosticSeverity.Error : SiteDiagnosticSeverity.Warning,
                            message, new(impact.Path, impact.Line, impact.Column)));
                }
                Console.WriteLine(new SiteQualityReport(diagnostics).Format(SiteDiagnosticFormat.Sarif));
                break;
            case "markdown":
                Console.WriteLine("## API changes\n\n| Change | Symbol |\n| --- | --- |");
                foreach (var change in changes)
                    Console.WriteLine($"| {change.Kind} | {Cell(change.Id)} |");
                Console.WriteLine("\n## Affected documents\n\n| Document | Line | Column | Change | Symbol |\n| --- | --- | --- | --- | --- |");
                foreach (var impact in impacts)
                    Console.WriteLine($"| {Cell(impact.Path)} | {impact.Line} | {impact.Column} | {impact.Kind} | {Cell(impact.Id)} |");
                break;
            default:
                foreach (var change in changes)
                    Console.WriteLine($"{change.Kind} {change.Id}");
                foreach (var impact in impacts)
                    Console.WriteLine($"{impact.Path}({impact.Line},{impact.Column}): {impact.Kind} {impact.Id}");
                Console.WriteLine($"{changes.Count} API changes, {impacts.Length} document references.");
                break;
        }
        return exit;

        static string Cell(string value) => Html.Encode(value).Replace("|", "&#124;", StringComparison.Ordinal).ReplaceLineEndings(" ");
    }

    private static async Task<ApiSnapshot> ReadAsync(string[] files, CancellationToken token)
    {
        if (files.All(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            var entries = files.SelectMany(file => OpenApiReferenceReader.Read(File.ReadAllBytes(file), includeSchemas: true)).ToArray();
            return new(entries, null, []);
        }
        var assemblies = files.SelectMany(Assemblies).ToArray();
        var metadata = await ExplicitCSharpSnapshot.LoadAsync([], [], null, token);
        var images = assemblies.Select(input => MetadataReference.CreateFromImage(input.Dll, filePath: input.Path)).ToArray();
        var compilation = CSharpCompilation.Create("LithoSharp.Examples", [DocumentationProject.Imports],
            metadata.Metadata.Concat(images), new CSharpCompilationOptions(OutputKind.ConsoleApplication, metadataImportOptions: MetadataImportOptions.All));
        var members = new List<ApiMember>();
        var groups = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < images.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            if (compilation.GetAssemblyOrModuleSymbol(images[index]) is not IAssemblySymbol assembly)
                throw new InvalidDataException($"Cannot read .NET metadata from '{assemblies[index].Path}'.");
            var symbols = new List<ApiSymbol>();
            foreach (var symbol in Symbols(assembly.GlobalNamespace))
            {
                if (symbol.GetDocumentationCommentId() is not { } id)
                    continue;
                var name = symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } ? "#ctor" : symbol.Name;
                var group = symbol is INamedTypeSymbol ? id[2..] : symbol.ContainingType.GetDocumentationCommentId()![2..] + "." + name;
                if (!groups.TryAdd(id, group))
                    throw new InvalidDataException($"Ambiguous API identity '{id}'.");
                symbols.Add(Describe(id, symbol));
            }
            var source = new ApiAssemblySource(assembly.Name, symbols, new Dictionary<string, DocumentKey>());
            var input = new ApiReferenceInput("api", new("current", "en", ".", "api"), assemblies[index].Path);
            var reader = new ApiXmlReferenceReader([(input, assemblies[index].Xml, source)]);
            members.AddRange(reader.Read(key => SiteUrl.FromAbsolute("https://localhost" + ApiReferenceSite.RouteFor("api", key.Id).PublicPath), expandInheritDoc: false)
                .Select(pair => pair.Value).Where(member => member.Symbol is not null));
        }
        return new(members.ToArray(), compilation, groups);
    }

    private static IEnumerable<AssemblyInput> Assemblies(string file)
    {
        if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            var xml = Path.ChangeExtension(file, ".xml");
            yield return new(file, File.ReadAllBytes(file), File.Exists(xml) ? File.ReadAllBytes(xml) : "<doc><members/></doc>"u8.ToArray());
            yield break;
        }
        if (!file.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
            throw new CliUsageException($"Expected a .dll, .nupkg or OpenAPI JSON file: {file}");
        using var archive = ZipFile.OpenRead(file);
        var groups = archive.Entries.Where(e => e.FullName.Split('/') is ["lib" or "ref", _, _]
            && e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (groups.Length == 0)
            throw new InvalidDataException($"No library assembly in '{file}'.");
        foreach (var group in groups)
        {
            var dll = group.OrderByDescending(e => e.FullName.Split('/')[1] == $"net{Environment.Version.Major}.0")
                .ThenByDescending(e => e.FullName.StartsWith("lib/", StringComparison.Ordinal))
                .ThenByDescending(e => e.FullName, StringComparer.Ordinal).First();
            var xml = archive.GetEntry(Path.ChangeExtension(dll.FullName, ".xml"));
            yield return new(dll.FullName, Read(dll), xml is null ? "<doc><members/></doc>"u8.ToArray() : Read(xml));
        }

        static byte[] Read(ZipArchiveEntry entry)
        {
            using var stream = entry.Open();
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return bytes.ToArray();
        }
    }

    private static IEnumerable<ISymbol> Symbols(INamespaceOrTypeSymbol scope)
    {
        foreach (var member in scope.GetMembers())
        {
            if (member is INamespaceSymbol child)
            {
                foreach (var item in Symbols(child))
                    yield return item;
            }
            else if (member is INamedTypeSymbol { CanBeReferencedByName: true } type)
            {
                yield return type;
                foreach (var item in Symbols(type))
                    yield return item;
            }
            else if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.Constructor or MethodKind.Conversion or MethodKind.UserDefinedOperator }
                or (IPropertySymbol or IFieldSymbol or IEventSymbol) && !member.IsImplicitlyDeclared)
                yield return member;
        }
    }

    private static readonly SymbolDisplayFormat Signature = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeTypeConstraints,
        memberOptions: SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeModifiers
            | SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeConstantValue | SymbolDisplayMemberOptions.IncludeRef,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeParamsRefOut | SymbolDisplayParameterOptions.IncludeDefaultValue | SymbolDisplayParameterOptions.IncludeExtensionThis,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        kindOptions: SymbolDisplayKindOptions.IncludeTypeKeyword,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    private static ApiSymbol Describe(string id, ISymbol symbol)
    {
        var access = symbol.DeclaredAccessibility;
        for (var owner = symbol.ContainingType; owner is not null; owner = owner.ContainingType)
            if (owner.DeclaredAccessibility != Accessibility.Public && access is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal)
                access = owner.DeclaredAccessibility;
        var visibility = access switch
        {
            Accessibility.Public => ApiVisibility.Public,
            Accessibility.Protected => ApiVisibility.Protected,
            Accessibility.ProtectedOrInternal => ApiVisibility.ProtectedInternal,
            Accessibility.ProtectedAndInternal => ApiVisibility.PrivateProtected,
            Accessibility.Internal => ApiVisibility.Internal,
            _ => ApiVisibility.Private
        };
        var obsolete = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute");
        return new(id, symbol.ToDisplayString(Signature), visibility)
        {
            ObsoleteMessage = obsolete?.ToString(),
            Inheritance = symbol is INamedTypeSymbol type
                ? type.Interfaces.Cast<INamedTypeSymbol?>().Prepend(type.BaseType).OfType<INamedTypeSymbol>()
                    .Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).ToArray() : []
        };
    }
}
