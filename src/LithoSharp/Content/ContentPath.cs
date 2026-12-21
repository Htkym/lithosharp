using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Diagnostics;

namespace LithoSharp.Content;

internal static partial class ContentPath
{
    private const string NormalizedPathCollision = "LSC0007";
    internal const string UnsafePathDiagnosticId = "LSC0008";
    internal const string DiscoveryLimitDiagnosticId = "LSC0011";
    private const string DiscoveryFailure = "LSC0009";

    public static (IReadOnlyList<ContentFile> Files, IReadOnlyList<SiteDiagnostic> Diagnostics) Discover(
        string root,
        IReadOnlyCollection<string> extensions,
        CancellationToken cancellationToken)
        => Discover(root, extensions, cancellationToken, null);

    internal static (IReadOnlyList<ContentFile> Files, IReadOnlyList<SiteDiagnostic> Diagnostics) Discover(
        string root,
        ContentInputProfile profile,
        CancellationToken cancellationToken)
        => Discover(root, [".md"], cancellationToken, profile);

    internal static (IReadOnlyList<ContentFile> Files, IReadOnlyList<SiteDiagnostic> Diagnostics) Discover(
        string root,
        ContentInputProfile profile,
        CancellationToken cancellationToken,
        int maxFiles,
        int maxEntries,
        bool useOkfVersion03 = false)
        => Discover(root, [".md"], cancellationToken, profile, maxFiles, maxEntries, useOkfVersion03);

