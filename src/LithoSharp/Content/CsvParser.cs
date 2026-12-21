using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Diagnostics;

namespace LithoSharp.Content;

internal sealed record CsvRow(IReadOnlyList<string> Fields, int Line, int Column);

internal sealed class CsvParseResult(IReadOnlyList<CsvRow> rows, IReadOnlyList<SiteDiagnostic> diagnostics)
{
    public IReadOnlyList<CsvRow> Rows { get; } = rows;
    public IReadOnlyList<SiteDiagnostic> Diagnostics { get; } = diagnostics;
}

internal static class CsvParser
{
    public static CsvParseResult Parse(string text, string path)
    {
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        var rows = new List<CsvRow>();
        var diagnostics = new List<SiteDiagnostic>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var justClosedQuote = false;
        var line = 1;
        var column = 1;
        var rowLine = 1;
        var rowColumn = 1;

        for (var i = 0; i < text.Length; i++, column++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                    column++;
                    continue;
                }
                if (ch == '"')
                {
                    quoted = false;
                    justClosedQuote = true;
                    continue;
                }
                field.Append(ch);
                if (ch == '\n')
                {
                    line++;
                    column = 0;
                }
                continue;
            }

            if (justClosedQuote)
            {
                if (ch == ',')
                {
                    fields.Add(field.ToString());
                    field.Clear();
                    justClosedQuote = false;
                    continue;
                }
                if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                        i++;
                    fields.Add(field.ToString());
                    field.Clear();
                    justClosedQuote = false;
                    rows.Add(new CsvRow(fields.ToArray(), rowLine, rowColumn));
                    fields.Clear();
                    line++;
                    column = 0;
                    rowLine = line;
                    rowColumn = 1;
                    continue;
                }
                diagnostics.Add(ContentDiagnostic.Error(
                    "LSCCSV005", "CSV の closing quote の後に不正な文字があります。", path, line, column));
                justClosedQuote = false;
            }
            if (ch == '"' && field.Length == 0)
            {
                quoted = true;
                continue;
            }
            if (ch == '"')
            {
                diagnostics.Add(ContentDiagnostic.Error(
                    "LSCCSV005", "CSV の引用符の位置が不正です。", path, line, column));
                field.Append(ch);
                continue;
            }
            if (ch == ',')
            {
                fields.Add(field.ToString());
                field.Clear();
                continue;
            }
            if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                fields.Add(field.ToString());
                field.Clear();
                rows.Add(new CsvRow(fields.ToArray(), rowLine, rowColumn));
                fields.Clear();
                line++;
                column = 0;
                rowLine = line;
                rowColumn = 1;
                continue;
            }
            field.Append(ch);
        }

        if (quoted)
        {
            diagnostics.Add(ContentDiagnostic.Error("LSCCSV005", "CSV の引用符が閉じられていません。", path, line, column));
        }
        else if (field.Length > 0 || fields.Count > 0 || text.Length == 0)
        {
            fields.Add(field.ToString());
            rows.Add(new CsvRow(fields.ToArray(), rowLine, rowColumn));
        }

        return new CsvParseResult(rows, diagnostics);
    }
}
