using Syntamark.Compilation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LithoSharp.Content;
using LithoSharp.Content.Compilation;
using LithoSharp.Diagnostics;
using LithoSharp.Routing;

namespace LithoSharp.Documentation;

internal static partial class DocusaurusMigration
{
    private static MigrationPlan AnalyzeFiles(string source, DocusaurusMigrationOptions options, CancellationToken cancellationToken)
    {
        var files = new List<DocusaurusMigrationFile>();
        var outputs = new List<KeyValuePair<string, byte[]>>();
        var variants = new List<DocusaurusMigrationVariant>();
        var sidebars = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var authors = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var manualSteps = new List<string>();
        var unsupported = new List<string>();
        var routes = new List<DocusaurusMigrationRoute>();
        string? sourceVersion = null;
        var versions = new List<string>();
        var versionDirs = new SortedSet<string>(StringComparer.Ordinal);
        var seenVariants = new HashSet<(string Version, string Locale, string Input)>();
        var seenIds = new HashSet<(string Input, string Id)>();

        var versionsPath = Path.Combine(source, "versions.json");
        if (File.Exists(versionsPath) && (File.GetAttributes(versionsPath) & FileAttributes.ReparsePoint) == 0)
        {
            try
            {
                versions = ReadVersions(File.ReadAllBytes(versionsPath), static (_, _) => { });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                versions = [];
            }
        }

        void AddVariant(string version, string locale, string input, string prefix)
        {
            if (seenVariants.Add((version, locale, input)))
                variants.Add(new(version, locale, input, prefix));
        }

        foreach (var file in Enumerate(source, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
            var segments = relative.Split('/');
            var name = segments[^1];
            var extension = Path.GetExtension(name);
            var issues = new List<DocusaurusMigrationIssue>();
            var verdict = DocusaurusMigrationVerdict.Automatic;
            string? converted = relative;
            var bytes = File.ReadAllBytes(file);
            var fingerprint = Fingerprint(bytes);
            IReadOnlyList<DocusaurusMigrationEdit> edits = [];
            IReadOnlyList<DocusaurusMigrationComponentChange> componentChanges = [];

            void Raise(DocusaurusMigrationVerdict level, DocusaurusMigrationIssue issue)
            {
                issues.Add(issue);
                if (level > verdict)
                    verdict = level;
            }

            if ((name.StartsWith("docusaurus.config", StringComparison.Ordinal) || name.StartsWith("sidebars.", StringComparison.Ordinal))
                && extension is not ".md" and not ".mdx")
            {
                Raise(DocusaurusMigrationVerdict.ManualActionRequired, new(ConfigNotExecuted, SiteDiagnosticSeverity.Warning,
                    "JavaScript configuration was not executed. Map routes, variants, sidebars and plugins explicitly to the C# preset.", 1,
                    null, "Define the equivalent C# collections, variants, and sidebars explicitly; see the migration manifest."));
                converted = null;
            }
            else if (relative == "versions.json")
            {
                versions = ReadVersions(bytes, Raise);
                if (verdict == DocusaurusMigrationVerdict.Automatic)
                    Raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                        "versions.json is copied and wired into the manifest version list.", 1,
                        "Copied to the destination with manifest variant entries.", "Register one docs variant per version from the manifest."));
            }
            else if (segments[0] == "versioned_sidebars" && extension == ".json")
            {
                var version = SidebarVersion(name);
                if (version is null || !IsJson(bytes))
                {
                    Raise(DocusaurusMigrationVerdict.Unsupported, new(Unconvertible, SiteDiagnosticSeverity.Error,
                        $"Versioned sidebar '{relative}' needs a 'version-<name>-sidebars.json' name with JSON content.", 1, null, null));
                    unsupported.Add($"{relative}: versioned sidebar is not statically readable.");
                }
                else
                {
                    sidebars[version] = relative;
                    Raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                        $"Versioned sidebar for '{version}' is copied; sidebar definitions stay explicit C#.", 1,
                        "Copied to the destination with a manifest entry.", $"Define the '{version}' sidebar in C# from '{relative}'."));
                }
            }
            else if (name is "_category_.json" or "_category_.yml" or "_category_.yaml")
            {
                if (!IsStructured(bytes, extension))
                {
                    Raise(DocusaurusMigrationVerdict.Unsupported, new(Unconvertible, SiteDiagnosticSeverity.Error,
                        $"Category file '{relative}' is not parseable.", 1, null, null));
                    unsupported.Add($"{relative}: category file is not parseable.");
                }
            }
            else if (relative is "blog/authors.yml" or "blog/authors.yaml")
            {
                foreach (var author in ReadAuthors(bytes, relative, Raise))
                    authors[author.Id] = author.Name;
                if (verdict == DocusaurusMigrationVerdict.Automatic)
                    Raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                        "Blog authors are copied into manifest author suggestions.", 1,
                        "Copied to the destination with manifest author entries.", "Register blog author profiles from the manifest."));
            }
            else if (extension is ".md" or ".mdx")
            {
                var document = AnalyzeDocument(relative, segments, bytes, options, versions, seenIds, authors, Raise, cancellationToken);
                converted = document.ConvertedPath;
                bytes = document.Bytes;
                edits = document.Edits;
                componentChanges = document.ComponentChanges ?? [];
                if (document.Route is not null)
                    routes.Add(document.Route);
            }
            else if (ScanText(bytes, Raise) == TextScan.Unsupported)
            {
                unsupported.Add($"{relative}: unsupported Docusaurus construct.");
            }

            if (relative == "package.json")
                sourceVersion = ReadSourceVersion(bytes);

            if (segments[0] == "versioned_docs" && segments.Length > 2 && segments[1].StartsWith("version-", StringComparison.Ordinal))
                versionDirs.Add(segments[1][8..]);
            files.Add(new(relative, verdict, converted,
                issues.OrderByDescending(issue => issue.Severity).ThenBy(issue => issue.Line).ToArray(),
                fingerprint, edits, componentChanges));
            if (converted is not null)
                outputs.Add(new(converted, bytes));
        }

        foreach (var version in versions)
            if (!versionDirs.Contains(version))
                RaiseFile(files, "versions.json", DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                    $"versions.json lists '{version}' without a versioned_docs directory.", 1, null, $"Add versioned_docs/version-{version}/ or remove the entry."));
        foreach (var version in versionDirs)
            if (!versions.Contains(version, StringComparer.Ordinal))
                manualSteps.Add($"versioned_docs/version-{version}/ has no versions.json entry; register its variant explicitly or add the entry.");

        foreach (var group in routes.GroupBy(route => route.Route, StringComparer.Ordinal).Where(group => group.Count() > 1))
            foreach (var route in group)
                RaiseFile(files, route.SourceFile, DocusaurusMigrationVerdict.Unsupported, new(Unconvertible, SiteDiagnosticSeverity.Error,
                    $"Converted route '{route.Route}' collides with another document.", 1, null, null));

        ValidateCategoryLinks(files, outputs, seenIds);

        var ordered = files.OrderBy(file => file.SourcePath, StringComparer.Ordinal).ToArray();

        if (ordered.Any(file => file.SourcePath.StartsWith("docs/", StringComparison.Ordinal)))
            AddVariant(versions.Count > 0 ? "next" : "current", options.DefaultLocale, "docs",
                versions.Count > 0 ? $"{options.DocsRoutePrefix}/next" : options.DocsRoutePrefix);
        foreach (var version in versionDirs)
            AddVariant(version, options.DefaultLocale, $"versioned_docs/version-{version}",
                string.Equals(version, versions.FirstOrDefault(), StringComparison.Ordinal)
                    ? options.DocsRoutePrefix
                    : $"{options.DocsRoutePrefix}/{version}");
        foreach (var (version, locale) in ordered
            .Where(file => file.SourcePath.StartsWith("i18n/", StringComparison.Ordinal))
            .Select(file => file.SourcePath.Split('/'))
            .Where(parts => parts.Length > 4 && parts[2] == "docusaurus-plugin-content-docs")
            .Select(I18nVariant)
            .Where(pair => pair.Version is not null)
            .Select(pair => (pair.Version!, pair.Locale))
            .Distinct())
        {
            var input = $"i18n/{locale}/docusaurus-plugin-content-docs/{(version == "current" ? "current" : "version-" + version)}";
            AddVariant(version, locale, input, $"{locale}/{options.DocsRoutePrefix}{(version == "current" ? "" : "/" + version)}");
        }

        manualSteps.Add("Register docs and blog collections with variant input directories and route prefixes from the manifest.");
        manualSteps.Add("Define explicit sidebars in C#; sidebars.js is never executed.");
        if (authors.Count > 0)
            manualSteps.Add("Register blog author profiles from the manifest author list.");
        if (ordered.Any(file => file.SourcePath.StartsWith("static/", StringComparison.Ordinal)))
            manualSteps.Add("Serve the converted static/ directory from the site root.");

        var manifest = new DocusaurusMigrationManifest(
            variants.OrderBy(variant => variant.Version, StringComparer.Ordinal).ThenBy(variant => variant.Locale, StringComparer.Ordinal).ToArray(),
            new SortedDictionary<string, string>(sidebars, StringComparer.Ordinal),
            authors.Select(pair => new DocusaurusMigrationAuthor(pair.Key, pair.Value)).ToArray(),
            manualSteps.ToArray(),
            unsupported.Order(StringComparer.Ordinal).ToArray());
        var sourceHash = FingerprintSource(ordered);
        return new(ordered,
            manifest,
            routes.OrderBy(route => route.Route, StringComparer.Ordinal).ToArray(),
            outputs.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            sourceVersion,
            sourceHash);
    }

    private static (string? Version, string Locale) I18nVariant(string[] parts)
    {
        if (parts[3] == "current")
            return ("current", parts[1]);
        return parts[3].StartsWith("version-", StringComparison.Ordinal) ? (parts[3][8..], parts[1]) : (null, parts[1]);
    }

    private static void RaiseFile(List<DocusaurusMigrationFile> files, string path, DocusaurusMigrationVerdict level, DocusaurusMigrationIssue issue)
    {
        var index = files.FindIndex(file => file.SourcePath == path || file.ConvertedPath == path);
        if (index < 0)
            return;
        var file = files[index];
        files[index] = file with
        {
            Verdict = level > file.Verdict ? level : file.Verdict,
            Issues = file.Issues.Concat([issue]).OrderByDescending(item => item.Severity).ThenBy(item => item.Line).ToArray(),
        };
    }
}
