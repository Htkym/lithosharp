using System.Text;
using LithoSharp.HtmlParsing;

namespace LithoSharp.Quality;

internal static partial class CssUrlScanner
{
    internal sealed class Budget(int remaining)
    {
        internal int Remaining = remaining;
        internal void Step()
        {
            if (Remaining-- <= 0)
                throw new BudgetExceededException();
        }
    }
    private sealed class BudgetExceededException : Exception { }
    internal sealed record Candidate(string Value, HtmlSpan Source, IReadOnlyList<HtmlTextSegment> Mapping);
    internal static IEnumerable<string> Read(string css, CancellationToken cancellationToken, bool includeImports = false)
        => ReadCore(css, cancellationToken, includeImports, null, null).Select(candidate => candidate.Value);

    internal static (IReadOnlyList<string> Values, HtmlFactsProjectionCoverage Coverage) Collect(
        string css, CancellationToken cancellationToken, bool includeImports = false)
    {
        var collected = CollectCandidates(css, cancellationToken, includeImports);
        return (Array.AsReadOnly(collected.Candidates.Select(candidate => candidate.Value).ToArray()), collected.Coverage);
    }

    internal static (IReadOnlyList<Candidate> Candidates, HtmlFactsProjectionCoverage Coverage) CollectCandidates(
        string css, CancellationToken cancellationToken, bool includeImports = false, Budget? budget = null)
    {
        var reasons = new List<HtmlFactsCoverageReason>();
        Candidate[] values;
        try
        {
            values = ReadCore(css, cancellationToken, includeImports, reasons, budget).ToArray();
        }
        catch (BudgetExceededException)
        {
            values = Array.Empty<Candidate>();
            reasons.Add(new("css_work_budget", null));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return (Array.AsReadOnly(values), new(HtmlFactsProjection.InlineCss,
            reasons.Count == 0 ? HtmlFactsCoverageStatus.Complete : HtmlFactsCoverageStatus.Partial, reasons));
    }

    private static IEnumerable<Candidate> ReadCore(string css, CancellationToken cancellationToken, bool includeImports,
        List<HtmlFactsCoverageReason>? reasons, Budget? budget)
    {
        var cursor = new Cursor(css, cancellationToken, budget);
        var blockDepth = 0;
        var functionDepth = 0;
        var bracketDepth = 0;
        var rule = RuleKind.None;
        var pendingImport = false;
        while (cursor.Index < css.Length)
        {
            cursor.Step();
            if (cursor.SkipComment())
                continue;
            if (IsWhitespace(css[cursor.Index]))
            {
                cursor.Index++;
                continue;
            }
            if (pendingImport && css[cursor.Index] is '@' or '#')
            {
                reasons?.Add(new("css_import_unresolved", null));
                pendingImport = false;
            }
            if (css[cursor.Index] is '\'' or '"')
            {
                StartQualifiedRule();
                cursor.ReadQuoted();
                continue;
            }
            if (css[cursor.Index] == '@')
            {
                var startsRule = TopLevel() && rule == RuleKind.None;
                cursor.Index++;
                var name = cursor.ReadName();
                if (startsRule)
                    rule = RuleKind.AtRule;
                if (includeImports && startsRule
                    && name.Equals("import", StringComparison.OrdinalIgnoreCase))
                {
                    do
                    {
                        cursor.SkipWhitespace();
                    } while (cursor.SkipComment());
                    if (cursor.Index < css.Length && css[cursor.Index] is '\'' or '"')
                    {
                        var value = cursor.ReadQuoted();
                        if (value is not null)
                            yield return value;
                        else
                            reasons?.Add(new("css_import_unresolved", null));
                    }
                    else
                        pendingImport = true;
                }
                continue;
            }
            if (css[cursor.Index] == '#')
            {
                StartQualifiedRule();
                cursor.Index++;
                cursor.ReadName();
                continue;
            }
            if (IsName(css[cursor.Index]) || cursor.ValidEscape())
            {
                StartQualifiedRule();
                var name = cursor.ReadName();
                if (pendingImport)
                {
                    if (!name.Equals("url", StringComparison.OrdinalIgnoreCase) || cursor.Index == css.Length || css[cursor.Index] != '(')
                        reasons?.Add(new("css_import_unresolved", null));
                    pendingImport = false;
                }
                if (name.Equals("url", StringComparison.OrdinalIgnoreCase) && cursor.Index < css.Length && css[cursor.Index] == '(')
                {
                    cursor.Index++;
                    var value = cursor.ReadUrl();
                    if (value is not null)
                        yield return value;
                    else
                        reasons?.Add(new("css_url_unresolved", null));
                }
                continue;
            }
            StartQualifiedRule();
            if (pendingImport)
            {
                reasons?.Add(new("css_import_unresolved", null));
                pendingImport = false;
            }
            switch (css[cursor.Index++])
            {
                case '{':
                    blockDepth++;
                    break;
                case '}':
                    if (blockDepth > 0 && --blockDepth == 0 && TopLevel())
                        rule = RuleKind.None;
                    break;
                case ';':
                    if (TopLevel() && rule == RuleKind.AtRule)
                        rule = RuleKind.None;
                    break;
                case '(':
                    functionDepth++;
                    break;
                case ')':
                    if (functionDepth > 0)
                        functionDepth--;
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    if (bracketDepth > 0)
                        bracketDepth--;
                    break;
            }
        }

        if (pendingImport)
            reasons?.Add(new("css_import_unresolved", null));

        bool TopLevel() => blockDepth == 0 && functionDepth == 0 && bracketDepth == 0;
        void StartQualifiedRule()
        {
            if (TopLevel() && rule == RuleKind.None)
                rule = RuleKind.QualifiedRule;
        }
    }

    private static bool IsHex(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
    private static bool IsName(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '\0' || c >= 0x80;
    private enum RuleKind { None, AtRule, QualifiedRule }
    private static bool IsNewline(char c) => c is '\r' or '\n' or '\f';
    private static bool IsWhitespace(char c) => c is ' ' or '\t' || IsNewline(c);
    private static bool IsNonPrintable(char c) => c is >= '\u0001' and <= '\u0008' or '\u000B'
        or >= '\u000E' and <= '\u001F' or '\u007F';
}
