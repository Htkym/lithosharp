using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace LithoSharp.Compiler;

internal static class Signature
{
    internal static string Render(ISymbol symbol)
    {
        var declaration = symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        if (declaration is VariableDeclaratorSyntax variable && declaration.Parent?.Parent is BaseFieldDeclarationSyntax field)
        {
            var item = symbol is IFieldSymbol { IsConst: true } ? variable : variable.WithInitializer(null);
            declaration = field.WithDeclaration(field.Declaration.WithVariables(SingletonSeparatedList(item)));
        }
        if (declaration is ConstructorDeclarationSyntax constructor)
            declaration = constructor.WithInitializer(null);

        var signature = declaration switch
        {
            TypeDeclarationSyntax type when symbol is INamedTypeSymbol => Header(type),
            EnumDeclarationSyntax enumeration => enumeration.WithMembers(default).WithOpenBraceToken(default).WithCloseBraceToken(default),
            BaseMethodDeclarationSyntax method => method.WithBody(null).WithExpressionBody(null).WithSemicolonToken(Token(SyntaxKind.SemicolonToken)),
            PropertyDeclarationSyntax property => property.WithInitializer(null).WithExpressionBody(null)
                .WithAccessorList(Accessors(property)).WithSemicolonToken(default),
            IndexerDeclarationSyntax indexer => indexer.WithExpressionBody(null).WithAccessorList(Accessors(indexer)).WithSemicolonToken(default),
            EventDeclarationSyntax @event => @event.WithAccessorList(Accessors(@event)),
            BaseFieldDeclarationSyntax or EnumMemberDeclarationSyntax or DelegateDeclarationSyntax => declaration,
            _ => null
        };
        var result = signature is null ? symbol.ToDisplayString(Fallback) : Format(signature);
        if (declaration is null && symbol is INamedTypeSymbol named)
        {
            var modifier = named.IsStatic ? "static " : named.TypeKind != TypeKind.Class ? "" :
                named.IsAbstract ? "abstract " : named.IsSealed ? "sealed " : "";
            result = "public " + modifier + result;
        }
        if (symbol.ContainingType is { IsExtension: true } extension
            && extension.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is ExtensionBlockDeclarationSyntax block)
            result = $"{Format(Header(block))}\n{{\n    {result.Replace("\n", "\n    ")}\n}}";
        return result;
    }

    private static TypeDeclarationSyntax Header(TypeDeclarationSyntax type)
    {
        if (type.BaseList is { } bases)
            type = type.WithBaseList(bases.ReplaceNodes(bases.Types.OfType<PrimaryConstructorBaseTypeSyntax>(),
                (baseType, _) => SimpleBaseType(baseType.Type)));
        return type.WithMembers(default).WithOpenBraceToken(default).WithCloseBraceToken(default).WithSemicolonToken(default);
    }

    private static AccessorListSyntax Accessors(BasePropertyDeclarationSyntax property)
    {
        var accessors = property.AccessorList?.Accessors ?? SingletonList(AccessorDeclaration(SyntaxKind.GetAccessorDeclaration));
        return AccessorList(List(accessors.Select(a => a.WithBody(null).WithExpressionBody(null).WithSemicolonToken(Token(SyntaxKind.SemicolonToken)))));
    }

    private static string Format(SyntaxNode node) => node.ReplaceTrivia(node.DescendantTrivia(), (_, _) => default)
        .NormalizeWhitespace(eol: "\n").ToFullString().Trim();

    private static readonly SymbolDisplayFormat Fallback = new(
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeTypeConstraints,
        kindOptions: SymbolDisplayKindOptions.IncludeTypeKeyword,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeType
            | SymbolDisplayMemberOptions.IncludeAccessibility | SymbolDisplayMemberOptions.IncludeModifiers | SymbolDisplayMemberOptions.IncludeConstantValue,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeParamsRefOut | SymbolDisplayParameterOptions.IncludeDefaultValue | SymbolDisplayParameterOptions.IncludeExtensionThis,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
}
