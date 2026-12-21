using System.Threading;
using Microsoft.CodeAnalysis.Text;
using Syntamark;

namespace LithoSharp.Generators;

internal static class MarkdownSourceHostAdapter
{
    private static readonly MarkdownParseOptions Options = new(profileId: MarkdownProfile.Documentation, features: MarkdownFeatures.FrontMatter);

    internal static MarkdownFrontMatterScanResult ParseForCompiler(SourceText source, CancellationToken cancellationToken)
        => MarkdownParser.ScanFrontMatter(source.Length, index => source[index], Options, cancellationToken);
}
