using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace LithoSharp.Compiler;

internal sealed class XmlComments(Dictionary<string, ISymbol> symbols)
{
    private readonly Dictionary<string, Dictionary<string, XElement>> external = new(StringComparer.Ordinal);

    internal string Render(CSharpCompilation compilation, ISymbol symbol)
    {
        var root = Read(compilation, symbol, new(StringComparer.Ordinal));
        if (root is null)
            return "";
        var result = new StringBuilder();
        foreach (var item in root.Elements())
        {
            var label = item.Name.LocalName switch
            {
                "summary" or "remarks" or "example" => "",
                "param" or "typeparam" => ApiCatalog.Code((string?)item.Attribute("name") ?? "") + " — ",
                "returns" => "**Returns** ",
                "value" => "**Value** ",
                "exception" => "**Throws** " + ApiCatalog.Code(Reference(item)) + " ",
                _ => null
            };
            if (label is not null)
                result.Append(label).Append(Text(item).Trim()).Append("\n\n");
        }
        return result.ToString();
    }

    private XElement? Read(CSharpCompilation compilation, ISymbol symbol, HashSet<string> stack)
    {
        if (symbol.GetDocumentationCommentId() is not { } id || !stack.Add(id))
            return null;
        symbol = symbols.GetValueOrDefault(id, symbol);
        var xml = symbol.GetDocumentationCommentXml();
        XElement? root = null;
        if (!string.IsNullOrWhiteSpace(xml) && xml.TrimStart().StartsWith("<member", StringComparison.Ordinal))
            root = XElement.Parse(xml);
        else if (symbol.ContainingAssembly is { } assembly
            && compilation.GetMetadataReference(assembly) is PortableExecutableReference { FilePath: { } file })
            root = ExternalComment(file, id);

        if (root is not null)
        {
            foreach (var tag in root.Descendants("inheritdoc").ToArray())
            {
                var target = tag.Attribute("cref")?.Value is { } reference
                    ? symbols.GetValueOrDefault(reference) ?? DocumentationCommentId.GetFirstSymbolForDeclarationId(reference, compilation)
                    : InheritedSymbol(symbol);
                if (target is null || Read(compilation, target, stack) is not { } inherited)
                    continue;
                if (tag.Parent == root)
                    tag.ReplaceWith(inherited.Elements().Where(e => !root.Elements(e.Name).Any(sibling => SameItem(e, sibling))).ToArray());
                else if (tag.Parent is { } parent && inherited.Elements(parent.Name).FirstOrDefault(e => SameItem(e, parent)) is { } item)
                    tag.ReplaceWith(item.Nodes());
            }
        }
        stack.Remove(id);
        return root;
    }

    private XElement? ExternalComment(string dll, string id)
    {
        var path = Path.ChangeExtension(dll, ".xml");
        if (!external.TryGetValue(path, out var comments))
        {
            external[path] = comments = new(StringComparer.Ordinal);
            if (File.Exists(path))
            {
                using var file = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                foreach (var item in XDocument.Load(file).Descendants("member"))
                    if (item.Attribute("name") is { } name)
                        comments.TryAdd(name.Value, item);
            }
        }
        return comments.TryGetValue(id, out var found) ? new XElement(found) : null;
    }

    private static bool SameItem(XElement left, XElement right) =>
        (string?)left.Attribute("name") == (string?)right.Attribute("name") && (string?)left.Attribute("cref") == (string?)right.Attribute("cref");

    private static ISymbol? InheritedSymbol(ISymbol symbol)
    {
        if (symbol is INamedTypeSymbol type)
            return type.BaseType is { SpecialType: not SpecialType.System_Object } parent ? parent : type.Interfaces.FirstOrDefault();

        ISymbol? overridden = symbol switch
        {
            IMethodSymbol method => method.OverriddenMethod,
            IPropertySymbol property => property.OverriddenProperty,
            IEventSymbol @event => @event.OverriddenEvent,
            _ => null
        };
        if (overridden is not null)
            return overridden.OriginalDefinition;
        var owner = symbol.ContainingType;
        foreach (var contract in owner.AllInterfaces)
            foreach (var candidate in contract.GetMembers(symbol.Name))
                if (SymbolEqualityComparer.Default.Equals(owner.FindImplementationForInterfaceMember(candidate), symbol))
                    return candidate.OriginalDefinition;
        return null;
    }

    private static string Text(XElement item) => string.Concat(item.Nodes().Select(node => node switch
    {
        XText text => Regex.Replace(Regex.Replace(text.Value, @"\s+", " "), @"([\\`*_{}\[\]<>|~&]|^\s*[#+-](?=\s))", @"\$1"),
        XElement element => element.Name.LocalName switch
        {
            "see" or "seealso" => ApiCatalog.Code(Reference(element)),
            "paramref" or "typeparamref" => ApiCatalog.Code((string?)element.Attribute("name") ?? ""),
            "c" or "code" => ApiCatalog.Code(element.Value.Trim()),
            "para" => "\n\n" + Text(element).Trim() + "\n\n",
            "br" => "\n\n",
            _ => Text(element)
        },
        _ => ""
    }));

    private static string Reference(XElement element)
    {
        var value = (string?)element.Attribute("cref") ?? (string?)element.Attribute("langword") ?? element.Value;
        return value.Length > 2 && value[1] == ':' ? value[2..] : value;
    }
}
