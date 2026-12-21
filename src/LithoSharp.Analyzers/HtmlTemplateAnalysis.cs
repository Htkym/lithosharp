using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace LithoSharp.Analyzers;

// Symbolic HTML: consume literal characters and typed holes separately. Never substitute holes
// into a document parser, or execute ToString/ToHtmlString to discover their contents.
internal sealed class HtmlTemplateAnalysis
{
    private static DiagnosticDescriptor Rule(string id, string title, string message, DiagnosticSeverity severity) =>
        new(id, title, message, "LithoSharp", severity, isEnabledByDefault: true,
            helpLinkUri: "https://github.com/Htkym/lithosharp/blob/main/src/LithoSharp.Analyzers/README.md#" + id.ToLowerInvariant(),
            customTags: id == "LSA1101" ? Array.Empty<string>() : new[] { WellKnownDiagnosticTags.CompilationEnd });
    private static readonly DiagnosticDescriptor Raw = Rule("LSA1101", "Unverified raw HTML",
        "Raw HTML contents cannot be statically verified ({0})", DiagnosticSeverity.Info);
    private static readonly DiagnosticDescriptor Fragment = Rule("LSA1102", "HTML fragment in a quoted attribute",
        "An HTML fragment is interpolated into a quoted attribute value", DiagnosticSeverity.Error);
    private static readonly DiagnosticDescriptor Position = Rule("LSA1103", "Interpolation in a forbidden HTML position",
        "Interpolation is in the {0} HTML position", DiagnosticSeverity.Error);
    private static readonly DiagnosticDescriptor Encoding = Rule("LSA1104", "HTML encoding in a script or style context",
        "HTML encoding does not establish safety in the {0} context", DiagnosticSeverity.Warning);
    internal static ImmutableArray<DiagnosticDescriptor> Rules => ImmutableArray.Create(Raw, Fragment, Position, Encoding, HtmlLiteralAnalysis.Rule);
    internal const int MaxTemplateLength = 65536;
    internal const int MaxHoles = 256;
    private readonly IMethodSymbol raw;
    private readonly IMethodSymbol encode;
    private readonly INamedTypeSymbol? node;
    private readonly INamedTypeSymbol attribute;
    private readonly Dictionary<SyntaxTree, int> treeOrder;
    private readonly ConcurrentDictionary<ContextKey, ConcurrentDictionary<(SyntaxTree Tree, TextSpan Span), Location>> proven = new();
    private sealed record ContextKey(SyntaxTree Tree, TextSpan Span, string Id, string Context);

    private HtmlTemplateAnalysis(Compilation compilation, IMethodSymbol raw, IMethodSymbol encode, INamedTypeSymbol? node, INamedTypeSymbol attribute)
    {
        this.raw = raw;
        this.encode = encode;
        this.node = node;
        this.attribute = attribute;
        treeOrder = compilation.SyntaxTrees.Select((tree, index) => (tree, index)).ToDictionary(p => p.tree, p => p.index);
    }

    internal static HtmlTemplateAnalysis? Create(Compilation compilation)
    {
        INamedTypeSymbol? Core(string name)
        {
            var type = compilation.GetTypeByMetadataName("LithoSharp." + name);
            return type?.ContainingAssembly.Identity.Name == "LithoSharp" && type.DeclaredAccessibility == Accessibility.Public
                && !type.Locations.Any(l => l.IsInSource) ? type : null;
        }
        var html = Core("Html");
        var content = Core("IHtmlContent");
        var attribute = Core("HtmlAttributeValue");
        if (html is null || content is null || attribute is null)
            return null;
        IMethodSymbol? Method(string name) => html.GetMembers(name).OfType<IMethodSymbol>().SingleOrDefault(m =>
            m.IsStatic && m.Arity == 0 && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 1
            && m.Parameters[0].RefKind == RefKind.None && m.Parameters[0].Type.SpecialType == SpecialType.System_String);
        var raw = Method("UnsafeRaw");
        var encode = Method("Encode");
        return raw is not null && encode?.ReturnType.SpecialType == SpecialType.System_String
            && SymbolEqualityComparer.Default.Equals(raw.ReturnType, content)
            ? new HtmlTemplateAnalysis(compilation, raw, encode, Core("HtmlNode"), attribute) : null;
    }

