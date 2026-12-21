using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace LithoSharp.Compiler;

internal static class SnippetVerification
{
    internal static void Verify(string root, List<Project> projects, Snippet[] snippets, Response response, CancellationToken token)
    {
        var options = projects.FirstOrDefault()?.Options ?? CSharpParseOptions.Default;
        var template = CreateTemplate(projects, options);
        for (var index = 0; index < snippets.Length; index++)
        {
            var source = snippets[index] ?? throw new InvalidDataException("A snippet must be an object.");
            if (string.IsNullOrWhiteSpace(source.Path) || source.Line < 1 || source.Column < 1)
                throw new InvalidDataException("A snippet requires a source path and a one-based line and column.");
            try
            {
                if (source.File is not null)
                    source = Include(root, projects, source);
                if (source.Region is not null)
                    source = Region(source, options);
                if (string.IsNullOrWhiteSpace(source.Code))
                    throw new InvalidDataException("The verified snippet is empty.");
                if (source.File is not null || source.Region is not null)
                    response.Excerpts.Add(new(index, source.Code));
                var tree = CSharpSyntaxTree.ParseText(source.Code, options, source.Path, cancellationToken: token);
                var compilation = template.AddSyntaxTrees(tree);
                if (tree.GetCompilationUnitRoot(token).Members.Any(m => m is GlobalStatementSyntax))
                    compilation = compilation.WithOptions(template.Options.WithOutputKind(OutputKind.ConsoleApplication));

                var result = compilation.Emit(Stream.Null, cancellationToken: token);
                foreach (var diagnostic in result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
                {
                    var position = diagnostic.Location.SourceTree == tree ? diagnostic.Location.GetLineSpan().StartLinePosition : default;
                    response.Errors.Add(new(source.Path, source.Line + position.Line,
                        (position.Line == 0 ? source.Column : 1) + position.Character, diagnostic.Id, diagnostic.GetMessage()));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                response.Errors.Add(new(source.Path, source.Line, source.Column, "LSDOC301", e.Message));
            }
        }
    }

    private static CSharpCompilation CreateTemplate(List<Project> projects, CSharpParseOptions options)
    {
        IEnumerable<PortableExecutableReference> references;
        string imports;
        if (projects.Count == 0)
        {
            var platform = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
            var directory = Path.GetDirectoryName(typeof(object).Assembly.Location);
            references = platform.Split(Path.PathSeparator).Where(file => Path.GetDirectoryName(file) == directory)
                .Select(file => MetadataReference.CreateFromFile(file));
            imports = "global using System;\nglobal using System.Collections.Generic;\nglobal using System.Linq;\nglobal using System.Threading.Tasks;";
        }
        else
        {
            references = projects.Select(p => MetadataReference.CreateFromFile(p.AssemblyPath))
                .Concat(projects.SelectMany(p => p.Compilation.References).OfType<PortableExecutableReference>())
                .DistinctBy(r => Path.GetFileName(r.FilePath), StringComparer.OrdinalIgnoreCase);
            imports = string.Join('\n', projects.SelectMany(p => p.Compilation.SyntaxTrees)
                .Where(t => t.FilePath.EndsWith(".GlobalUsings.g.cs", StringComparison.Ordinal))
                .SelectMany(t => t.GetCompilationUnitRoot().Usings).Select(u => u.ToString()).Distinct(StringComparer.Ordinal));
        }
        var compilationOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            allowUnsafe: projects.Any(p => p.Compilation.Options.AllowUnsafe),
            nullableContextOptions: projects.FirstOrDefault()?.Compilation.Options.NullableContextOptions ?? NullableContextOptions.Enable);
        return CSharpCompilation.Create("LithoSharp.VerifiedSnippet", [CSharpSyntaxTree.ParseText(imports, options)],
            references, compilationOptions);
    }

    private static Snippet Include(string root, List<Project> projects, Snippet source)
    {
        if (!string.IsNullOrWhiteSpace(source.Code))
            throw new InvalidDataException("A file include requires an empty fence.");
        if (!source.File!.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(source.File) || source.File.Contains(':'))
            throw new InvalidDataException("An include requires a relative .cs path.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(source.Path, root))!;
        var file = Path.GetFullPath(source.File, directory);
        var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if ((Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal))
            && !projects.Any(p => p.Compilation.SyntaxTrees.Any(t => comparer.Equals(t.FilePath, file))))
            throw new InvalidDataException("The include is outside the site and selected project sources.");
        for (var path = file; path is not null; path = Path.GetDirectoryName(path))
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("An include cannot traverse a symbolic link.");
        return source with { Code = File.ReadAllText(file), Path = relative, Line = 1, Column = 1 };
    }

    private static Snippet Region(Snippet source, CSharpParseOptions options)
    {
        var tree = CSharpSyntaxTree.ParseText(source.Code ?? "", options);
        var starts = tree.GetRoot().DescendantTrivia().Where(t => t.IsKind(SyntaxKind.RegionDirectiveTrivia))
            .Select(t => (RegionDirectiveTriviaSyntax)t.GetStructure()!)
            .Where(d => d.EndOfDirectiveToken.LeadingTrivia.ToFullString().Trim() == source.Region).ToArray();
        if (starts.Length != 1 || starts[0].GetRelatedDirectives().OfType<EndRegionDirectiveTriviaSyntax>().SingleOrDefault() is not { } end)
            throw new InvalidDataException($"Expected one complete region named '{source.Region}'.");
        var text = tree.GetText();
        var first = text.Lines.GetLineFromPosition(starts[0].SpanStart);
        var last = text.Lines.GetLineFromPosition(end.SpanStart);
        return source with
        {
            Code = text.ToString(TextSpan.FromBounds(first.EndIncludingLineBreak, last.Start)),
            Line = source.Line + first.LineNumber + 1,
            Column = 1
        };
    }
}
