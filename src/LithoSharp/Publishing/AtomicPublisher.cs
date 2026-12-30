using System.IO.Enumeration;
using System.Runtime.ExceptionServices;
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
    private readonly Dictionary<string, int>? inventory;
    private FileStamp?[]? reusable;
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
            if (previous is not null)
            {
                inventory = new(previous.Files.Length, StringComparer.Ordinal);
                for (var i = 0; i < previous.Files.Length; i++)
                    inventory.Add(previous.Files[i].Path, i);
            }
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

    internal static IEnumerable<FileInfo> Files(string root) =>
        Enumerate(root, static (ref FileSystemEntry item) =>
        {
            Validate(ref item);
            return (FileInfo)item.ToFileSystemInfo();
        });

    private static FileSystemEnumerable<T> Enumerate<T>(string root, FileSystemEnumerable<T>.FindTransform transform) =>
        new(root, transform, new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = 0
        })
        {
            ShouldRecursePredicate = static (ref FileSystemEntry item) =>
            {
                Validate(ref item);
                return true;
            },
            ShouldIncludePredicate = static (ref FileSystemEntry item) => !item.IsDirectory
        };

    private static (long Size, long Ticks)? Validate(ref FileSystemEntry item, bool captureStamp = false)
    {
        if ((!OperatingSystem.IsLinux() || !captureStamp) && (item.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Refusing to follow link '{item.ToFullPath()}'.");
        if (!OperatingSystem.IsWindows())
        {
            if (item.FileName.Contains('\\'))
                throw new IOException($"Invalid backslash in '{item.ToFullPath()}'.");
            return GeneratedSiteInspector.EnsureEntryType(item.ToFullPath(), item.IsDirectory, captureStamp);
        }
        return null;
    }

    private readonly record struct OutputFile(string Name, long Size, long Ticks);

    private static OutputFile OutputEntry(ref FileSystemEntry item)
    {
        var stamp = Validate(ref item, captureStamp: OperatingSystem.IsLinux());
        var folder = item.Directory[item.RootDirectory.Length..].TrimStart(Path.DirectorySeparatorChar);
        var name = folder.IsEmpty ? item.FileName.ToString() : string.Concat(folder, "/", item.FileName).Replace('\\', '/');
        return new(name, stamp?.Size ?? item.Length, stamp?.Ticks ?? item.LastWriteTimeUtc.UtcTicks);
    }

    private int OwnedIndex(string directory, string name) =>
        inventory is not null && inventory.TryGetValue(name, out var index) ? index
            : throw new IOException($"Refusing to replace unmanaged output '{Path.Combine(directory, name)}'. Choose an empty output directory.");

    private static void VisitFiles(string directory, bool parallel, Action<OutputFile> visit, CancellationToken token = default)
        => Visit(Enumerate(directory, OutputEntry), parallel, visit, token);

    private static void Visit<T>(IEnumerable<T> files, bool parallel, Action<T> visit, CancellationToken token)
    {
        if (!parallel)
        {
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                visit(file);
            }
            return;
        }
        try
        {
            Parallel.ForEach(files, new ParallelOptions { CancellationToken = token }, visit);
        }
        catch (AggregateException errors) when (errors.InnerExceptions.All(error => error is IOException or UnauthorizedAccessException))
        {
            ExceptionDispatchInfo.Throw(errors.InnerExceptions[0]);
        }
    }

    internal void Inspect(StageCacheIndex index, bool verifyHashes)
    {
        if (previous is null || index.Fingerprint != previous.Fingerprint || !Directory.Exists(output))
            return;
        var old = new FileStamp?[previous.Files.Length];
        foreach (var stamp in index.Outputs)
            if (inventory!.TryGetValue(stamp.Path, out var i))
                old[i] = stamp;
        var verified = new FileStamp?[old.Length];
        VisitFiles(output, verifyHashes, file =>
        {
            var i = OwnedIndex(output, file.Name);
            var entry = previous.Files[i];
            if (entry.Size == file.Size && old[i] is { } stamp && stamp.Size == file.Size && stamp.Sha256 == entry.Sha256
                && (!verifyHashes && stamp.LastWriteUtcTicks == file.Ticks
                    || BuildInputFingerprint.FromFile(Path.Combine(output, file.Name)) == entry.Sha256))
                verified[i] = stamp.LastWriteUtcTicks == file.Ticks ? stamp : stamp with { LastWriteUtcTicks = file.Ticks };
        });
        reusable = verified;
        verifyLinkedFiles = verifyHashes;
    }

    private readonly byte[] linkOnly = new byte[0];

    private FileStamp? Reusable(string name) =>
        reusable is not null && inventory!.TryGetValue(name, out var index) ? reusable[index] : null;

    internal byte[]? Reuse(string name, string? hash = null) =>
        Reusable(name) is { } entry && (hash is null || entry.Sha256 == hash) ? linkOnly : null;

    internal BuildState? Check(string fingerprint)
    {
        if (previous is null || previous.Fingerprint != fingerprint || reusable is null || Array.IndexOf(reusable, null) >= 0)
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
        foreach (var file in Enumerate(output, OutputEntry))
        {
            if (!expected.TryGetValue(file.Name, out var entry) || file.Size != entry.Size)
                return false;
            candidates.Add((Path.Combine(output, file.Name), entry.Sha256));
        }
        if (candidates.Count != expected.Count)
            return false;
        return Parallel.ForEach(candidates, (file, loop) =>
        {
            if (BuildInputFingerprint.FromFile(file.Path) != file.Hash)
                loop.Stop();
        }).IsCompleted;
    }

    private void CheckOwnership(string directory, Dictionary<string, byte[]> replacing, bool[] linked, CancellationToken token)
    {
        VisitFiles(directory, verifyLinkedFiles || replacing.Count < inventory?.Count, file =>
        {
            var i = OwnedIndex(directory, file.Name);
            var saved = previous!.Files[i];
            if (linked[i])
                VerifyLink(directory, file, reusable![i]!);
            else if (!replacing.ContainsKey(file.Name) && (file.Size != saved.Size
                || BuildInputFingerprint.FromFile(Path.Combine(directory, file.Name)) != saved.Sha256))
                throw new IOException($"Refusing to delete modified file '{file.Name}'.");
        }, token);
    }

    private void VerifyLink(string directory, OutputFile file, FileStamp stamp)
    {
        if (file.Size != stamp.Size || file.Ticks != stamp.LastWriteUtcTicks
            || verifyLinkedFiles && BuildInputFingerprint.FromFile(Path.Combine(directory, file.Name)) != stamp.Sha256)
            throw new IOException($"Linked output changed during publication: '{file.Name}'.");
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
            var linked = new bool[inventory?.Count ?? 0];
            var outputs = new FileStamp[paths.Length];
            Parallel.For(0, paths.Length, new ParallelOptions { CancellationToken = token }, i =>
            {
                var name = paths[i];
                var bytes = artifacts[name];
                var target = Path.Combine(staging, name);
                var previousFile = Reusable(name);
                var retained = ReferenceEquals(bytes, linkOnly);
                var hash = retained ? previousFile!.Sha256 : Hash(bytes);
                if (previousFile is not null && previousFile.Sha256 == hash)
                {
                    var source = Path.Combine(output, name);
                    if (LinkFile(source, target))
                    {
                        entries[i] = new(name, previousFile.Size, Mime(name), hash);
                        outputs[i] = previousFile;
                        linked[inventory![name]] = true;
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
                CheckOwnership(output, artifacts, linked, token);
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
            {
                if (OperatingSystem.IsWindows())
                    DeleteTree(new DirectoryInfo(backup), parallel: true);
                else
                    Directory.Delete(backup, true);
            }
        }
        finally
        {
            if (Directory.Exists(staging))
                DeleteTree(new DirectoryInfo(staging));
            if (prepared)
                File.Delete(pendingDeploy);
            File.Delete(temp);
        }
    }

    private static void DeleteTree(DirectoryInfo directory, bool parallel = false)
    {
        if ((directory.Attributes & FileAttributes.ReparsePoint) == 0)
        {
            GeneratedSiteInspector.EnsureSafeAncestors(directory.FullName);
            Visit(directory.EnumerateFileSystemInfos(), parallel, Delete, CancellationToken.None);
        }
        directory.Delete();

        static void Delete(FileSystemInfo item)
        {
            if (item is DirectoryInfo child)
                DeleteTree(child);
            else
                item.Delete();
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

    private void Commit(Dictionary<string, byte[]> artifacts, string staging, bool[] linked, CancellationToken token)
    {
        if (Directory.Exists(output))
        {
            MoveDirectory(output, backup, token);
            GeneratedSiteInspector.EnsureSafeAncestors(backup);
            CheckOwnership(backup, artifacts, linked, token);
        }
        GeneratedSiteInspector.EnsureSafeAncestors(staging);
        var remaining = artifacts.Count;
        VisitFiles(staging, linked.Contains(true), file =>
        {
            if (!artifacts.ContainsKey(file.Name))
                throw new IOException($"Unexpected staged output '{file.Name}'.");
            Interlocked.Decrement(ref remaining);
            if (inventory is not null && inventory.TryGetValue(file.Name, out var i) && linked[i])
            {
                if (OperatingSystem.IsWindows())
                {
                    var staged = new FileInfo(Path.Combine(staging, file.Name));
                    if (!staged.Exists || (staged.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException($"Linked output changed during publication: '{file.Name}'.");
                    file = new(file.Name, staged.Length, staged.LastWriteTimeUtc.Ticks);
                }
                VerifyLink(staging, file, reusable![i]!);
                linked[i] = false;
            }
        }, token);
        var missing = Array.IndexOf(linked, true);
        if (missing >= 0)
            throw new IOException($"Linked output changed during publication: '{previous!.Files[missing].Path}'.");
        if (remaining != 0)
            throw new IOException("The set of staged files changed during publication.");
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
