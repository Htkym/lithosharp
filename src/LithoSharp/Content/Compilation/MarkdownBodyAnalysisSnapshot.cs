using Syntamark;

namespace LithoSharp.Content.Compilation;

/// <summary>An immutable parser result tied to one exact Markdown body and analysis request.</summary>
internal sealed class MarkdownBodyAnalysisSnapshot
{
    internal MarkdownBodyAnalysisSnapshot(MarkdownAnalysisResult analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        Analysis = analysis;
    }

    internal MarkdownAnalysisResult Analysis { get; }
}
