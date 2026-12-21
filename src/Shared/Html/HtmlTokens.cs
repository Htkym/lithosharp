namespace LithoSharp.HtmlParsing;

internal readonly record struct HtmlSpan(int Start, int Length)
{
    public int End => Start + Length;
}

internal readonly record struct HtmlTextSegment(int ValueStart, int ValueLength, HtmlSpan Source);

internal sealed record HtmlText(string Value, HtmlSpan Source, IReadOnlyList<HtmlTextSegment> Segments);

internal sealed record HtmlAttribute(HtmlText Name, HtmlText Value);

internal enum HtmlTokenizationStatus { Complete, Partial, Failed }

internal sealed record HtmlTokenizationDiagnostic(string Code, HtmlSpan Source, int Line, int Column);

internal sealed record HtmlTokenizerLimits
{
    public int MaxInputChars { get; init; } = 4 * 1024 * 1024;
    public int MaxInputUtf8Bytes { get; init; } = 16 * 1024 * 1024;
    public int MaxTokens { get; init; } = 500_000;
    public int MaxAttributesPerTag { get; init; } = 256;
    public int MaxValueChars { get; init; } = 1024 * 1024;
    public int MaxDecodedChars { get; init; } = 8 * 1024 * 1024;
    public int MaxSourceSegments { get; init; } = 1_000_000;
    public int MaxDiagnostics { get; init; } = 1024;

    internal void Validate()
    {
        if (MaxInputChars < 1 || MaxInputUtf8Bytes < 1 || MaxTokens < 1 ||
            MaxAttributesPerTag < 1 || MaxValueChars < 1 ||
            MaxDecodedChars < 1 || MaxSourceSegments < 1 || MaxDiagnostics < 1)
            throw new ArgumentOutOfRangeException(nameof(HtmlTokenizerLimits), "Tokenizer limits must be positive.");
    }
}

internal static class HtmlNamespaces
{
    public const string Html = "http://www.w3.org/1999/xhtml";
    public const string Svg = "http://www.w3.org/2000/svg";
    public const string MathMl = "http://www.w3.org/1998/Math/MathML";
    public const string XLink = "http://www.w3.org/1999/xlink";
    public const string Xml = "http://www.w3.org/XML/1998/namespace";
    public const string Xmlns = "http://www.w3.org/2000/xmlns/";
}

internal enum HtmlDocumentMode { NoQuirks, LimitedQuirks, Quirks }
internal sealed record HtmlFragmentContext(string Name, string Namespace = HtmlNamespaces.Html,
    IReadOnlyList<HtmlAttribute>? Attributes = null, HtmlDocumentMode OwnerDocumentMode = HtmlDocumentMode.NoQuirks,
    bool HasExternalFormAncestor = false);
internal sealed record HtmlTreeOptions(bool Scripting = false, HtmlFragmentContext? Fragment = null);
internal sealed record HtmlTreeAttribute(string Name, string? Namespace, string? Prefix, HtmlText RawName, HtmlText Value);
internal sealed record HtmlTreeDiagnostic(string Code, HtmlSpan Source, bool IncompleteCoverage = false);

internal sealed record HtmlTreeLimits
{
    public int MaxNodes { get; init; } = 250_000;
    public int MaxDepth { get; init; } = 512;
    public int MaxAttributesPerElement { get; init; } = 256;
    public int MaxOperations { get; init; } = 4_000_000;
    public int MaxDiagnostics { get; init; } = 1024;
    public HtmlTokenizerLimits Tokenizer { get; init; } = new();

    internal void Validate()
    {
        if (MaxNodes < 1 || MaxDepth < 1 || MaxAttributesPerElement < 1 || MaxOperations < 1 || MaxDiagnostics < 1)
            throw new ArgumentOutOfRangeException(nameof(HtmlTreeLimits), "Tree limits must be positive.");
        if (Tokenizer is null)
            throw new ArgumentNullException(nameof(Tokenizer));
        Tokenizer.Validate();
    }
}