    private static (IReadOnlyList<ContentFile> Files, IReadOnlyList<SiteDiagnostic> Diagnostics) Discover(
        string root,
        IReadOnlyCollection<string> extensions,
        CancellationToken cancellationToken,
        ContentInputProfile? profile,
        int maxFiles = int.MaxValue,
        int maxEntries = int.MaxValue,
        bool useOkfVersion03 = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(extensions);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFiles, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
        if (extensions.Count == 0)
        {
            throw new ArgumentException("At least one extension is required.", nameof(extensions));
        }

        var configuredExtensions = extensions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (configuredExtensions.Any(static extension =>
                string.IsNullOrWhiteSpace(extension)
                || extension[0] != '.'))
        {
            throw new ArgumentException(
                "Configured extensions must start with '.'.",
                nameof(extensions));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var files = new List<ContentFile>();
        var diagnostics = new List<SiteDiagnostic>();
        if (!TryGetRootAttributes(fullRoot, diagnostics, out var rootAttributes))
        {
            return (files, diagnostics);
        }

        if (!EnsureDirectoryIsSafe(fullRoot, fullRoot, ".", rootAttributes, diagnostics))
        {
            return (files, diagnostics);
        }

        var pending = new Stack<string>();
        pending.Push(fullRoot);
        var visitedDirectories = new HashSet<string>(
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
        var visitedEntries = 0;
        var limitReached = false;

        while (pending.Count > 0 && !limitReached)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            var directoryIdentity = Path.GetFullPath(directory);
            if (!visitedDirectories.Add(directoryIdentity))
            {
                diagnostics.Add(ContentDiagnostic.Error(
                    UnsafePathDiagnosticId,
                    $"Directory '{RelativeIdentity(fullRoot, directory)}' was encountered more than once.",
                    RelativeIdentity(fullRoot, directory),
                    1,
                    1));
                continue;
            }

            var directoryRelativePath = RelativeIdentity(fullRoot, directory);
            if (!TryGetAttributes(directory, directoryRelativePath, diagnostics, out var directoryAttributes)
                || !EnsureDirectoryIsSafe(
                    fullRoot,
                    directory,
                    directoryRelativePath,
                    directoryAttributes,
                    diagnostics))
            {
                continue;
            }

            string[] entries;
            try
            {
                var remaining = maxEntries - visitedEntries;
                if (remaining == 0)
                {
                    Limit("MaxDiscoveryEntries", maxEntries, directoryRelativePath);
                    break;
                }
                entries = Directory.EnumerateFileSystemEntries(directory)
                    .Take(remaining == int.MaxValue ? int.MaxValue : remaining + 1).ToArray();
                if (entries.Length > remaining)
                {
                    Limit("MaxDiscoveryEntries", maxEntries, directoryRelativePath);
                    entries = entries[..remaining];
                }
                visitedEntries += entries.Length;
            }
            catch (IOException exception)
            {
                diagnostics.Add(ContentDiagnostic.Error(
                    DiscoveryFailure,
                    exception.Message,
                    directoryRelativePath,
                    1,
                    1));
                continue;
            }
            catch (UnauthorizedAccessException exception)
            {
                diagnostics.Add(ContentDiagnostic.Error(
                    DiscoveryFailure,
                    exception.Message,
                    directoryRelativePath,
                    1,
                    1));
                continue;
            }

            Array.Sort(entries, StringComparer.Ordinal);
            for (var index = entries.Length - 1; index >= 0; index--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fullPath = Path.GetFullPath(entries[index]);
                var relativePath = RelativeIdentity(fullRoot, fullPath);
                if (useOkfVersion03 && relativePath.Split('/').Any(static part => part.StartsWith('.')))
                {
                    continue;
                }
                if (!TryGetAttributes(fullPath, relativePath, diagnostics, out var attributes))
                {
                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (EnsureDirectoryIsSafe(
                        fullRoot,
                        fullPath,
                        relativePath,
                        attributes,
                        diagnostics))
                    {
                        pending.Push(fullPath);
                    }

                    continue;
                }

                ContentInputKind? kind;
                try
                {
                    kind = useOkfVersion03 && !relativePath.EndsWith(".md", StringComparison.Ordinal)
                        ? ContentInputKind.Auxiliary
                        : profile is null ? ContentInputKind.Markdown : ContentInputPolicy.Classify(relativePath, profile.Value);
                }
                catch (ArgumentException exception)
                {
                    diagnostics.Add(ContentDiagnostic.Error(UnsafePathDiagnosticId, exception.Message, relativePath, 1, 1));
                    continue;
                }
                if (kind is null || profile is null && !configuredExtensions.Contains(Path.GetExtension(fullPath)))
                {
                    continue;
                }

                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                {
                    diagnostics.Add(ContentDiagnostic.Error(
                        UnsafePathDiagnosticId,
                        $"Content file '{relativePath}' is a reparse point, symbolic link, or device.",
                        relativePath,
                        1,
                        1));
                    continue;
                }

                try
                {
                    if (files.Count == maxFiles)
                    {
                        Limit("MaxFiles", maxFiles, relativePath);
                        break;
                    }
                    using var stream = BuildInputFingerprint.OpenVerifiedContainedRead(
                        fullRoot, fullPath, share: FileShare.ReadWrite | FileShare.Delete);
                }
                catch (InvalidOperationException exception)
                {
                    diagnostics.Add(ContentDiagnostic.Error(
                        UnsafePathDiagnosticId,
                        exception.Message,
                        relativePath,
                        1,
                        1));
                    continue;
                }
                catch (IOException exception)
                {
                    diagnostics.Add(ContentDiagnostic.Error(
                        DiscoveryFailure,
                        exception.Message,
                        relativePath,
                        1,
                        1));
                    continue;
                }
                catch (UnauthorizedAccessException exception)
                {
                    diagnostics.Add(ContentDiagnostic.Error(
                        DiscoveryFailure,
                        exception.Message,
                        relativePath,
                        1,
                        1));
                    continue;
                }

                files.Add(new ContentFile(fullPath, relativePath) { Kind = kind.Value });
            }
        }

        void Limit(string name, int value, string relativePath)
        {
            if (!limitReached)
                diagnostics.Add(ContentDiagnostic.Error(DiscoveryLimitDiagnosticId,
                    $"{name} ({value}) was exceeded during discovery; the input set is incomplete.", relativePath, 1, 1));
            limitReached = true;
        }

        var pathComparer = profile is null ? StringComparer.Ordinal : ContentInputPolicy.PathComparer;
        var collidedPaths = files
            .GroupBy(static file => file.RelativePath, pathComparer)
            .Where(static group => group.Skip(1).Any())
            .ToArray();
        foreach (var group in collidedPaths)
        {
            foreach (var file in group.OrderBy(static file => file.FullPath, StringComparer.Ordinal))
            {
                diagnostics.Add(ContentDiagnostic.Error(
                    NormalizedPathCollision,
                    $"Content path '{file.FullPath}' collides at normalized relative path '{group.Key}'.",
                    group.Key,
                    1,
                    1));
            }
        }

        var collisions = collidedPaths
            .Select(static group => group.Key)
            .ToHashSet(pathComparer);
        return (
            files
                .Where(file => !collisions.Contains(file.RelativePath))
                .OrderBy(static file => file.RelativePath, StringComparer.Ordinal)
                .ThenBy(static file => file.FullPath, StringComparer.Ordinal)
                .ToArray(),
            diagnostics);
    }
}
