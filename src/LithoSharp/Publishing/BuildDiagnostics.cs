using System.Text.RegularExpressions;
using LithoSharp.Diagnostics;

namespace LithoSharp;

internal static partial class BuildDiagnostics
{
    internal static SiteDiagnostic[] Read(string text, SiteDiagnosticSeverity severity = SiteDiagnosticSeverity.Error)
    {
        var diagnostics = new List<SiteDiagnostic>();
        foreach (var line in text.EnumerateLines())
        {
            if (line.IsWhiteSpace())
                continue;
            var value = line.ToString();
            var match = Positioned().Match(value);
            if (match.Success && int.TryParse(match.Groups[2].Value, out var row) && int.TryParse(match.Groups[3].Value, out var column))
            {
                var level = match.Groups[4].Value switch
                {
                    "warning" => SiteDiagnosticSeverity.Warning,
                    "error" => SiteDiagnosticSeverity.Error,
                    _ => severity
                };
                diagnostics.Add(new SiteDiagnostic(match.Groups[5].Value, level, match.Groups[6].Value,
                    new SiteSourceLocation(match.Groups[1].Value, row, column)));
            }
            else
                diagnostics.Add(new SiteDiagnostic("LMD", severity, value));
        }
        return diagnostics.ToArray();
    }

    [GeneratedRegex(@"^(.+)\(([1-9][0-9]*),([1-9][0-9]*)\): (?:(error|warning) )?([A-Za-z]+[0-9]+):? (\S.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Positioned();
}
