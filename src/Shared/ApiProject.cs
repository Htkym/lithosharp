using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LithoSharp.Internal;

internal sealed class ApiProject(string path)
{
    private readonly XDocument xml = Read(path);

    private static XDocument Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }

    internal string? Property(string name)
    {
        var properties = xml.Root?.Elements("PropertyGroup").SelectMany(g => g.Elements(name)).ToArray();
        if (properties is not [var property] || property.Attribute("Condition") is not null || property.Parent!.Attribute("Condition") is not null)
            return null;
        var value = property.Value.Trim();
        return value.Length == 0 || value.Contains('$') ? null : value;
    }

    internal string? Framework => (Property("TargetFramework") ?? Property("TargetFrameworks"))?
        .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

    internal string OutputAssembly(string configuration)
    {
        var root = Path.GetDirectoryName(path)!;
        var assembly = Property("AssemblyName") ?? Path.GetFileNameWithoutExtension(path);
        var directory = Path.GetFullPath(Property("OutputPath")?.Replace('\\', '/') ?? Path.Combine("bin", configuration), root);
        var filename = assembly + ".dll";
        if (Framework is { } framework && Property("AppendTargetFrameworkToOutputPath") is not "false")
            directory = Path.Combine(directory, framework);
        var target = Path.Combine(directory, filename);
        if (File.Exists(target))
            return target;
        if (Framework is null && Directory.Exists(directory))
        {
            var candidates = Directory.EnumerateDirectories(directory).Select(d => Path.Combine(d, filename)).Where(File.Exists).ToArray();
            if (candidates is [var candidate])
                return candidate;
        }
        throw new InvalidDataException($"--no-build requires an existing output assembly: {target}");
    }

    internal static string WithoutArity(string group) => Regex.Replace(group, "`[0-9]+", "");

    internal static string PageFileName(string key)
    {
        var slug = Regex.Replace(key.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return $"{slug[..Math.Min(80, slug.Length)]}-{SymbolHash(key)}.md";
    }

    internal static string SymbolHash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    internal static string Stamp(string root, string[] entries, bool noBuild, bool verifyHashes, HashSet<string>? missingLocks = null)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var visited = new HashSet<string>(comparer);
        var files = new HashSet<string>(comparer);
        var scanned = new HashSet<string>(comparer);
        var pending = new Stack<string>(Expand(root, entries));
        foreach (var entry in entries)
            files.Add(Path.GetFullPath(entry, root));
        while (pending.TryPop(out var file))
        {
            if (!visited.Add(file))
                continue;
            files.Add(file);
            var project = new ApiProject(file);
            var folder = new DirectoryInfo(Path.GetDirectoryName(file)!);
            if (noBuild)
            {
                var assembly = project.OutputAssembly("Release");
                foreach (var dll in Directory.EnumerateFiles(Path.GetDirectoryName(assembly)!, "*.dll"))
                {
                    files.Add(dll);
                    files.Add(Path.ChangeExtension(dll, ".xml"));
                }
                continue;
            }
            Scan(folder);
            foreach (var item in project.xml.Descendants())
            {
                var input = item.Name.LocalName switch
                {
                    "ProjectReference" or "Compile" or "Analyzer" or "AdditionalFiles" => (string?)item.Attribute("Include"),
                    "HintPath" => item.Value,
                    "Import" => (string?)item.Attribute("Project"),
                    _ => null
                };
                if (input is null)
                    continue;
                foreach (var name in input.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var source = name.Replace('\\', '/').Replace("$(MSBuildThisFileDirectory)", folder.FullName + "/", StringComparison.OrdinalIgnoreCase)
                        .Replace("$(MSBuildProjectDirectory)", folder.FullName, StringComparison.OrdinalIgnoreCase);
                    if (source.Contains('$'))
                        continue;
                    var wildcard = source.IndexOfAny(['*', '?']);
                    if (wildcard >= 0)
                    {
                        if (item.Name.LocalName == "Compile")
                        {
                            var prefix = source[..(source.LastIndexOf('/', wildcard) + 1)];
                            var external = prefix.Length == 0 ? folder : new DirectoryInfo(Path.GetFullPath(prefix, folder.FullName));
                            if (external.Exists)
                                Scan(external);
                        }
                        continue;
                    }
                    var full = Path.GetFullPath(source, folder.FullName);
                    files.Add(full);
                    if (item.Name.LocalName == "ProjectReference" && File.Exists(full))
                        pending.Push(full);
                }
            }
            for (var parent = folder; parent is not null; parent = parent.Parent)
            {
                files.UnionWith(Directory.EnumerateFiles(parent.FullName, "Directory.Build.*"));
                foreach (var name in new[] { "Directory.Packages.props", "global.json", "packages.lock.json" })
                    files.Add(Path.Combine(parent.FullName, name));
                var git = Path.Combine(parent.FullName, ".git");
                if (File.Exists(git) && File.ReadAllText(git).Trim() is { } link && link.StartsWith("gitdir: ", StringComparison.Ordinal))
                    git = Path.GetFullPath(link[8..], parent.FullName);
                var head = Path.Combine(git, "HEAD");
                if (!File.Exists(head))
                    continue;
                var common = Path.Combine(git, "commondir");
                if (File.Exists(common))
                    git = Path.GetFullPath(File.ReadAllText(common).Trim(), git);
                files.Add(head);
                files.Add(Path.Combine(git, "config"));
                files.Add(Path.Combine(git, "packed-refs"));
                var reference = File.ReadAllText(head).Trim();
                if (reference.StartsWith("ref: refs/", StringComparison.Ordinal) && !reference.Contains("..", StringComparison.Ordinal))
                    files.Add(Path.Combine(git, reference[5..]));
                break;
            }
        }
        return Fingerprint(root + "\0" + noBuild, files.Order(StringComparer.Ordinal), verifyHashes, missingLocks);

        void Scan(DirectoryInfo directory)
        {
            if (!scanned.Add(Path.TrimEndingDirectorySeparator(directory.FullName)))
                return;
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                if (entry is DirectoryInfo child)
                {
                    if (entry.Name is not ("bin" or "obj" or "node_modules") && !entry.Name.StartsWith('.'))
                        Scan(child);
                }
                else if (entry.Extension.Equals(".cs", StringComparison.OrdinalIgnoreCase))
                    files.Add(entry.FullName);
            }
        }
    }

    internal static string Fingerprint(string key, IEnumerable<string> files, bool verifyHashes, HashSet<string>? missingLocks = null)
    {
        var text = new StringBuilder(key);
        foreach (var path in files)
        {
            var info = new FileInfo(path);
            text.Append('\0').Append(path);
            if (!info.Exists || missingLocks?.Contains(path) == true)
            {
                if (info.Name == "packages.lock.json")
                    missingLocks?.Add(path);
                continue;
            }
            text.Append('\0').Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks);
            if (verifyHashes)
            {
                using var stream = info.OpenRead();
                text.Append(Convert.ToHexStringLower(SHA256.HashData(stream)));
            }
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    internal static IEnumerable<string> Expand(string root, string[] entries)
    {
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var input in entries)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(input);
            var path = Path.GetFullPath(input, root);
            if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                paths.Add(path);
                continue;
            }

            if (!path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Expected a .csproj or .slnx file: {path}");
            var projects = Read(path).Descendants("Project")
                .Select(node => (string?)node.Attribute("Path"))
                .OfType<string>().Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (projects.Length == 0)
                throw new InvalidDataException($"The solution contains no C# projects: {path}");
            foreach (var project in projects)
                paths.Add(Path.GetFullPath(project.Replace('\\', '/'), Path.GetDirectoryName(path)!));
        }
        return paths.Order(StringComparer.Ordinal);
    }
}

internal sealed record ApiBuild(ApiBuildProperties Properties, ApiBuildItems Items)
{
    public string? Stamp { get; init; }

    internal string Fingerprint(bool verifyHashes) => ApiProject.Fingerprint(Properties.AssemblyName,
        Items.Compile.Concat(Items.ReferencePath).Select(item => item.FullPath).Append(Properties.TargetPath)
            .Concat(Items.ReferencePath.Select(item => Path.ChangeExtension(item.FullPath, ".xml"))), verifyHashes);
}

internal sealed record ApiBuildProperties(string AssemblyName, string TargetPath, string LangVersion,
    string DefineConstants, string Nullable, string AllowUnsafeBlocks, string RepositoryUrl);
internal sealed record ApiBuildItems(ApiBuildItem[] Compile, ApiBuildItem[] ReferencePath);
internal sealed record ApiBuildItem(string FullPath, string? Aliases);
