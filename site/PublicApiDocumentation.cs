using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LithoSharp;
using Microsoft.CodeAnalysis;

internal static class PublicApiDocumentation
{
    private const string ExampleAssembly = "LithoSharp.Website";

    private static string JapaneseKind(ISymbol symbol) => symbol switch
    {
        INamedTypeSymbol { TypeKind: TypeKind.Interface } => "インターフェイス",
        INamedTypeSymbol { TypeKind: TypeKind.Struct } => "構造体",
        INamedTypeSymbol { TypeKind: TypeKind.Enum } => "列挙型",
        INamedTypeSymbol { TypeKind: TypeKind.Delegate } => "デリゲート",
        INamedTypeSymbol => "クラス",
        IMethodSymbol { MethodKind: MethodKind.Constructor } => "コンストラクター",
        IMethodSymbol => "メソッド",
        IPropertySymbol => "プロパティ",
        IEventSymbol => "イベント",
        IFieldSymbol => "フィールド",
        _ => "メンバー"
    };

    private sealed record Declaration(string Assembly, string Id, ISymbol Symbol, XElement? Xml)
    {
        internal string Family => Symbol is IMethodSymbol ? Id.Split('(')[0] : Id;
        internal string? Owner => Symbol.ContainingType?.GetDocumentationCommentId();
        internal string Label => Symbol is INamedTypeSymbol type
            ? type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)
            : Symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } ? Symbol.ContainingType!.Name + "()"
            : Symbol.ContainingType!.Name + "." + Symbol.Name;
    }

    internal static Dictionary<string, string> Register(string root, string output, string? material, List<GuideSource> pages,
        CancellationToken cancellationToken)
    {
        var snapshot = ApiMetadata.Read(output);
        var declarations = new List<Declaration>();
        foreach (var (assembly, symbols) in snapshot.Assemblies)
        {
            var comments = ReadXml(Path.Combine(output, assembly + ".xml"), assembly);
            foreach (var symbol in symbols)
            {
                var id = symbol.GetDocumentationCommentId()!;
                declarations.Add(new(assembly, id, symbol, comments.GetValueOrDefault(id)));
            }
        }
        var examples = ReadXml(Path.Combine(root, "api", "ja", "WebsiteExamples.xml"), ExampleAssembly);
        var exampleSymbols = declarations.Where(d => d.Assembly == ExampleAssembly).ToArray();
        if (!examples.Keys.ToHashSet().SetEquals(exampleSymbols.Select(d => d.Id)))
            throw new InvalidDataException("Example XML IDs must match the compiled example.");
        foreach (var item in exampleSymbols)
        {
            static IEnumerable<string?> Parts(XElement xml) => xml.Elements().Select(e => e.Name + "/" + (string?)e.Attribute("name"));
            if (item.Xml is null || !Parts(item.Xml).SequenceEqual(Parts(examples[item.Id])) ||
                examples[item.Id].Elements().Any(e => string.IsNullOrWhiteSpace(e.Value)))
                throw new InvalidDataException("Incomplete example translation for " + item.Id);
        }

        var groups = declarations.GroupBy(item => item.Family).Select(g => g.ToArray()).ToArray();
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        var coverage = new List<object>();
        Export("english-units.json", ApiXmlLocalization.ExportUnits(declarations
            .Where(item => item.Assembly != ExampleAssembly && item.Xml is not null).Select(item => item.Xml!)));
        var localization = new ApiXmlLocalization(Path.Combine(root, "api", "ja"));
        foreach (var locale in new[] { "en", "ja" })
        {
            var ja = locale == "ja";
            var rootRoute = $"api/{locale}/";
            var oldImages = rootRoute + "lithosharp.images/";
            var replacement = ja ? "画像処理は [コアの API](/api/ja/lithosharp/) に移りました。[画像のガイド](/ja/images/)をご覧ください。"
                : "Image processing moved to the [Core API](/api/en/lithosharp/). See the [image guide](/en/images/).";
            Page(oldImages, ja ? "画像処理の移行先" : "Image API migration", new(replacement));
            parents.Add(oldImages, rootRoute);
            string Catalog(string assembly) => assembly == ExampleAssembly ? rootRoute : rootRoute + assembly.ToLowerInvariant() + "/";
            var routes = groups.SelectMany(group => group.Select(item =>
                (item.Id, Url: Catalog(item.Assembly) + Slug(group[0].Id) + "/")))
                .ToDictionary(pair => pair.Id, pair => pair.Url, StringComparer.Ordinal);
            var children = groups.ToLookup(group => group[0].Owner);
            foreach (var (assembly, symbols) in snapshot.Assemblies)
            {
                var catalog = Catalog(assembly);
                if (catalog != rootRoute)
                    parents.Add(catalog, rootRoute);
                var label = catalog == rootRoute ? ja ? "API 一覧" : "API index"
                    : ja ? assembly + " の API" : assembly + " API";
                var index = new StringBuilder();
                if (catalog == rootRoute)
                {
                    index.AppendLine(ja ? "## ライブラリ" : "## Libraries").AppendLine();
                    foreach (var name in snapshot.Assemblies.Keys.Where(name => name != ExampleAssembly))
                        index.AppendLine($"- [{name}](/{Catalog(name)})");
                }
                index.AppendLine().AppendLine(catalog == rootRoute ? ja ? "## 実行例" : "## Working example" : ja ? "## 公開型" : "## Public types");
                ListMembers(index, children[null].Where(group => group[0].Assembly == assembly));
                Page(catalog, label, index);
                coverage.Add(new { assembly, locale, symbols = symbols.Select(s =>
                {
                    var id = s.GetDocumentationCommentId()!;
                    return new { id, route = routes[id], anchor = Anchor(id) };
                }).ToArray() });
            }
            foreach (var group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = group[0];
                var route = routes[item.Id];
                var parent = item.Owner is { } owner ? routes[owner] : Catalog(item.Assembly);
                parents.Add(route, parent);
                var markdown = new StringBuilder($"[{(item.Owner is null ? item.Assembly : item.Symbol.ContainingType.Name)}](/{parent})\n\n");
                foreach (var member in group)
                {
                    var label = group.Length > 1 ? $"`{member.Symbol.Name}({Parameters(member.Symbol)})`" : ja ? "宣言" : "Declaration";
                    markdown.AppendLine($"## {label} {{#{Anchor(member.Id)}}}").AppendLine();
                    markdown.AppendLine("```csharp").AppendLine(ApiMetadata.Display(member.Symbol)).AppendLine("```").AppendLine();
                    if (member.Xml is null)
                    {
                        markdown.AppendLine(ja ? "この宣言には XML の説明がありません。" : "The package has no XML comment for this declaration.");
                        continue;
                    }
                    var xml = ja && member.Assembly == ExampleAssembly ? examples[member.Id] : member.Xml;
                    foreach (var section in xml.Elements().Where(e => e.Name.LocalName != "inheritdoc"))
                    {
                        var localized = ja && member.Assembly != ExampleAssembly ? localization.Translate(section, item.Id) : section;
                        if (section.Attribute("name") is { } name)
                            markdown.Append("`").Append(name.Value).Append("` — ");
                        else if (section.Name.LocalName == "returns")
                            markdown.Append(ja ? "**戻り値** " : "**Returns** ");
                        markdown.AppendLine(Inline(localized, routes)).AppendLine();
                    }
                }
                if (children.Contains(item.Id))
                {
                    markdown.AppendLine(ja ? "## メンバー" : "## Members");
                    ListMembers(markdown, children[item.Id]);
                }
                Page(route, ja ? $"{item.Label} {JapaneseKind(item.Symbol)}" : item.Label, markdown);
            }

            void ListMembers(StringBuilder markdown, IEnumerable<Declaration[]> members)
            {
                markdown.AppendLine();
                foreach (var child in members.Select(group => group[0]).OrderBy(m => m.Label, StringComparer.Ordinal))
                    markdown.AppendLine($"- [`{child.Label}`](/{routes[child.Id]})");
            }
            void Page(string route, string title, StringBuilder markdown) => pages.Add(new(
                route + "index.md", markdown.ToString().ReplaceLineEndings("\n")) { Language = locale, Title = title, Route = route });
        }
        Export("public-symbols.json", new { schemaVersion = 2, source = "selected-package-metadata-and-xml", coverage });
        return parents;

        void Export(string name, object data)
        {
            if (material is null)
                return;
            Directory.CreateDirectory(material);
            File.WriteAllText(Path.Combine(material, name), JsonSerializer.Serialize(data));
        }
    }

    private static string Inline(XElement section, Dictionary<string, string> routes) => Regex.Replace(
        string.Concat(section.Nodes().Select(node => node switch
        {
            XText text => text.Value,
            XElement child when child.Attribute("cref") is { } reference =>
                routes.TryGetValue(reference.Value, out var target)
                    ? $"[`{reference.Value[2..]}`](/{target}#{Anchor(reference.Value)})"
                    : $"`{reference.Value}`",
            XElement child when child.Attribute("name") is { } name => $"`{name.Value}`",
            XElement child when child.Name.LocalName is "c" or "code" => $"`{child.Value}`",
            XElement child => Inline(child, routes),
            _ => ""
        })), @"\s+", " ").Trim();

    private static Dictionary<string, XElement> ReadXml(string path, string assembly)
    {
        var document = XDocument.Load(path);
        if (document.Root?.Element("assembly")?.Element("name")?.Value != assembly)
            throw new InvalidDataException("Compiler documentation assembly mismatch for " + assembly);
        return document.Descendants("member").ToDictionary(member => member.Attribute("name")!.Value, StringComparer.Ordinal);
    }

    private static string Parameters(ISymbol symbol) => symbol is IMethodSymbol method
        ? string.Join(", ", method.Parameters.Select(p => p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))) : "";
    private static string Anchor(string id) => "signature-" + Digest(id);
    private static string Slug(string id) => Regex.Replace(id.Split('(')[0], @"[^\p{L}\p{N}_.-]", "-") + "-" + Digest(id);
    private static string Digest(string id) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..12];
}
