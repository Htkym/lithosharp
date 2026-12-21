using System.Security.Cryptography;
using System.Text.Json;
using LithoSharp.Quality;

namespace LithoSharp;

internal sealed record DeployFile(string Path, long Size, string ContentType, string Sha256);
internal sealed record BuildState(string Fingerprint, DeployFile[] Files, string[] Warnings);

internal sealed class AtomicPublisher : IDisposable
{
    private readonly string output;
    private readonly string state;
    private readonly string manifest;
    private readonly string? deploy;
    private readonly FileStream lease;
    private readonly BuildState? previous;

    internal AtomicPublisher(string root, string output, string state, string? deploy)
    {
        this.output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
        this.state = Path.TrimEndingDirectorySeparator(Path.GetFullPath(state));
        this.deploy = deploy is null ? null : Path.GetFullPath(deploy);
        if (Contains(this.output, root) || Contains(this.output, this.state) || Contains(this.state, this.output)
            || this.deploy is not null && (Contains(this.output, this.deploy) || Contains(this.state, this.deploy)))
            throw new InvalidDataException("The output, project, state or deploy manifest paths overlap.");
        GeneratedSiteInspector.EnsureSafeAncestors(this.output);
        GeneratedSiteInspector.EnsureSafeAncestors(this.state);
        if (this.deploy is not null)
            GeneratedSiteInspector.EnsureSafeAncestors(this.deploy);
        var key = Hash(System.Text.Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? this.output.ToUpperInvariant() : this.output));
        Directory.CreateDirectory(this.state);
        manifest = Path.Combine(this.state, key + ".json");
        var lockPath = Path.Combine(this.state, key + ".lock");
        GeneratedSiteInspector.EnsureSafeAncestors(lockPath);
        lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            GeneratedSiteInspector.EnsureSafeAncestors(manifest);
            if (File.Exists(manifest))
                previous = JsonSerializer.Deserialize(File.ReadAllBytes(manifest), SiteJson.Default.BuildState);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static bool Contains(string parent, string path)
    {
        var relative = Path.GetRelativePath(parent, path);
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal static string Mime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpeg" or ".jpg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".avif" => "image/avif",
        ".ico" => "image/x-icon",
        ".woff2" => "font/woff2",
        ".woff" => "font/woff",
        ".pdf" => "application/pdf",
        ".md" => "text/markdown; charset=utf-8",
        ".txt" => "text/plain; charset=utf-8",
        ".wasm" => "application/wasm",
        ".mp4" => "video/mp4",
        ".webmanifest" => "application/manifest+json",
        _ => "application/octet-stream"
    };

    internal static IEnumerable<FileInfo> Files(string root)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var dir))
        {
            foreach (var item in dir.EnumerateFileSystemInfos())
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Refusing to follow link '{item.FullName}'.");
                if (item is DirectoryInfo child)
                    pending.Push(child);
                else
                    yield return (FileInfo)item;
            }
        }
    }

    internal BuildState? Check(string? fingerprint)
    {
        if (!Directory.Exists(output))
            return null;
        var expected = previous?.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var current = previous is not null && previous.Fingerprint == fingerprint;
        var candidates = new List<(string Path, string Hash)>();
        foreach (var file in Files(output))
        {
            var name = Path.GetRelativePath(output, file.FullName).Replace('\\', '/');
            if (expected is null || !expected.TryGetValue(name, out var saved))
                throw new IOException($"Refusing to replace unmanaged output '{file.FullName}'. Choose an empty output directory.");
            if (current && file.Length == saved.Size)
                candidates.Add((file.FullName, saved.Sha256));
        }
        if (!current || candidates.Count != expected!.Count)
            return null;
        var valid = Parallel.ForEach(candidates, (file, loop) =>
        {
            if (Hash(File.ReadAllBytes(file.Path)) != file.Hash)
                loop.Stop();
        });
        if (!valid.IsCompleted)
            return null;
        WriteDeploy(previous!.Files);
        return previous;
    }

    internal void Publish(string fingerprint, Dictionary<string, byte[]> artifacts, string[] warnings,
        Action validate, bool dryRun, CancellationToken token)
    {
        var staging = Path.Combine(state, "staging-" + Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(state, "backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var temp = staging + ".json";
        try
        {
            var paths = artifacts.Keys.Order(StringComparer.Ordinal).ToArray();
            var entries = new DeployFile[paths.Length];
            Parallel.For(0, paths.Length, new ParallelOptions { CancellationToken = token }, i =>
            {
                var name = paths[i];
                var bytes = artifacts[name];
                RouteGraph.ValidatePath(name);
                var path = Path.Combine(staging, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(bytes);
                entries[i] = new(name, bytes.Length, Mime(name), Hash(bytes));
            });
            validate();
            token.ThrowIfCancellationRequested();
            if (dryRun)
                return;
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(
                new BuildState(fingerprint, entries, warnings), SiteJson.Default.BuildState));
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            GeneratedSiteInspector.EnsureSafeAncestors(output);
            if (Directory.Exists(output))
                Directory.Move(output, backup);
            try
            {
                Directory.Move(staging, output);
                try
                {
                    File.Move(temp, manifest, true);
                }
                catch
                {
                    Directory.Move(output, staging);
                    throw;
                }
            }
            catch
            {
                if (Directory.Exists(backup))
                    Directory.Move(backup, output);
                throw;
            }
            if (Directory.Exists(backup))
                Directory.Delete(backup, true);
            WriteDeploy(entries);
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
            File.Delete(temp);
        }
    }

    private void WriteDeploy(DeployFile[] entries)
    {
        if (deploy is null)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(deploy)!);
        var temp = deploy + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(entries, SiteJson.Default.DeployFileArray));
            File.Move(temp, deploy, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public void Dispose() => lease.Dispose();
}
