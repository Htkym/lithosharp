using Syntamark.Compilation;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;

namespace LithoSharp.Content;

internal static partial class MarkdownCodeInclusion
{
    private static async ValueTask<IncludeTarget?> ReadTargetAsync(
        InclusionFence fence,
        string postDirectory,
        string inputRoot,
        SiteSourceLocation location,
        List<SiteDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        string fullPath;
        try
        {
            if (Path.IsPathRooted(fence.Source))
            {
                throw new InvalidOperationException($"Include source '{fence.Source}' must be relative.");
            }

            fullPath = Path.GetFullPath(Path.Combine(postDirectory, fence.Source));
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            diagnostics.Add(new SiteDiagnostic(
                MarkdownInclusionDiagnosticIds.MissingIncludeFile, SiteDiagnosticSeverity.Error, exception.Message, location));
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = await ContentPath.ReadAllBytesAsync(inputRoot, fullPath, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            diagnostics.Add(new SiteDiagnostic(
                ContentPath.UnsafePathDiagnosticId, SiteDiagnosticSeverity.Error, exception.Message, location));
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add(new SiteDiagnostic(
                MarkdownInclusionDiagnosticIds.MissingIncludeFile, SiteDiagnosticSeverity.Error, exception.Message, location));
            return null;
        }

        string content;
        try
        {
            content = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            diagnostics.Add(new SiteDiagnostic(
                MarkdownInclusionDiagnosticIds.MissingIncludeFile, SiteDiagnosticSeverity.Error,
                $"Include source '{fence.Source}' must be valid UTF-8.",
                location));
            return null;
        }

        var originalContent = content;
        var prefixLength = content.Length > 0 && content[0] == '\uFEFF' ? 1 : 0;
        if (prefixLength != 0)
        {
            content = content[1..];
        }

        string resolved;
        MdRawRange sourceSpan;
        if (fence.Region is null)
        {
            resolved = content;
            sourceSpan = new MdRawRange(0, content.Length);
        }
        else
        {
            try
            {
                sourceSpan = ExtractRegionSpan(content, fence.Region);
                resolved = content.Substring(sourceSpan.Start, sourceSpan.Length);
            }
            catch (InvalidOperationException exception)
            {
                diagnostics.Add(new SiteDiagnostic(
                    MarkdownInclusionDiagnosticIds.MissingIncludeRegion, SiteDiagnosticSeverity.Error, exception.Message, location));
                return null;
            }
        }

        var relativeTarget = Path.GetRelativePath(Path.GetFullPath(inputRoot), fullPath)
            .Replace(Path.DirectorySeparatorChar, '/')
            .Replace(Path.AltDirectorySeparatorChar, '/');
        _ = relativeTarget.Normalize(NormalizationForm.FormC);
        var rawHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return new IncludeTarget(resolved, relativeTarget, rawHash,
            new MdSourceSnapshot(relativeTarget, rawHash, originalContent),
            new MdRawRange(prefixLength + sourceSpan.Start, sourceSpan.Length));
    }

    internal static string ExtractRegion(string source, string? name)
    {
        var span = ExtractRegionSpan(source, name);
        return source.Substring(span.Start, span.Length);
    }

    private static MdRawRange ExtractRegionSpan(string source, string? name)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(name))
        {
            return new MdRawRange(0, source.Length);
        }
        var lines = source.Split('\n');
        var start = -1;
        var startOffset = 0;
        var offset = 0;
        var depth = 0;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].TrimEnd('\r');
            var opening = RegionOpen().Match(line);
            if (opening.Success)
            {
                if (start >= 0)
                {
                    depth++;
                }
                else if (string.Equals(opening.Groups[1].Value.Trim(), name, StringComparison.Ordinal))
                {
                    start = index + 1;
                    startOffset = offset + lines[index].Length + 1;
                    depth = 1;
                }
            }
            else if (start >= 0 && RegionClose().IsMatch(line) && --depth == 0)
            {
                return new MdRawRange(startOffset, Math.Max(0, offset - startOffset - 1));
            }
            offset += lines[index].Length + 1;
        }

        throw new InvalidOperationException($"Code region '{name}' is missing or unterminated.");
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    [GeneratedRegex("(?:^|\\s)source=\"([^\"]*)\"")]
    private static partial Regex SourceAttribute();

    [GeneratedRegex("(?:^|\\s)region=\"([^\"]*)\"")]
    private static partial Regex RegionAttribute();

    [GeneratedRegex("^\\s*#region(?:\\s+(.*))?\\s*$")]
    private static partial Regex RegionOpen();

    [GeneratedRegex("^\\s*#endregion\\b")]
    private static partial Regex RegionClose();
}
