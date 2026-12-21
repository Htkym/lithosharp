using System.Collections.ObjectModel;
using System.Text;
using LithoSharp.Content;
using LithoSharp.Routing;
using Syntamark;

namespace LithoSharp.Inspection;

internal sealed class DocumentReferenceTextEdit
{
    internal DocumentReferenceTextEdit(DocumentReferenceDocument document, SourceSpan span, string replacement)
    {
        SourcePath = document.SourcePath;
        Version = document.Version;
        Start = span.Start;
        Length = span.Length;
        ExpectedText = document.Text.Substring(span.Start, span.Length);
        Replacement = replacement;
    }
    public string SourcePath { get; }
    public long Version { get; }
    public int Start { get; }
    public int Length { get; }
    public string ExpectedText { get; }
    public string Replacement { get; }
}

internal sealed class DocumentReferenceMove
{
    internal DocumentReferenceMove(string sourcePath, string destinationPath) => (SourcePath, DestinationPath) = (sourcePath, destinationPath);
    public string SourcePath { get; }
    public string DestinationPath { get; }
}

internal sealed class DocumentReferenceEditPlan
{
    private readonly IReadOnlyList<DocumentReferenceDocument> inputs;
    internal DocumentReferenceEditPlan(IEnumerable<DocumentReferenceDocument> inputs, IEnumerable<DocumentReferenceTextEdit> edits,
        IEnumerable<DocumentReferenceMove> moves, IEnumerable<string> manualScopes, bool blocked = false)
    {
        this.inputs = Array.AsReadOnly(inputs.ToArray());
        var values = edits.DistinctBy(static edit => (edit.SourcePath, edit.Start, edit.Length, edit.ExpectedText, edit.Replacement))
            .OrderBy(static edit => edit.SourcePath, StringComparer.Ordinal).ThenBy(static edit => edit.Start).ToArray();
        var reasons = manualScopes.Distinct(StringComparer.Ordinal).ToList();
        foreach (var group in values.GroupBy(edit => DocumentReferenceSnapshot.PathKey(edit.SourcePath), StringComparer.OrdinalIgnoreCase))
        {
            var previousEnd = -1;
            var previousStart = -1;
            foreach (var edit in group)
            {
                if (edit.Start < previousEnd || edit.Start == previousStart)
                {
                    blocked = true;
                    reasons.Add("Conflicting source replacements require manual review: " + edit.SourcePath);
                }
                previousStart = edit.Start;
                previousEnd = edit.Start + edit.Length;
            }
        }
        Edits = Array.AsReadOnly(values);
        Moves = Array.AsReadOnly(moves.ToArray());
        ManualScopes = Array.AsReadOnly(reasons.ToArray());
        CanApply = !blocked && (Edits.Count != 0 || Moves.Count != 0);
    }
    public IReadOnlyList<DocumentReferenceTextEdit> Edits { get; }
    public IReadOnlyList<DocumentReferenceMove> Moves { get; }
    public IReadOnlyList<string> ManualScopes { get; }
    public bool IsComplete => ManualScopes.Count == 0;
    public bool CanApply { get; }

    public bool TryApply(IEnumerable<DocumentReferenceDocument> currentDocuments, out IReadOnlyDictionary<string, string> changedDocuments)
    {
        ArgumentNullException.ThrowIfNull(currentDocuments);
        changedDocuments = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());
        if (!CanApply)
            return false;
        var current = currentDocuments.ToArray();
        if (current.Any(static document => document is null)
            || current.GroupBy(document => DocumentReferenceSnapshot.PathKey(document.SourcePath), StringComparer.OrdinalIgnoreCase).Any(static group => group.Count() > 1))
            return false;
        DocumentReferenceDocument? Find(string path) => current.FirstOrDefault(document =>
            StringComparer.OrdinalIgnoreCase.Equals(DocumentReferenceSnapshot.PathKey(document.SourcePath), DocumentReferenceSnapshot.PathKey(path)));
        foreach (var captured in inputs)
        {
            var actual = Find(captured.SourcePath);
            if (actual is null || actual.Version != captured.Version || actual.ProjectPath != captured.ProjectPath || actual.IsDynamic != captured.IsDynamic
                || !string.Equals(actual.Text, captured.Text, StringComparison.Ordinal))
                return false;
        }
        foreach (var edit in Edits)
        {
            var actual = Find(edit.SourcePath);
            if (actual is null || actual.Version != edit.Version || edit.Start + edit.Length > actual.Text.Length
                || !actual.Text.AsSpan(edit.Start, edit.Length).SequenceEqual(edit.ExpectedText))
                return false;
        }
        foreach (var move in Moves)
            if (Find(move.SourcePath) is null || Find(move.DestinationPath) is not null)
                return false;
        var changed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Edits.GroupBy(static edit => edit.SourcePath, StringComparer.OrdinalIgnoreCase))
        {
            var builder = new StringBuilder(Find(group.Key)!.Text);
            foreach (var edit in group.OrderByDescending(static edit => edit.Start))
                builder.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Replacement);
            changed.Add(group.Key, builder.ToString());
        }
        foreach (var move in Moves)
        {
            var text = changed.GetValueOrDefault(move.SourcePath) ?? Find(move.SourcePath)!.Text;
            changed.Remove(move.SourcePath);
            changed.Add(move.DestinationPath, text);
        }
        changedDocuments = new ReadOnlyDictionary<string, string>(changed);
        return true;
    }
}
