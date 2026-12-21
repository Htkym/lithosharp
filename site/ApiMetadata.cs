using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

internal static class ApiMetadata
{
    internal static readonly string[] Packages = ["LithoSharp", "LithoSharp.Mdx", "LithoSharp.Testing", "LithoSharp.Website"];

    internal sealed record Snapshot(IReadOnlyDictionary<string, IReadOnlyList<ISymbol>> Assemblies);

    internal static Snapshot Read(string assemblyDirectory)
    {
        var paths = (((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?.Split(Path.PathSeparator) ?? [])
            .Where(path => !Packages.Contains(Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase))
            .Concat(Packages.Select(package => Path.Combine(assemblyDirectory, package + ".dll")))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var references = paths.ToDictionary(path => path, path => MetadataReference.CreateFromFile(path), StringComparer.OrdinalIgnoreCase);
        var compilation = CSharpCompilation.Create("WebsitePublicApi", references: references.Values,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var assemblies = Packages.ToDictionary(package => package, package =>
        {
            var reference = references[Path.Combine(assemblyDirectory, package + ".dll")];
            var assembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(reference)!;
            return (IReadOnlyList<ISymbol>)Namespace(assembly.GlobalNamespace)
                .Where(symbol => package != "LithoSharp.Website" || symbol.ContainingNamespace.ToDisplayString() == "LithoSharp.Website.Examples")
                .OrderBy(symbol => symbol.GetDocumentationCommentId(), StringComparer.Ordinal).ToArray();
        }, StringComparer.Ordinal);
        return new(assemblies);
    }

    private static IEnumerable<ISymbol> Namespace(INamespaceSymbol space) => space.GetTypeMembers().SelectMany(Type)
        .Concat(space.GetNamespaceMembers().SelectMany(Namespace));

    private static IEnumerable<ISymbol> Type(INamedTypeSymbol type)
    {
        if (!Exported(type))
            yield break;
        yield return type;
        foreach (var member in type.GetMembers())
        {
            if (member is INamedTypeSymbol nested)
            {
                foreach (var child in Type(nested))
                    yield return child;
            }
            else if (Exported(member) && member.GetDocumentationCommentId() is not null
                && member is not IMethodSymbol { MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise })
                yield return member;
        }
    }

    internal static bool Exported(ISymbol symbol) => symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal
        && (symbol.ContainingType is null || Exported(symbol.ContainingType));

    private static readonly SymbolDisplayFormat Signature = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeVariance | SymbolDisplayGenericsOptions.IncludeTypeConstraints,
        memberOptions: SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeAccessibility
            | SymbolDisplayMemberOptions.IncludeModifiers | SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeConstantValue | SymbolDisplayMemberOptions.IncludeRef,
        delegateStyle: SymbolDisplayDelegateStyle.NameAndSignature,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName | SymbolDisplayParameterOptions.IncludeDefaultValue
            | SymbolDisplayParameterOptions.IncludeParamsRefOut | SymbolDisplayParameterOptions.IncludeExtensionThis,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        kindOptions: SymbolDisplayKindOptions.IncludeTypeKeyword | SymbolDisplayKindOptions.IncludeMemberKeyword,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers | SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
    internal static string Display(ISymbol symbol) => symbol.ToDisplayString(Signature);
}
