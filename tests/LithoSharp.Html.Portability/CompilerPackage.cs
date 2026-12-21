using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.Versioning;
using System.Xml.Linq;

namespace LithoSharp.HtmlPortability;

internal static class CompilerPackage
{
    internal static string ExtractAnalyzer(ZipArchive package, string version, string directory)
    {
        const string prefix = "analyzers/dotnet/cs/";
        string[] binaries =
        [
            prefix + "LithoSharp.Analyzers.dll",
            prefix + "LithoSharp.Generators.dll",
            prefix + "LithoSharp.CodeFixes.dll",
            prefix + "Syntamark.dll",
            "lib/net10.0/LithoSharp.dll",
            "lib/net11.0/LithoSharp.dll"
        ];
        var payload = package.Entries.Select(e => e.FullName).Where(name => name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        if (!payload.Order(StringComparer.Ordinal).SequenceEqual(binaries.Order(StringComparer.Ordinal)))
            throw new InvalidDataException("Expected two Core binaries, three compiler extensions and one Syntamark compiler dependency.");
        if (package.GetEntry(prefix + "LithoSharp.Analyzers.xml") is null)
            throw new InvalidDataException("Missing analyzer reference documentation.");
        using var nuspec = package.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open();
        var manifest = XDocument.Load(nuspec);
        if (manifest.Descendants().Single(e => e.Name.LocalName == "id").Value != "LithoSharp"
            || manifest.Descendants().Single(e => e.Name.LocalName == "version").Value != version)
            throw new InvalidDataException("Core package ID or version does not match the requested candidate.");
        var dependencies = manifest.Descendants().Where(e => e.Name.LocalName == "dependency").Select(e => (string?)e.Attribute("id"));
        if (!dependencies.ToHashSet(StringComparer.Ordinal).SetEquals(["AngleSharp", "Syntamark"]))
            throw new InvalidDataException("Only the external HTML parser and Markdown runtime belong in the Core dependency graph.");
        var dependency = Extract("Syntamark.dll");
        var markdown = AssemblyLoadContext.Default.LoadFromAssemblyPath(dependency);
        if (markdown.Location != dependency || markdown.GetName().Name != "Syntamark"
            || markdown.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName != ".NETStandard,Version=v2.0")
            throw new InvalidDataException("The host must load the packed netstandard2.0 Syntamark dependency.");
        return Extract("LithoSharp.Analyzers.dll");

        string Extract(string name)
        {
            var path = Path.Combine(directory, name);
            package.GetEntry(prefix + name)!.ExtractToFile(path, overwrite: true);
            return path;
        }
    }
}
