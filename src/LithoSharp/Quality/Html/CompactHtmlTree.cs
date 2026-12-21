using System.Text;

namespace LithoSharp.HtmlParsing;

internal enum HtmlTreeNodeKind { Document, Fragment, Element, Text, Comment, Doctype, ProcessingInstruction }

internal sealed record HtmlTreeNode(int Id, HtmlTreeNodeKind Kind, string? Name, string? Namespace,
    int? Parent, IReadOnlyList<int> Children, IReadOnlyList<HtmlTreeAttribute> Attributes,
    IReadOnlyList<HtmlText> TextChunks, HtmlSpan? Source, int? TemplateContent = null);

internal sealed record CompactHtmlTree(int Root, bool IsFragment, IReadOnlyList<HtmlTreeNode> Nodes,
    HtmlTokenizationStatus Status, HtmlDocumentMode DocumentMode,
    IReadOnlyList<HtmlTreeDiagnostic> Diagnostics, IReadOnlyList<HtmlTokenizationDiagnostic> TokenizerDiagnostics)
{
    public IEnumerable<HtmlTreeNode> Elements(int? root = null)
    {
        var pending = new Stack<int>(Nodes[root ?? Root].Children.Reverse());
        while (pending.Count > 0)
        {
            var node = Nodes[pending.Pop()];
            if (node.Kind == HtmlTreeNodeKind.Element)
                yield return node;
            for (var i = node.Children.Count - 1; i >= 0; i--)
                pending.Push(node.Children[i]);
        }
    }

    public string TextContent(int id)
    {
        var text = new StringBuilder();
        var pending = new Stack<int>();
        pending.Push(id);
        while (pending.Count > 0)
        {
            var node = Nodes[pending.Pop()];
            if (node.Kind == HtmlTreeNodeKind.Text)
                foreach (var chunk in node.TextChunks)
                    text.Append(chunk.Value);
            for (var i = node.Children.Count - 1; i >= 0; i--)
                pending.Push(node.Children[i]);
        }
        return text.ToString();
    }
}
