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
    private static AnalyzedDocument AnalyzeDocument(
        string relative, string[] segments, byte[] bytes,
        DocusaurusMigrationOptions options, IReadOnlyList<string> versions, HashSet<(string Input, string Id)> seenIds, SortedDictionary<string, string> authors,
        Action<DocusaurusMigrationVerdict, DocusaurusMigrationIssue> raise,
        CancellationToken cancellationToken)
    {
        var input = ResolveInput(segments, options, versions);
        if (input is null)
        {
            raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                $"Document '{relative}' is outside the docs, blog, versioned, and translated inputs; wire its collection explicitly.", 1,
                null, "Register a collection with an explicit input directory and route prefix, or move the file."));
            return new(relative, bytes, Kind: "doc", Route: null, Edits: []);
        }
        var (scope, variantInput, kind, prefix) = input.Value;

        if (scope.Any(segment => segment.StartsWith('_')))
        {
            if (!TryDecode(bytes, out var partial))
                return new(relative, bytes, kind, null, Edits: []);
            var partialChanges = ScanManualComponentChanges(partial, raise);
            var drops = new SortedSet<int>();
            var partialLink = ScanImports(partial, drops, raise);
            ScanRelativeImages(partial, relative, 1, raise);
            var rewritten = partialLink ? RewriteLinkToAttributes(partial) : partial;
            var partialEdits = new List<DocusaurusMigrationEdit>();
            AddLinkRewriteEdits(partialEdits, partial, rewritten, drops, []);
            foreach (var drop in drops)
                partialEdits.Add(new(MigrationActionKind.ReplaceLines, drop, drop, ""));
            return new(relative, DropLines(rewritten, drops), kind, null, partialEdits, partialChanges);
        }

        if (!TryDecode(bytes, out var text))
        {
            raise(DocusaurusMigrationVerdict.Unsupported, new(Unconvertible, SiteDiagnosticSeverity.Error,
                $"Document '{relative}' is not UTF-8 text.", 1, null, null));
            return new(relative, bytes, kind, null, Edits: []);
        }

        var componentChanges = ScanManualComponentChanges(text, raise);

        var split = FrontMatterSplitter.TrySplit(text, cancellationToken);
        var titleEdits = new List<DocusaurusMigrationEdit>();
        if (split.Status == FrontMatterSplitStatus.MissingFrontMatter)
        {
            var derived = DeriveTitle(text, scope);
            var header = "---\ntitle: " + YamlQuote(derived) + "\n---";
            titleEdits.Add(new(MigrationActionKind.InsertAfter, 0, 0, header));
            text = header + "\n\n" + text;
            split = FrontMatterSplitter.TrySplit(text, cancellationToken);
            raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                $"Front matter title is derived: '{derived}'.", 1,
                $"Set title '{derived}'.", null));
        }

        if (split.Status == FrontMatterSplitStatus.Incomplete)
        {
            var diagnostic = FrontMatterSplitter.IncompleteDiagnostic(split, text, relative);
            raise(DocusaurusMigrationVerdict.Unsupported, new(diagnostic.Id, diagnostic.Severity,
                diagnostic.Message, diagnostic.Location?.Line, null,
                "Resolve the front matter scan failure, then retry the migration."));
            return new(relative, bytes, kind, null, Edits: [], componentChanges);
        }

        if (split.Status != FrontMatterSplitStatus.Ok)
        {
            raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                $"Document '{relative}' has no usable YAML front matter; add at least a title.", split.FailureLine,
                null, "Add front matter with a title. The title cannot be invented safely."));
            return new(relative, bytes, kind, null, Edits: [], componentChanges);
        }

        var parsed = MarkdownContentCollectionLoader<DocumentFrontMatter>.ParseYaml(split.Yaml, relative, 2, cancellationToken);
        if (!parsed.IsSuccess)
        {
            foreach (var diagnostic in parsed.Diagnostics)
                raise(DocusaurusMigrationVerdict.Unsupported, new(Unconvertible, SiteDiagnosticSeverity.Error,
                    diagnostic.Message, diagnostic.Location?.Line ?? 2, null, null));
            return new(relative, bytes, kind, null, Edits: [], componentChanges);
        }

        var mapping = parsed.Value!;
        string? slug = Scalar(mapping, "slug");
        string? id = Scalar(mapping, "id");
        var lineDrops = new SortedSet<int>();
        var injections = new List<string>();
        var replacements = new List<(int Line, string Text)>();
        var convertedRelative = relative;

        void SetSlug(string value)
        {
            var text = value.Length == 0 ? "slug: \"\"" : "slug: " + value;
            if (mapping.ContainsKey("slug"))
                replacements.Add((mapping.GetKeyLocation("slug").Line ?? 2, text));
            else
                injections.Add(text);
        }

        if (kind == "doc")
        {
            var bound = new ReflectionContentFrontMatterBinder<DocumentFrontMatter>().Bind(mapping, new SiteSourceLocation(relative, 2, 1));
            foreach (var diagnostic in bound.Diagnostics)
            {
                if (diagnostic.Id == ContentFrontMatterDiagnosticIds.UnknownField)
                    raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                        diagnostic.Message + " Map it to DocumentFrontMatter or remove it.", diagnostic.Location?.Line ?? 2,
                        null, "Map the field to DocumentFrontMatter or remove it."));
                else
                    raise(DocusaurusMigrationVerdict.Unsupported, new(Unconvertible, SiteDiagnosticSeverity.Error,
                        diagnostic.Message, diagnostic.Location?.Line ?? 2, null, null));
            }

            if (Scalar(mapping, "toc_max_heading_level") is { } tocMax
                && int.TryParse(tocMax, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var tocLevel)
                && tocLevel > 3)
                raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                    $"The table of contents renders h2-h3; requested max level is {tocLevel}.", 2,
                    null, "Narrow toc_max_heading_level to 3 or accept the h2-h3 range."));

            var stem = Path.GetFileNameWithoutExtension(scope[^1]);
            var parentId = string.Join('/', scope[..^1].Select(DocumentCatalog.RemoveNumericPrefix));
            if (stem is "README" or "index")
            {
                if (stem == "README")
                {
                    convertedRelative = relative[..^Path.GetFileName(relative).Length] + "index" + Path.GetExtension(relative);
                    raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                        $"README is renamed to '{convertedRelative}'.", 1,
                        $"Rename to '{convertedRelative}'.", null));
                }

                if (slug is null)
                {
                    var targetSlug = parentId;
                    SetSlug(targetSlug);
                    raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                        $"Directory index slug is set to '{targetSlug}'.", 2, $"Set slug '{targetSlug}'.", null));
                    slug = targetSlug;
                }
            }
            else if (slug is not null)
            {
                var normalized = slug.Trim('/');
                var qualified = slug.StartsWith('/') || parentId.Length == 0 ? normalized : parentId + "/" + normalized;
                if (!string.Equals(slug, qualified, StringComparison.Ordinal))
                {
                    SetSlug(qualified);
                    raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                        $"Relative slug is qualified to '{qualified}'.", 2, $"Set slug '{qualified}'.", null));
                }

                slug = qualified;
            }

            scope = scope[..^1].Concat([Path.GetFileName(convertedRelative)]).ToArray();
            var routeId = id ?? DocumentCatalog.DefaultId(string.Join('/', scope));
            var uniqueId = routeId;
            var discriminator = 2;
            while (!seenIds.Add((variantInput!, uniqueId)))
                uniqueId = $"{routeId}-{discriminator++}";
            if (!string.Equals(uniqueId, routeId, StringComparison.Ordinal))
            {
                if (id is not null)
                    replacements.Add((mapping.GetKeyLocation("id").Line ?? 2, "id: " + uniqueId));
                else
                    injections.Add("id: " + uniqueId);
                raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                    $"Duplicate id '{routeId}' in '{variantInput}'; using unique id '{uniqueId}'.", 2,
                    $"Set id '{uniqueId}'.", null));
            }

            return FinishDocument(text, convertedRelative, kind,
                SiteRoute.ForDirectoryIndex(prefix.Trim('/') + "/" + (slug ?? routeId).Trim('/'), options.BaseUrl).PublicPath,
                lineDrops, injections, replacements, split.Body, relative, text.AsSpan(0, split.BodyStartOffset).Count('\n') + 1,
                raise, titleEdits, componentChanges);
        }

        foreach (var key in mapping.Keys)
            if (!BlogFrontMatterKeys.Contains(key))
                raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                    $"Unknown blog front matter field '{key}'. Map it to MdxBlogFrontMatter or remove it.", mapping.GetKeyLocation(key).Line ?? 2,
                    null, $"Map '{key}' to MdxBlogFrontMatter or remove it."));

        var blogStem = Path.GetFileNameWithoutExtension(scope[^1]);
        var blogDirectory = string.Join('/', scope[..^1]);
        var dateMatch = BlogDateRegex().Match(blogStem);
        var nestedMatch = NestedBlogDateRegex().Match(blogStem);
        var nestedYear = blogDirectory.Length == 4 && blogDirectory.All(static ch => ch is >= '0' and <= '9')
            ? blogDirectory : null;
        System.Text.RegularExpressions.Match? parentDate = null;
        string? indexNestedYear = null;
        if ((blogStem is "index" or "README") && scope.Length >= 3)
        {
            var candidate = NestedBlogDateRegex().Match(scope[^2]);
            if (candidate.Success && scope[^3].Length == 4
                && scope[^3].All(static ch => ch is >= '0' and <= '9')
                && DateOnly.TryParse($"{scope[^3]}-{candidate.Groups["month"].Value}-{candidate.Groups["day"].Value}",
                    System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                parentDate = candidate;
                indexNestedYear = scope[^3];
            }
        }

        string? date = Scalar(mapping, "date");
        if (date is null && !dateMatch.Success && nestedYear is not null && nestedMatch is { Success: true }
            && DateOnly.TryParse($"{nestedYear}-{nestedMatch.Groups["month"].Value}-{nestedMatch.Groups["day"].Value}",
                System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            date = $"{nestedYear}-{nestedMatch.Groups["month"].Value}-{nestedMatch.Groups["day"].Value}";
            injections.Add("date: " + date);
            raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                $"Blog date is taken from the directory and file name: '{date}'.", 2, $"Set date '{date}'.", null));
        }
        if (date is null && !dateMatch.Success && parentDate is not null && indexNestedYear is not null)
        {
            date = $"{indexNestedYear}-{parentDate.Groups["month"].Value}-{parentDate.Groups["day"].Value}";
            injections.Add("date: " + date);
            raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                $"Blog date is taken from the directory and file name: '{date}'.", 2, $"Set date '{date}'.", null));
        }
        if ((date is null || !DateTimeOffset.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out _))
            && dateMatch.Success && DateOnly.TryParse($"{dateMatch.Groups["year"].Value}-{dateMatch.Groups["month"].Value}-{dateMatch.Groups["day"].Value}",
                System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            date = $"{dateMatch.Groups["year"].Value}-{dateMatch.Groups["month"].Value}-{dateMatch.Groups["day"].Value}";
            injections.Add("date: " + date);
            raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                $"Blog date is taken from the file name: '{date}'.", 2, $"Set date '{date}'.", null));
        }

        if (date is null || !DateTimeOffset.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsedDate))
        {
            raise(DocusaurusMigrationVerdict.Unsupported, new(Unconvertible, SiteDiagnosticSeverity.Error,
                $"Blog entry '{relative}' has no usable date.", 2, null, null));
            return new(relative, bytes, kind, null, Edits: [], componentChanges);
        }

        var namePart = dateMatch.Success ? dateMatch.Groups["rest"].Value
            : nestedYear is not null && nestedMatch is { Success: true } ? nestedMatch.Groups["rest"].Value
            : parentDate is not null ? parentDate.Groups["rest"].Value
            : blogStem;
        var slugDirectory = dateMatch.Success ? blogDirectory : "";
        if (slug is null)
        {
            if ((blogStem is "index" or "README") && parentDate is null && nestedYear is null && blogDirectory.Length > 0)
            {
                slug = blogDirectory;
                injections.Add("slug: " + slug);
                raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                    $"Blog slug is set to '{slug}' to preserve the directory route.", 2, $"Set slug '{slug}'.", null));
            }
            else
            {
                slug = $"{parsedDate:yyyy/MM/dd}/" + (slugDirectory.Length == 0 ? namePart : slugDirectory + "/" + namePart);
                injections.Add("slug: " + slug);
                raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                    $"Blog slug is set to '{slug}' to preserve the dated route.", 2, $"Set slug '{slug}'.", null));
            }
        }
        else
        {
            var normalized = slug.Trim('/');
            if (!string.Equals(slug, normalized, StringComparison.Ordinal))
            {
                SetSlug(normalized);
                raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                    $"Blog slug is normalized to '{normalized}'.", 2, $"Set slug '{normalized}'.", null));
            }

            slug = normalized;
        }

        if (mapping.TryGetValue("authors", out var authorsValue)
            && LocatedYamlValue.Unwrap(authorsValue) is { } authorsUnwrapped
            && authorsUnwrapped is not IReadOnlyList<object?>)
        {
            var author = authorsUnwrapped.ToString()!;
            var item = author.Length > 0 && author.All(static ch => ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-' or '.' or '/')
                ? author : "\"" + author.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            var authorsLine = mapping.GetKeyLocation("authors").Line ?? 2;
            replacements.Add((authorsLine, "authors: [" + item + "]"));
            raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                $"Blog scalar authors value is wrapped into a list.", authorsLine,
                $"Set authors '[{item}]'.", null));
        }

        if (mapping.TryGetValue("authors", out var authorsListValue)
            && LocatedYamlValue.Unwrap(authorsListValue) is IReadOnlyList<object?>)
        {
            var authorsKeyLine = mapping.GetKeyLocation("authors").Line ?? 2;
            var sourceLines = text.Split(["\r\n", "\n"], StringSplitOptions.None);
            var keyIndent = sourceLines[authorsKeyLine - 1].TakeWhile(static ch => ch is ' ' or '\t').Count();
            for (var index = authorsKeyLine; index < sourceLines.Length; index++)
            {
                var line = sourceLines[index];
                if (line.Length > 0 && line.TakeWhile(static ch => ch is ' ' or '\t').Count() <= keyIndent)
                    break;
                var match = AuthorKeyRegex().Match(line);
                if (!match.Success)
                    continue;
                var indent = match.Groups[1].Value;
                var authorId = YamlScalar(match.Groups[2].Value);
                var end = index;
                while (end + 1 < sourceLines.Length && sourceLines[end + 1].Length > indent.Length + 2
                    && sourceLines[end + 1].StartsWith(indent, StringComparison.Ordinal)
                    && sourceLines[end + 1][indent.Length] is ' ' or '\t'
                    && !AuthorListItemRegex().IsMatch(sourceLines[end + 1].Substring(indent.Length)))
                    end++;
                if (authorId.Length == 0 || (end + 1 < sourceLines.Length && sourceLines[end + 1].Length == 0
                    && end + 2 < sourceLines.Length && sourceLines[end + 2].Length > indent.Length + 2))
                    continue;
                replacements.Add((index + 1, indent + "- " + YamlQuote(authorId)));
                for (var drop = index + 2; drop <= end + 1; drop++)
                    lineDrops.Add(drop);
                raise(DocusaurusMigrationVerdict.Convertible, new(NeedsManualAction, SiteDiagnosticSeverity.Info,
                    $"Blog inline author is collapsed to profile id '{authorId}'.", index + 1,
                    $"Set author '{authorId}'.", null));
                if (authors.Count > 0 && !authors.ContainsKey(authorId))
                    raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                        $"Blog author '{authorId}' needs an explicit profile.", index + 1,
                        null, "Register blog author profiles explicitly."));
            }
        }

        if (Scalar(mapping, "title") is null)
            raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                $"Blog entry '{relative}' has no title.", 2, null, "Add an explicit title."));
        foreach (var author in BlogAuthors(mapping, relative, raise))
            if (authors.Count == 0 || !authors.ContainsKey(author))
                raise(DocusaurusMigrationVerdict.ManualActionRequired, new(NeedsManualAction, SiteDiagnosticSeverity.Warning,
                    $"Blog author '{author}' needs an explicit profile.", 2, null, "Register blog author profiles explicitly."));

        ScanImports(text, lineDrops, raise);
        return FinishDocument(text, convertedRelative, kind,
            SiteRoute.ForDirectoryIndex(prefix.Trim('/') + "/" + slug.Trim('/'), options.BaseUrl).PublicPath,
            lineDrops, injections, replacements, split.Body, relative, text.AsSpan(0, split.BodyStartOffset).Count('\n') + 1, raise, titleEdits, componentChanges);
    }
}