    internal void Analyze(OperationBlockAnalysisContext context, IOperation operation, Func<IOperation, StaticValue> evaluate, HtmlFlowUrlAnalysis urls)
    {
        if (operation is not IInvocationOperation call || !Same(call.TargetMethod, raw)
            || call.Arguments.Length != 1 || StaticValueFlow.HasBindingError(call))
            return;
        var argument = call.Arguments[0].Value;
        var value = evaluate(argument);
        void Report(DiagnosticDescriptor rule, Location location, string state, string reason, params object[] args) =>
            context.ReportDiagnostic(Diagnostic.Create(rule, location, ImmutableDictionary<string, string?>.Empty
                .Add("staticState", state).Add("reason", reason).Add("origin", "original-expression-utf16-span"), args));
        if (value.Values is null)
            Report(Raw, argument.Syntax.GetLocation(), value.Reason?.EndsWith("-budget", StringComparison.Ordinal) == true ? "Deferred" : "Unknown",
                value.Reason ?? "unverified-raw", value.Reason ?? "unverified-raw");
        HtmlLiteralAnalysis.Analyze(context, argument, value, urls);
        if (value.Template is null)
            return;
        HashSet<ContextKey>? common = null;
        foreach (var alternative in value.Template.Alternatives)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var cursor = new HtmlContextCursor();
            var violations = new HashSet<ContextKey>();
            foreach (var piece in alternative)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (piece.Literal is { } literal)
                {
                    cursor.Feed(literal);
                    continue;
                }
                if (piece.Deferred)
                {
                    cursor.Invalidate();
                    continue;
                }
                string? id = null;
                string detail = "";
                if (cursor.Known && cursor.ForbiddenPosition is { } position)
                {
                    id = Position.Id;
                    detail = position;
                }
                else if (cursor.Quoted && piece.Kind == HtmlHoleKind.Fragment)
                    id = Fragment.Id;
                else if (cursor.SpecialContext is { } special && piece.Kind == HtmlHoleKind.Encoded)
                {
                    id = Encoding.Id;
                    detail = special;
                }
                if (id is not null && piece.Origin?.SourceTree is { } tree)
                    violations.Add(new(tree, piece.Origin.SourceSpan, id, detail));
                if (piece.KnownText is { } known)
                    cursor.Feed(known);
                else if (piece.Kind != HtmlHoleKind.Encoded || !cursor.AcceptsEncoded)
                    cursor.Invalidate();
            }
            if (common is null)
                common = violations;
            else
                common.IntersectWith(violations);
            if (common.Count == 0)
                return;
        }
        if (common is null)
            return;
        foreach (var key in common)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var locations = proven.GetOrAdd(key, _ => new());
            var use = argument.Syntax.GetLocation();
            locations.TryAdd((use.SourceTree!, use.SourceSpan), use);
            lock (locations)
                foreach (var excess in Order(locations.Values).Skip(HtmlFlowUrlAnalysis.MaxRelatedLocations).ToArray())
                    locations.TryRemove((excess.SourceTree!, excess.SourceSpan), out _);
        }
    }

    private IOrderedEnumerable<Location> Order(IEnumerable<Location> locations) => locations
        .OrderBy(l => l.SourceTree!.FilePath, StringComparer.Ordinal).ThenBy(l => treeOrder[l.SourceTree!])
        .ThenBy(l => l.SourceSpan.Start).ThenBy(l => l.SourceSpan.Length);

    internal void Report(CompilationAnalysisContext context)
    {
        foreach (var item in proven.OrderBy(p => p.Key.Tree.FilePath, StringComparer.Ordinal).ThenBy(p => treeOrder[p.Key.Tree])
            .ThenBy(p => p.Key.Span.Start).ThenBy(p => p.Key.Span.Length).ThenBy(p => p.Key.Id, StringComparer.Ordinal)
            .ThenBy(p => p.Key.Context, StringComparer.Ordinal))
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var rule = item.Key.Id == Position.Id ? Position : item.Key.Id == Fragment.Id ? Fragment : Encoding;
            var reason = rule == Position ? "forbidden-position" : rule == Fragment ? "fragment-in-quoted-attribute" : "html-encoding-in-special-context";
            var properties = ImmutableDictionary<string, string?>.Empty.Add("staticState", "Known").Add("reason", reason)
                .Add("origin", "original-expression-utf16-span").Add("flowProof", "per-sink-all-shape-alternatives");
            context.ReportDiagnostic(Diagnostic.Create(rule, Location.Create(item.Key.Tree, item.Key.Span),
                Order(item.Value.Values).ToArray(), properties, item.Key.Context));
        }
    }

    private static bool Same(IMethodSymbol method, IMethodSymbol expected) => SymbolEqualityComparer.Default.Equals(method.OriginalDefinition, expected);
    internal HtmlHoleKind Classify(IOperation operation, Func<IOperation, StaticValue> snapshot,
        Func<ILocalSymbol, StaticValue> local, Func<CaptureId, StaticValue> capture)
    {
        if (StaticValueFlow.HasBindingError(operation))
            return HtmlHoleKind.Unknown;
        if (SymbolEqualityComparer.Default.Equals(operation.Type, attribute))
            return HtmlHoleKind.Encoded;
        if (operation is ILocalReferenceOperation reference)
            return local(reference.Local).OutputKind;
        if (operation is IFlowCaptureReferenceOperation captured)
            return capture(captured.Id).OutputKind;
        if (operation is IFlowCaptureOperation flow)
            return snapshot(flow.Value).OutputKind;
        if (operation is ISimpleAssignmentOperation assignment && !assignment.IsRef)
            return snapshot(assignment.Value).OutputKind;
        if (operation is IConditionalOperation conditional && conditional.WhenFalse is not null)
        {
            var condition = snapshot(conditional.Condition).Values;
            if (condition is { Length: 1 } && condition[0] is bool known)
                return snapshot(known ? conditional.WhenTrue : conditional.WhenFalse).OutputKind;
            var left = snapshot(conditional.WhenTrue).OutputKind;
            return left == snapshot(conditional.WhenFalse).OutputKind ? left : HtmlHoleKind.Unknown;
        }
        if (operation is IConversionOperation conversion && conversion.OperatorMethod is null
            && (conversion.Conversion.IsIdentity || conversion.Conversion.IsReference))
            return snapshot(conversion.Operand).OutputKind;
        if (node is not null && operation is IObjectCreationOperation creation
            && SymbolEqualityComparer.Default.Equals(creation.Type, node) && KnownTag(creation.Arguments))
            return HtmlHoleKind.ElementNode;
        if (operation is IInvocationOperation call)
        {
            if (Same(call.TargetMethod, encode))
                return HtmlHoleKind.Encoded;
            if (Same(call.TargetMethod, raw))
                return HtmlHoleKind.RawObject;
            if (call.Arguments.Length == 0 && call.TargetMethod.Name == "ToHtmlString"
                && call.TargetMethod.ContainingType.ToDisplayString() == "LithoSharp.IHtmlContent"
                && call.TargetMethod.ContainingAssembly.Identity.Name == "LithoSharp"
                && call.Instance is not null && snapshot(call.Instance).OutputKind == HtmlHoleKind.RawObject)
                return HtmlHoleKind.Fragment;
            if (call.Arguments.Length == 0 && call.TargetMethod.Name is "ToHtmlString" or "ToString"
                && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, attribute))
                return HtmlHoleKind.Encoded;
            if (node is not null && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, node))
            {
                if (call.TargetMethod is { IsStatic: true, Name: "Text", Arity: 0, Parameters.Length: 1 }
                    && call.TargetMethod.Parameters[0].Type.SpecialType == SpecialType.System_String
                    && SymbolEqualityComparer.Default.Equals(call.Type, node)
                    && call.Arguments[0].Value.ConstantValue is not { HasValue: true, Value: null })
                    return HtmlHoleKind.TextNode;
                if (call.TargetMethod is { IsStatic: true, Name: "Element" } && KnownTag(call.Arguments))
                    return HtmlHoleKind.ElementNode;
                if (call.TargetMethod.Name == "ToHtml" && call.Instance is not null && call.Arguments.Length == 0)
                    return snapshot(call.Instance).OutputKind switch
                    {
                        HtmlHoleKind.TextNode => HtmlHoleKind.Encoded,
                        HtmlHoleKind.ElementNode => HtmlHoleKind.Fragment,
                        _ => HtmlHoleKind.Unknown
                    };
            }
        }
        return HtmlHoleKind.Unknown;
    }

    private static bool KnownTag(ImmutableArray<IArgumentOperation> arguments) =>
        arguments.Any(argument => argument.Parameter is { Ordinal: 0, Name: "tag" }
            && argument.Value.ConstantValue is { HasValue: true, Value: string { Length: > 0 } });
}
