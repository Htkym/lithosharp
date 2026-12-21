using System.Globalization;
using Syntamark;

namespace LithoSharp.Content.Compilation;

internal sealed class MarkdownFootnoteRenderPlan
{
    private readonly Dictionary<int, string> definitionIds = new();
    private readonly Dictionary<(int Number, int Occurrence), string> referenceIds = new();
    private readonly Dictionary<int, IReadOnlyList<MarkdownFootnoteReferenceNode>> referencesByNumber;

    private MarkdownFootnoteRenderPlan(IReadOnlyList<MarkdownFootnoteDefinitionNode> definitions,
        IReadOnlyList<MarkdownFootnoteReferenceNode> references, IReadOnlyList<string> headingIds)
    {
        Definitions = definitions;
        References = references;
        referencesByNumber = references.GroupBy(static reference => reference.Number!.Value)
            .ToDictionary(static group => group.Key, static group => (IReadOnlyList<MarkdownFootnoteReferenceNode>)group.ToArray());
        var used = headingIds.ToHashSet(StringComparer.Ordinal);
        foreach (var definition in definitions)
            definitionIds.Add(definition.Number!.Value, Allocate("fn-" + Number(definition.Number.Value)));
        foreach (var reference in references)
        {
            var key = (Number: reference.Number!.Value, reference.Occurrence);
            referenceIds.Add(key, Allocate("fnref-" + Number(key.Number)
                + (key.Occurrence == 1 ? string.Empty : "-" + Number(key.Occurrence))));
        }

        string Allocate(string candidate)
        {
            var value = candidate;
            for (var suffix = 2; !used.Add(value); suffix++)
                value = candidate + "-" + Number(suffix);
            return value;
        }
    }

    internal IReadOnlyList<MarkdownFootnoteDefinitionNode> Definitions { get; }
    internal IReadOnlyList<MarkdownFootnoteReferenceNode> References { get; }
    internal string? DefinitionId(int number) => definitionIds.GetValueOrDefault(number);
    internal string? ReferenceId(int number, int occurrence) => referenceIds.GetValueOrDefault((number, occurrence));
    internal IReadOnlyList<MarkdownFootnoteReferenceNode> ReferencesFor(int number) => referencesByNumber.GetValueOrDefault(number) ?? [];
    internal static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);

    internal static MarkdownFootnoteRenderPlan Create(IReadOnlyList<MarkdownBlock> blocks,
        IReadOnlyList<string> headingIds, CancellationToken cancellationToken = default)
    {
        var definitions = Walk(blocks, descendDefinitions: true)
            .OfType<MarkdownFootnoteDefinitionNode>().Where(static item => !item.IsDuplicate && item.Number.HasValue)
            .OrderBy(static item => item.Number).ToArray();
        var references = new List<MarkdownFootnoteReferenceNode>();
        Collect(blocks);
        foreach (var definition in definitions)
            Collect(definition.Children);
        references.Sort(static (left, right) => left.Span.Start.CompareTo(right.Span.Start));
        return new MarkdownFootnoteRenderPlan(definitions, references, headingIds);

        void Collect(IReadOnlyList<MarkdownBlock> group)
        {
            foreach (var block in Walk(group, descendDefinitions: false))
            {
                IEnumerable<IReadOnlyList<MarkdownInline>> inlines = block switch
                {
                    MarkdownParagraphNode paragraph => [paragraph.Inlines],
                    MarkdownHeadingNode heading => [heading.Inlines],
                    MarkdownTableNode table => table.Rows.SelectMany(static row => row),
                    _ => [],
                };
                foreach (var inlineGroup in inlines)
                {
                    ArgumentNullException.ThrowIfNull(inlineGroup, "inlines");
                    foreach (var (inline, exit) in MarkdownInline.Walk(inlineGroup, includeImageLabels: false, cancellationToken: cancellationToken))
                        if (!exit && inline is MarkdownFootnoteReferenceNode { Number: not null } reference)
                            references.Add(reference);
                }
            }
        }

        IEnumerable<MarkdownBlock> Walk(IReadOnlyList<MarkdownBlock> group, bool descendDefinitions)
        {
            var pending = new Stack<MarkdownBlock>(group.Reverse());
            while (pending.TryPop(out var block))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return block;
                var children = block switch
                {
                    MarkdownFootnoteDefinitionNode definition when descendDefinitions => definition.Children,
                    MarkdownQuoteNode quote => quote.Children,
                    MarkdownAdmonitionNode admonition => admonition.Children,
                    MarkdownDirectiveNode directive => directive.Children,
                    MarkdownListNode list => list.Items.SelectMany(static item => item.Children).ToArray(),
                    _ => null,
                };
                if (children is not null)
                    for (var index = children.Count - 1; index >= 0; index--)
                        pending.Push(children[index]);
            }
        }
    }
}
