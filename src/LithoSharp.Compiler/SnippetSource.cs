using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace LithoSharp.Compiler;

internal sealed record Snippet(string Path, int Line, int Column, string? Code, string? File, string? Region)
{
    internal FileStamp? Input { get; init; }
}

internal static class SnippetSource
{
    internal static Snippet Resolve(string root, Snippet source, CSharpParseOptions options, IEnumerable<string> selected)
    {
        if (source.File is not null)
            source = Include(root, selected, source);
        return source.Region is not null ? Region(source, options) : source;
    }

    private static Snippet Include(string root, IEnumerable<string> selected, Snippet source)
    {
        if (!string.IsNullOrWhiteSpace(source.Code))
            throw new InvalidDataException("A file include requires an empty fence.");
        if (!source.File!.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(source.File) || source.File.Contains(':'))
            throw new InvalidDataException("An include requires a relative .cs path.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(source.Path, root))!;
        var file = Path.GetFullPath(source.File, directory);
        var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if ((Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal))
            && !selected.Contains(file, comparer))
            throw new InvalidDataException("The include is outside the site and selected project sources.");
        for (var path = file; path is not null; path = Path.GetDirectoryName(path))
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("An include cannot traverse a symbolic link.");
        var ticks = File.GetLastWriteTimeUtc(file).Ticks;
        var bytes = File.ReadAllBytes(file);
        using var text = new StreamReader(new MemoryStream(bytes));
        return source with
        {
            Code = text.ReadToEnd(),
            Path = relative,
            Line = 1,
            Column = 1,
            Input = new(file, bytes.Length, ticks, Convert.ToHexStringLower(SHA256.HashData(bytes)))
        };
    }

    private static Snippet Region(Snippet source, CSharpParseOptions options)
    {
        var tree = CSharpSyntaxTree.ParseText(source.Code ?? "", options);
        var starts = tree.GetRoot().DescendantTrivia().Where(t => t.IsKind(SyntaxKind.RegionDirectiveTrivia))
            .Select(t => (RegionDirectiveTriviaSyntax)t.GetStructure()!)
            .Where(d => d.EndOfDirectiveToken.LeadingTrivia.ToFullString().Trim() == source.Region).ToArray();
        if (starts.Length != 1 || starts[0].GetRelatedDirectives().OfType<EndRegionDirectiveTriviaSyntax>().SingleOrDefault() is not { } end)
            throw new InvalidDataException($"Expected one complete region named '{source.Region}'.");
        var text = tree.GetText();
        var first = text.Lines.GetLineFromPosition(starts[0].SpanStart);
        var last = text.Lines.GetLineFromPosition(end.SpanStart);
        return source with
        {
            Code = text.ToString(TextSpan.FromBounds(first.EndIncludingLineBreak, last.Start)),
            Line = source.Line + first.LineNumber + 1,
            Column = 1
        };
    }
}
