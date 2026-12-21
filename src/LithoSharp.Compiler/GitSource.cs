using System.ComponentModel;
using Microsoft.CodeAnalysis;

namespace LithoSharp.Compiler;

internal sealed record GitSource(string Root, string Blob, HashSet<string> Files)
{
    internal static async Task<GitSource?> Find(string directory, string repositoryUrl, CancellationToken token)
    {
        try
        {
            var revision = await Project.Run("git", directory, ["rev-parse", "--show-toplevel", "HEAD"], token);
            if (revision.ExitCode != 0 || revision.Output.Trim().Split('\n', StringSplitOptions.TrimEntries) is not [var root, var commit])
                return null;
            var remote = await Project.Run("git", directory, ["config", "--get", "remote.origin.url"], token);
            var url = remote.ExitCode == 0 ? remote.Output.Trim() : repositoryUrl;
            if (url.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase))
                url = "https://github.com/" + url["git@github.com:".Length..];
            if (!Uri.TryCreate(url, UriKind.Absolute, out var repo) || repo.Host != "github.com"
                || repo.AbsolutePath.Trim('/').Split('/') is not [var owner, var name])
                return null;
            if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                name = name[..^4];
            if (!ValidSegment(owner) || !ValidSegment(name))
                return null;
            var tree = await Project.Run("git", root, ["ls-tree", "-r", "-z", "--name-only", commit], token);
            return tree.ExitCode != 0 ? null : new(root, $"https://github.com/{owner}/{name}/blob/{commit}/",
                tree.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal));
        }
        catch (Win32Exception)
        {
            return null;
        }

        static bool ValidSegment(string value) => value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    }

    internal string? Link(ISymbol symbol)
    {
        foreach (var location in symbol.Locations.Where(l => l.IsInSource))
        {
            var span = location.GetLineSpan();
            var relative = Path.GetRelativePath(Root, span.Path).Replace('\\', '/');
            if (!Files.Contains(relative))
                continue;
            var path = string.Join('/', relative.Split('/').Select(Uri.EscapeDataString));
            return $"[Source]({Blob}{path}#L{span.StartLinePosition.Line + 1})";
        }
        return null;
    }
}
