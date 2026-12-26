using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using LithoSharp.Build;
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
    private readonly string backup;
    private readonly string pending;
    private readonly string pendingDeploy;
    private readonly string previousDeploy;
    private readonly FileStream lease;
    private readonly BuildState? previous;
    private Dictionary<string, FileStamp>? reusable;
    private bool verifyLinkedFiles;
    internal string MetadataPath => Path.ChangeExtension(manifest, ".meta.json");
    internal FileStamp[] Outputs { get; private set; } = [];

    internal AtomicPublisher(string root, string output, string state, string? deploy)
    {
        this.output = Normalize(output);
        this.state = Normalize(state);
        this.deploy = deploy is null ? null : Normalize(deploy);
        if (Contains(this.output, root) || Contains(this.state, root) || Contains(this.output, this.state) || Contains(this.state, this.output)
            || this.deploy is not null && (Contains(this.output, this.deploy) || Contains(this.state, this.deploy)
                || Contains(this.deploy, this.output) || Contains(this.deploy, this.state) || Directory.Exists(this.deploy)))
            throw new InvalidDataException("The output, project, state or deploy manifest paths overlap.");
        GeneratedSiteInspector.EnsureSafeAncestors(this.output);
        GeneratedSiteInspector.EnsureSafeAncestors(this.state);
        if (this.deploy is not null)
            GeneratedSiteInspector.EnsureSafeAncestors(this.deploy);
        var key = Hash(System.Text.Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? this.output.ToUpperInvariant() : this.output));
        Directory.CreateDirectory(this.state);
        manifest = Path.Combine(this.state, key + ".json");
        backup = manifest + ".previous";
        pending = manifest + ".pending";
        pendingDeploy = this.deploy + "." + Guid.NewGuid().ToString("N") + ".pending";
        previousDeploy = this.deploy + "." + Guid.NewGuid().ToString("N") + ".previous";
        var lockPath = Path.Combine(this.state, key + ".lock");
        GeneratedSiteInspector.EnsureSafeAncestors(lockPath);
        lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            GeneratedSiteInspector.EnsureSafeAncestors(manifest);
            previous = Recover(File.Exists(manifest) ? ReadState(manifest) : null);
            if (this.deploy is not null && File.Exists(this.deploy)
                && (previous is null || !File.ReadAllBytes(this.deploy).AsSpan().SequenceEqual(Deployment(previous.Files))))
                throw new IOException($"Refusing to replace unrelated deploy manifest '{this.deploy}'.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(SiteFiles.NormalizePathComparisonIdentity(path)));

    private static BuildState ReadState(string path)
    {
        var data = JsonSerializer.Deserialize(File.ReadAllBytes(path), SiteJson.Default.BuildState);
        if (data is not { Fingerprint: not null, Files: not null, Warnings: not null }
            || data.Files.Any(entry => entry is not { Path: not null, Sha256.Length: 64, Size: >= 0, ContentType: not null })
            || data.Files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != data.Files.Length)
            throw new InvalidDataException($"Invalid output manifest '{path}'.");
        return data;
    }

    private BuildState? Recover(BuildState? saved)
    {
        GeneratedSiteInspector.EnsureSafeAncestors(backup);
        GeneratedSiteInspector.EnsureSafeAncestors(pending);
        if (File.Exists(pending))
        {
            var candidate = ReadState(pending);
            if (Directory.Exists(output) && Matches(candidate))
            {
                File.Move(pending, manifest, true);
                saved = candidate;
            }
            else if (Directory.Exists(output) && Directory.Exists(backup))
                throw new IOException($"Interrupted publication. Preserve both '{output}' and '{backup}' for inspection.");
            else
                File.Delete(pending);
        }
        if (!Directory.Exists(backup))
            return saved;
        if (!Directory.Exists(output))
            MoveDirectory(backup, output);
        else
            MoveDirectory(backup, backup + "." + Guid.NewGuid().ToString("N"));
        return saved;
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
                if (!OperatingSystem.IsWindows() && item.Name.Contains('\\'))
                    throw new IOException($"Invalid backslash in '{item.FullName}'.");
                GeneratedSiteInspector.EnsureEntryType(item.FullName, item is DirectoryInfo);
                if (item is DirectoryInfo child)
                    pending.Push(child);
                else
                    yield return (FileInfo)item;
            }
        }
    }

    internal void Inspect(StageCacheIndex index, bool verifyHashes)
    {
        if (previous is null || index.Fingerprint != previous.Fingerprint || !Directory.Exists(output))
            return;
        var expected = previous.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var old = index.Outputs.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var verified = new Dictionary<string, FileStamp>(StringComparer.Ordinal);
        foreach (var file in Files(output))
        {
            var name = Path.GetRelativePath(output, file.FullName).Replace('\\', '/');
            if (!expected.TryGetValue(name, out var entry))
                throw new IOException($"Refusing to replace unmanaged output '{file.FullName}'. Choose an empty output directory.");
            if (entry.Size == file.Length && old.TryGetValue(name, out var stamp) && stamp.Sha256 == entry.Sha256
                && (!verifyHashes && stamp.Matches(file) || BuildInputFingerprint.FromFile(file.FullName) == entry.Sha256))
                verified.Add(name, stamp with { LastWriteUtcTicks = file.LastWriteTimeUtc.Ticks });
        }
        reusable = verified;
        verifyLinkedFiles = verifyHashes;
    }

    private readonly byte[] linkOnly = new byte[0];

    internal byte[]? Reuse(string name, string? hash = null) =>
        reusable?.GetValueOrDefault(name) is { } entry && (hash is null || entry.Sha256 == hash) ? linkOnly : null;

    internal BuildState? Check(string fingerprint)
    {
        if (previous is null || previous.Fingerprint != fingerprint || reusable?.Count != previous.Files.Length)
            return null;
        if (deploy is not null && !File.Exists(deploy))
        {
            PrepareDeploy(previous.Files);
            try
            {
                File.Move(pendingDeploy, deploy);
            }
            finally
            {
                File.Delete(pendingDeploy);
            }
        }
        return previous;
    }

    private bool Matches(BuildState saved)
    {
        var expected = saved.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var candidates = new List<(string Path, string Hash)>(expected.Count);
        foreach (var file in Files(output))
        {
            var name = Path.GetRelativePath(output, file.FullName).Replace('\\', '/');
            if (!expected.TryGetValue(name, out var entry) || file.Length != entry.Size)
                return false;
            candidates.Add((file.FullName, entry.Sha256));
        }
        if (candidates.Count != expected.Count)
            return false;
        return Parallel.ForEach(candidates, (file, loop) =>
        {
            if (BuildInputFingerprint.FromFile(file.Path) != file.Hash)
                loop.Stop();
        }).IsCompleted;
    }

    private void CheckOwnership(string directory, Dictionary<string, byte[]> replacing, HashSet<string> linked)
    {
        var expected = previous?.Files.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        foreach (var file in Files(directory))
        {
            var name = Path.GetRelativePath(directory, file.FullName).Replace('\\', '/');
            if (expected is null || !expected.TryGetValue(name, out var saved))
                throw new IOException($"Refusing to replace unmanaged output '{file.FullName}'. Choose an empty output directory.");
            if (linked.Contains(name))
                VerifyLink(name, file);
            if (!replacing.ContainsKey(name) && (file.Length != saved.Size || BuildInputFingerprint.FromFile(file.FullName) != saved.Sha256))
                throw new IOException($"Refusing to delete modified file '{name}'.");
        }
    }

    private void VerifyLink(string name, FileInfo file)
    {
        var stamp = reusable![name];
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 || !stamp.Matches(file)
            || verifyLinkedFiles && BuildInputFingerprint.FromFile(file.FullName) != stamp.Sha256)
            throw new IOException($"Linked output changed during publication: '{name}'.");
    }

    internal void Publish(string fingerprint, Dictionary<string, byte[]> artifacts, string[] warnings,
        Action validate, bool dryRun, CancellationToken token)
    {
        var staging = Path.Combine(state, "staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var temp = staging + ".json";
        var prepared = false;
        try
        {
            var paths = artifacts.Keys.Order(StringComparer.Ordinal).ToArray();
            var directories = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in paths)
            {
                token.ThrowIfCancellationRequested();
                RouteGraph.ValidatePath(name);
                var parent = Path.GetDirectoryName(name);
                if (!string.IsNullOrEmpty(parent) && directories.Add(parent))
                    Directory.CreateDirectory(Path.Combine(staging, parent));
            }
            var entries = new DeployFile[paths.Length];
            var links = new bool[paths.Length];
            var outputs = new FileStamp[paths.Length];
            Parallel.For(0, paths.Length, new ParallelOptions { CancellationToken = token }, i =>
            {
                var name = paths[i];
                var bytes = artifacts[name];
                var target = Path.Combine(staging, name);
                var previousFile = reusable?.GetValueOrDefault(name);
                var retained = ReferenceEquals(bytes, linkOnly);
                var hash = retained ? previousFile!.Sha256 : Hash(bytes);
                if (previousFile is not null && previousFile.Sha256 == hash)
                {
                    var source = Path.Combine(output, name);
                    if (LinkFile(source, target))
                    {
                        entries[i] = new(name, previousFile.Size, Mime(name), hash);
                        outputs[i] = previousFile;
                        links[i] = true;
                        return;
                    }
                    if (retained)
                    {
                        bytes = File.ReadAllBytes(source);
                        if (Hash(bytes) != hash)
                            throw new IOException($"Output changed during publication: '{name}'.");
                    }
                }
                using (var file = File.OpenHandle(target, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                    RandomAccess.Write(file, bytes, 0);
                entries[i] = new(name, bytes.Length, Mime(name), hash);
                outputs[i] = new(name, bytes.Length, File.GetLastWriteTimeUtc(target).Ticks, hash);
            });
            var linked = paths.Where((_, i) => links[i]).ToHashSet(StringComparer.Ordinal);
            Outputs = outputs;
            validate();
            token.ThrowIfCancellationRequested();
            if (dryRun)
                return;
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(
                new BuildState(fingerprint, entries, warnings), SiteJson.Default.BuildState));
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            GeneratedSiteInspector.EnsureSafeAncestors(output);
            if (Directory.Exists(output))
                CheckOwnership(output, artifacts, linked);
            if (deploy is not null)
            {
                PrepareDeploy(entries);
                prepared = true;
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, pending);
            try
            {
                Commit(artifacts, staging, linked, token);
            }
            catch
            {
                if (Directory.Exists(backup) && !Directory.Exists(output))
                    MoveDirectory(backup, output);
                if (!Directory.Exists(backup))
                    File.Delete(pending);
                throw;
            }
            if (Directory.Exists(backup))
                Directory.Delete(backup, true);
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
            if (prepared)
                File.Delete(pendingDeploy);
            File.Delete(temp);
        }
    }

    private static bool LinkFile(string source, string destination) => OperatingSystem.IsWindows()
        ? CreateHardLinkW(destination, source, IntPtr.Zero)
        : Link(source, destination) == 0;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string newName, string existingName, IntPtr securityAttributes);

    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link(string existingName, string newName);

    private static void MoveDirectory(string source, string destination, CancellationToken token = default)
    {
        for (var delay = 1; ; delay *= 2)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                Directory.Move(source, destination);
                return;
            }
            catch (IOException error) when (OperatingSystem.IsWindows() && (error.HResult & 0xffff) is 5 or 32
                && delay <= 128 && Directory.Exists(source) && !Path.Exists(destination))
            {
                token.WaitHandle.WaitOne(delay);
                GeneratedSiteInspector.EnsureSafeAncestors(source);
                GeneratedSiteInspector.EnsureSafeAncestors(destination);
            }
        }
    }

    private void Commit(Dictionary<string, byte[]> artifacts, string staging, HashSet<string> linked, CancellationToken token)
    {
        if (Directory.Exists(output))
        {
            MoveDirectory(output, backup, token);
            CheckOwnership(backup, artifacts, linked);
        }
        foreach (var name in linked)
        {
            token.ThrowIfCancellationRequested();
            var staged = new FileInfo(Path.Combine(staging, name));
            GeneratedSiteInspector.EnsureEntryType(staged.FullName, false);
            VerifyLink(name, staged);
        }
        MoveDirectory(staging, output, token);
        var emitted = false;
        var replaced = false;
        try
        {
            if (deploy is not null)
            {
                GeneratedSiteInspector.EnsureSafeAncestors(deploy);
                if (File.Exists(deploy))
                {
                    if (previous is null || !File.ReadAllBytes(deploy).AsSpan().SequenceEqual(Deployment(previous.Files)))
                        throw new IOException($"Deploy manifest changed during publication: '{deploy}'.");
                    if (File.Exists(previousDeploy))
                        throw new IOException($"Previous deploy manifest still exists at '{previousDeploy}'.");
                    File.Replace(pendingDeploy, deploy, previousDeploy);
                    replaced = true;
                }
                else
                    File.Move(pendingDeploy, deploy);
                emitted = true;
            }
            File.Move(pending, manifest, true);
        }
        catch
        {
            MoveDirectory(output, staging);
            if (replaced)
                File.Move(previousDeploy, deploy!, true);
            else if (emitted)
                File.Delete(deploy!);
            throw;
        }
        if (replaced)
            File.Delete(previousDeploy);
    }

    private static byte[] Deployment(DeployFile[] entries) =>
        JsonSerializer.SerializeToUtf8Bytes(entries, SiteJson.Default.DeployFileArray);

    private void PrepareDeploy(DeployFile[] entries)
    {
        var bytes = Deployment(entries);
        Directory.CreateDirectory(Path.GetDirectoryName(deploy!)!);
        using var stream = new FileStream(pendingDeploy, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            stream.Write(bytes);
            stream.Flush();
        }
        catch
        {
            stream.Dispose();
            File.Delete(pendingDeploy);
            throw;
        }
    }

    public void Dispose() => lease.Dispose();
}
