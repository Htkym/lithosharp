using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Diagnostics;

namespace LithoSharp.Content;

internal static partial class ContentPath
{
    public static async ValueTask<byte[]> ReadAllBytesAsync(
        string root,
        string fullPath,
        CancellationToken cancellationToken)
    {
        await using var stream = BuildInputFingerprint.OpenVerifiedContainedRead(
            root,
            fullPath,
            asynchronous: true);
        if (stream.Length > int.MaxValue)
        {
            throw new IOException($"Content file '{fullPath}' is too large.");
        }

        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    public static string Hash(byte[] bytes) =>
        $"sha256:{Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()}";

    private static bool TryGetRootAttributes(
        string fullRoot,
        ICollection<SiteDiagnostic> diagnostics,
        out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(fullRoot);
            return true;
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (IOException exception)
        {
            diagnostics.Add(ContentDiagnostic.Error(
                DiscoveryFailure,
                exception.Message,
                ".",
                1,
                1));
        }
        catch (UnauthorizedAccessException exception)
        {
            diagnostics.Add(ContentDiagnostic.Error(
                DiscoveryFailure,
                exception.Message,
                ".",
                1,
                1));
        }

        attributes = default;
        return false;
    }

    private static bool TryGetAttributes(
        string fullPath,
        string relativePath,
        ICollection<SiteDiagnostic> diagnostics,
        out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(fullPath);
            return true;
        }
        catch (IOException exception)
        {
            diagnostics.Add(ContentDiagnostic.Error(
                DiscoveryFailure,
                exception.Message,
                relativePath,
                1,
                1));
        }
        catch (UnauthorizedAccessException exception)
        {
            diagnostics.Add(ContentDiagnostic.Error(
                DiscoveryFailure,
                exception.Message,
                relativePath,
                1,
                1));
        }

        attributes = default;
        return false;
    }

    private static bool EnsureDirectoryIsSafe(
        string root,
        string fullPath,
        string relativePath,
        FileAttributes attributes,
        ICollection<SiteDiagnostic> diagnostics)
    {
        if ((attributes & FileAttributes.Directory) == 0)
        {
            diagnostics.Add(ContentDiagnostic.Error(
                UnsafePathDiagnosticId,
                $"Content directory '{relativePath}' is not a directory.",
                relativePath,
                1,
                1));
            return false;
        }

        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
        {
            diagnostics.Add(ContentDiagnostic.Error(
                UnsafePathDiagnosticId,
                $"Content directory '{relativePath}' is a reparse point, symbolic link, junction, or device.",
                relativePath,
                1,
                1));
            return false;
        }

        try
        {
            SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(
                root,
                fullPath);
        }
        catch (InvalidOperationException exception)
        {
            diagnostics.Add(ContentDiagnostic.Error(
                UnsafePathDiagnosticId,
                exception.Message,
                relativePath,
                1,
                1));
            return false;
        }
        catch (IOException exception)
        {
            diagnostics.Add(ContentDiagnostic.Error(
                DiscoveryFailure,
                exception.Message,
                relativePath,
                1,
                1));
            return false;
        }
        catch (UnauthorizedAccessException exception)
        {
            diagnostics.Add(ContentDiagnostic.Error(
                DiscoveryFailure,
                exception.Message,
                relativePath,
                1,
                1));
            return false;
        }

        return true;
    }

    private static string RelativeIdentity(string root, string fullPath)
    {
        var relativePath = Path.GetRelativePath(root, fullPath);
        if (Path.IsPathRooted(relativePath)
            || relativePath == ".."
            || relativePath.StartsWith(
                $"..{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal)
            || relativePath.StartsWith(
                $"..{Path.AltDirectorySeparatorChar}",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Discovered content path '{fullPath}' escapes input root '{root}'.");
        }

        return relativePath == "."
            ? "."
            : relativePath
                .Replace(Path.DirectorySeparatorChar, '/')
                .Replace(Path.AltDirectorySeparatorChar, '/')
                .Normalize(NormalizationForm.FormC);
    }
}
