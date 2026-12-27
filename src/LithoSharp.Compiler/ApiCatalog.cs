using LithoSharp.Internal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace LithoSharp.Compiler;

internal static class ApiCatalog
{
    private sealed record Entry(Project Project, INamedTypeSymbol Owner, ISymbol Symbol)
    {
        internal string Id => Symbol.GetDocumentationCommentId()
            ?? throw new InvalidDataException($"No documentation ID for {Symbol}.");
        internal bool IsType => Symbol is INamedTypeSymbol;
        internal string TypeId => Owner.GetDocumentationCommentId()![2..];
        internal string Name => Symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } ? "#ctor" : Symbol.Name;
        internal string Group => IsType ? TypeId : $"{TypeId}.{Name}";
        internal string LocalName => IsType ? Owner.Name : $"{Owner.Name}.{Name}";
        internal string Title => IsType ? Owner.ToDisplayString() : $"{Owner.ToDisplayString()}.{(Name == "#ctor" ? Owner.Name : Name)}";
    }

    internal static IEnumerable<Page> Create(List<Project> projects)
    {
        var entries = projects.SelectMany(p => PublicTypes(p.ImportedNamespace ?? p.Compilation.Assembly.GlobalNamespace)
            .SelectMany(t => Members(p, t))).OrderBy(e => e.Id, StringComparer.Ordinal).ToArray();
        var symbols = new Dictionary<string, ISymbol>(StringComparer.Ordinal);
        foreach (var entry in entries)
            if (!symbols.TryAdd(entry.Id, entry.Symbol))
                throw new InvalidDataException($"Ambiguous public API symbol: {entry.Id}");

        var docs = new XmlComments(symbols);
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        var groups = entries.GroupBy(e => e.Group, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToArray();
        var shortNames = groups.ToLookup(g => Regex.Replace(g.Key, "`[0-9]+", ""), StringComparer.Ordinal);
        var localNames = groups.ToLookup(g => g.First().LocalName, StringComparer.Ordinal);
        var children = groups.Where(g => !g.First().IsType).ToLookup(g => g.First().TypeId, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var first = group.First();
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            Dictionary<string, string[]>? parameters = null;
            var body = new StringBuilder();
            Add(first.Group, "");
            Add(first.Title, "");
            var shortName = Regex.Replace(first.Group, "`[0-9]+", "");
            if (shortNames[shortName].Count() == 1)
                Add(shortName, "");
            if (!shortNames.Contains(first.LocalName) && localNames[first.LocalName].Count() == 1)
                Add(first.LocalName, "");
            foreach (var entry in group)
            {
                var symbol = entry.Symbol;
                var fragment = "signature-" + ApiProject.SymbolHash(entry.Id);
                Add(entry.Id, fragment);
                var arguments = symbol switch
                {
                    IMethodSymbol member => member.Parameters,
                    IPropertySymbol property => property.Parameters,
                    INamedTypeSymbol { DelegateInvokeMethod: { } invoke } => invoke.Parameters,
                    _ => default
                };
                if (!arguments.IsDefaultOrEmpty)
                    (parameters ??= new(StringComparer.Ordinal)).Add(fragment, arguments.Select(p => p.Name).ToArray());
                if (entry.Id.Contains('('))
                    Add(entry.Id[2..], fragment);
                if (symbol is IMethodSymbol method)
                {
                    Add(method.ToDisplayString(), fragment);
                    if (method.AssociatedExtensionImplementation?.OriginalDefinition.GetDocumentationCommentId() is { } implementation)
                        Add(implementation, fragment);
                }
                var heading = first.IsType ? "Declaration" : Code(symbol.ToDisplayString(Label));
                var signature = Signature.Render(symbol);
                var fence = Fence(signature);
                body.Append("## ").Append(heading).Append(" {#").Append(fragment).Append("}\n\n")
                    .Append(fence).Append("csharp\n").Append(signature).Append('\n').Append(fence).Append("\n\n");
                body.Append(docs.Render(entry.Project.Compilation, symbol));
                if (entry.Project.Git?.Link(symbol) is { } link)
                    body.Append(link).Append("\n\n");
            }

            var groupId = first.Id[..2] + first.Group;
            if (!names.ContainsKey(groupId))
                Add(groupId, "");

            if (first.IsType && children.Contains(first.TypeId))
            {
                body.Append("## Members {#members}\n\n");
                foreach (var child in children[first.TypeId])
                    body.Append("- [").Append(Code(child.First().Title)).Append("](./").Append(ApiProject.PageFileName(child.Key)).Append(")\n");
            }
            else if (!first.IsType)
            {
                body.Append('[').Append(Code(first.Owner.ToDisplayString())).Append("](./").Append(ApiProject.PageFileName(first.TypeId)).Append(")\n");
            }
            yield return new Page($"api/{ApiProject.PageFileName(group.Key)}", first.Title, body.ToString(), names, parameters);

            void Add(string alias, string target)
            {
                if (names.TryGetValue(alias, out var existing) && existing == target)
                    return;
                if (!aliases.Add(alias))
                    throw new InvalidDataException($"Ambiguous public API alias: {alias}");
                names.Add(alias, target);
            }
        }
    }

    private static readonly SymbolDisplayFormat Label = new(
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static IEnumerable<INamedTypeSymbol> PublicTypes(INamespaceOrTypeSymbol scope)
    {
        foreach (var member in scope.GetMembers())
        {
            if (member is INamedTypeSymbol { DeclaredAccessibility: Accessibility.Public, IsExtension: false, IsImplicitlyDeclared: false } type)
            {
                yield return type;
                foreach (var nested in PublicTypes(type))
                    yield return nested;
            }
            else if (member is INamespaceSymbol space)
                foreach (var child in PublicTypes(space))
                    yield return child;
        }
    }

    private static IEnumerable<Entry> Members(Project project, INamedTypeSymbol type)
    {
        yield return new(project, type, type);
        foreach (var member in type.GetMembers())
        {
            if (member is INamedTypeSymbol { IsExtension: true } extension)
            {
                foreach (var method in extension.GetMembers().Where(IsApi))
                    yield return new(project, type, method);
            }
            else if (IsApi(member))
                yield return new(project, type, member);
        }

        static bool IsApi(ISymbol symbol) => !symbol.IsImplicitlyDeclared && symbol.DeclaredAccessibility == Accessibility.Public
            && symbol is IFieldSymbol or IPropertySymbol or IEventSymbol or IMethodSymbol
            {
                MethodKind: MethodKind.Ordinary or MethodKind.Constructor or MethodKind.UserDefinedOperator or MethodKind.Conversion
            };
    }

    private static string Fence(string value) => new('`', Math.Max(3, LongestRun(value) + 1));

    private static int LongestRun(string value) =>
        Regex.Matches(value, "`+").Select(m => m.Length).DefaultIfEmpty().Max();

    internal static string Code(string value)
    {
        var delimiter = new string('`', LongestRun(value) + 1);
        return delimiter + value + delimiter;
    }
}
