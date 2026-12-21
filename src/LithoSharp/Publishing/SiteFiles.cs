using System.Security.Cryptography;
using System.Text;
using LithoSharp.Build;

namespace LithoSharp;

internal static class SiteFiles
{
    private const int SearchIndexMaxLength = 12000;

    internal static string NormalizeForIndex(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        var previousWhitespace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousWhitespace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                previousWhitespace = true;
                continue;
            }

            builder.Append(ch);
            previousWhitespace = false;
        }

        var normalized = builder.ToString().TrimEnd();
        return normalized.Length > SearchIndexMaxLength ? normalized[..SearchIndexMaxLength] : normalized;
    }

    internal static string ComputeTextContentSha256(string contents) =>
        Convert.ToHexStringLower(SHA256.HashData(GetTextContentBytes(contents)));

    private static byte[] GetTextContentBytes(string contents) =>
        Encoding.UTF8.GetBytes(contents.ReplaceLineEndings("\n"));
    internal static string CreateTemporaryDirectory(string prefix)
    {
        var temporary = Directory.CreateTempSubdirectory(prefix);
        var segments = new Stack<string>();
        for (var directory = temporary; directory.Parent is not null; directory = directory.Parent)
            segments.Push(directory.Name);
        var physicalRoot = Path.GetPathRoot(temporary.FullName)!;
        while (segments.TryPop(out var segment))
        {
            var directory = new DirectoryInfo(Path.Combine(physicalRoot, segment));
            physicalRoot = directory.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? directory.FullName;
        }
        return physicalRoot;
    }

    private static string SafeCombine(string root, string relativePath)
    {
        relativePath = relativePath.Replace('/', Path.DirectorySeparatorChar);
        if (OperatingSystem.IsWindows()
            && root.StartsWith(@"\\?\", StringComparison.Ordinal)
            && (Path.IsPathRooted(relativePath)
                || relativePath.Split(Path.DirectorySeparatorChar).Any(static segment => segment is "." or "..")))
        {
            throw new InvalidOperationException($"Output path '{relativePath}' escapes output directory.");
        }

        var fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        var normalizedRoot = root.AsSpan().TrimEnd([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        if (!fullPath.AsSpan().StartsWith(normalizedRoot, PathComparison)
            || fullPath.Length <= normalizedRoot.Length
            || fullPath[normalizedRoot.Length] != Path.DirectorySeparatorChar)
        {
            throw new InvalidOperationException($"Output path '{relativePath}' escapes output directory.");
        }

        return fullPath;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    internal static void EnsureContainedPathHasNoNameSurrogateReparsePoints(
        string root,
        string path)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullPath = Path.GetFullPath(path);
        var relativePath = Path.GetRelativePath(fullRoot, fullPath);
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
                $"Path '{path}' escapes root '{fullRoot}'.");
        }

        EnsureNotNameSurrogateReparsePoint(fullRoot);
        var current = fullRoot;
        foreach (var segment in relativePath.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            EnsureNotNameSurrogateReparsePoint(current);
        }
    }

    private static void EnsureNotNameSurrogateReparsePoint(string path)
    {
        var attributes = GetAttributes(path);
        if (attributes is not null)
        {
            EnsureNotNameSurrogateReparsePoint(path, attributes.Value);
        }
    }

    private static void EnsureNotNameSurrogateReparsePoint(
        string path,
        FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) == 0)
        {
            return;
        }

        FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
            ? new DirectoryInfo(path)
            : new FileInfo(path);
        if (info.LinkTarget is not null)
        {
            throw new InvalidOperationException(
                $"Output path '{path}' contains a symbolic link or name-surrogate reparse point.");
        }
    }

    private static FileAttributes? GetAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }
    private static string NormalizeWindowsCacheNamespacePath(string path)
    {
        var separators = path.Replace('/', '\\');
        if (!string.Equals(path, separators, StringComparison.Ordinal)
            && (separators.StartsWith(@"\\?\", StringComparison.Ordinal)
                || separators.StartsWith(@"\\.\", StringComparison.Ordinal)
                || separators.StartsWith(@"\??\", StringComparison.Ordinal)))
            throw new ArgumentException("Slash-mixed Windows namespaces are unsupported at the cache boundary.");
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal)
            || path.StartsWith(@"\??\", StringComparison.Ordinal))
            throw new ArgumentException("Unsupported Windows namespace at the cache boundary.");
        if (!path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;

        string ordinary;
        if (path.Length >= 7 && char.IsAsciiLetter(path[4]) && path[5] == ':' && path[6] == '\\')
            ordinary = path[4..];
        else if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            ordinary = @"\\" + path[8..];
            if (ordinary[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 2)
                throw new ArgumentException("An extended UNC cache boundary needs a server and share.");
        }
        else
            throw new ArgumentException("Unsupported Windows namespace at the cache boundary.");

        var segments = ordinary[(ordinary.StartsWith(@"\\", StringComparison.Ordinal) ? 2 : 3)..]
            .TrimEnd('\\').Split('\\');
        if (ordinary.Contains('/') || segments.Any(segment => segment.Length == 0
            || segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ')
            || segment.IndexOfAny([':', '?', '*', '"', '<', '>', '|']) >= 0
            || IsWindowsCacheDeviceName(segment)))
            throw new ArgumentException("Ambiguous extended path semantics at the cache boundary.");
        return ordinary;
    }

    internal static string NormalizePathComparisonIdentity(string path) =>
        OperatingSystem.IsWindows() ? NormalizeWindowsCacheNamespacePath(path) : path;

    private static bool IsWindowsCacheDeviceName(string segment)
    {
        var name = segment.Split('.')[0].TrimEnd(' ');
        if (name.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || name.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || name.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || name.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || name.Equals("CONIN$", StringComparison.OrdinalIgnoreCase)
            || name.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase))
            return true;
        return name.Length == 4
            && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && (char.IsAsciiDigit(name[3]) || name[3] is '¹' or '²' or '³');
    }

    internal static async Task<string> ReadQualityTextAsync(string root, string path,
        IDictionary<string, LithoSharp.Build.CachedBuildArtifact> inspected, CancellationToken cancellationToken,
        bool strictUtf8 = false)
    {
        await using var source = LithoSharp.Build.BuildInputFingerprint.OpenVerifiedContainedRead(
            root, SafeCombine(root, path), asynchronous: true);
        using var buffer = new MemoryStream();
        await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        var observed = new CachedBuildArtifact(path, path, buffer.Length, Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length))));
        if (inspected.TryGetValue(path, out var previous))
        {
            if (previous.Length != observed.Length || previous.Sha256 != observed.Sha256)
                throw new IOException($"Quality-inspected output changed between validation stages: '{path}'.");
        }
        else
            inspected.Add(path, observed);
        if (strictUtf8)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
            if (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
                bytes = bytes[3..];
            return new System.Text.UTF8Encoding(false, true).GetString(bytes);
        }
        buffer.Position = 0;
        using var reader = new StreamReader(buffer, new System.Text.UTF8Encoding(false, true));
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static async Task VerifyQualityTextAsync(string root, LithoSharp.Build.CachedBuildArtifact artifact,
        CancellationToken cancellationToken)
    {
        if (!await VerifyCachedArtifactAsync(root, artifact, cancellationToken).ConfigureAwait(false))
            throw new IOException($"Quality-inspected output changed before publication: '{artifact.RelativePath}'.");
    }
    private static async Task<bool> VerifyCachedArtifactAsync(string root, CachedBuildArtifact artifact, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = BuildInputFingerprint.OpenVerifiedContainedRead(root, SafeCombine(root, artifact.RelativePath), asynchronous: true);
            return stream.Length == artifact.Length && Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)) == artifact.Sha256;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }
}
