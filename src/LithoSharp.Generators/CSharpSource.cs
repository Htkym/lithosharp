using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace LithoSharp.Internal;

internal static class CSharpSource
{
    private static readonly SymbolDisplayFormat NamespaceFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    private static readonly string GeneratedCode =
        $"[global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"LithoSharp.Generators\", \"{typeof(CSharpSource).Assembly.GetName().Version}\")]\n";
    private const string EditorBrowsable =
        "[global::System.ComponentModel.EditorBrowsableAttribute(global::System.ComponentModel.EditorBrowsableState.Never)]\n";

    internal static string GeneratedTypeAttributes(INamedTypeSymbol? owner = null)
    {
        if (owner is null)
            return GeneratedCode + EditorBrowsable;
        var existing = owner.GetAttributes().Where(attribute => attribute.ApplicationSyntaxReference is not { } reference
            || !StaticManifestFingerprint.OwnGenerated(reference.SyntaxTree)).Select(attribute => attribute.AttributeClass?.ToDisplayString()).ToArray();
        return (existing.Contains("System.CodeDom.Compiler.GeneratedCodeAttribute") ? "" : GeneratedCode)
            + (existing.Contains("System.ComponentModel.EditorBrowsableAttribute") ? "" : EditorBrowsable);
    }

    internal static string Identifier(string name) =>
        name is "args" or "closed" or "dynamic" or "nint" or "notnull" or "nuint" or "safe" or "union" or "value"
            || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None
            || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    internal static string Display(ISymbol symbol, SymbolDisplayFormat format) =>
        string.Concat(symbol.ToDisplayParts(format).Select(part => part.Kind == SymbolDisplayPartKind.Keyword
            ? part.ToString() : Identifier(part.ToString())));

    internal static string Namespace(INamespaceSymbol symbol) => Display(symbol, NamespaceFormat);

    internal static string FixedHtml(FixedHtmlPlanModel model, string fingerprint)
    {
        var source = model.Emit(fingerprint);
        var containingNamespace = model.Symbol.ContainingNamespace;
        if (containingNamespace.IsGlobalNamespace)
            return source;
        var original = containingNamespace.ToDisplayString();
        var escaped = Namespace(containingNamespace);
        return string.Equals(original, escaped, StringComparison.Ordinal) ? source
            : source.Replace("namespace " + original + " {\n", "namespace " + escaped + " {\n");
    }
}
