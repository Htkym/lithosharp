using System.Text.Json;
using LithoSharp.Content;
using LithoSharp.Quality;

namespace LithoSharp.Tool;

internal static class DocumentCommand
{
    internal static IReadOnlyList<ContentFile> MarkdownFiles(string root, CancellationToken token)
    {
        GeneratedSiteInspector.EnsureSafeAncestors(root);
        var (files, diagnostics) = ContentPath.Discover(root, [".md"], token);
        if (diagnostics.Count != 0)
            throw new InvalidDataException(new SiteQualityReport(diagnostics).Format(SiteDiagnosticFormat.Text));
        return files;
    }

    internal static async Task SaveAsync<T>(string path, T value, CancellationToken token)
    {
        GeneratedSiteInspector.EnsureSafeAncestors(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                8192, FileOptions.Asynchronous))
                await JsonSerializer.SerializeAsync(stream, value, JsonSerializerOptions.Web, token);
            token.ThrowIfCancellationRequested();
            GeneratedSiteInspector.EnsureSafeAncestors(path);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
