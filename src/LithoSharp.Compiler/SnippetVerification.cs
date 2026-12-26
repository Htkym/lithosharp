using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace LithoSharp.Compiler;

internal sealed class SnippetVerification(List<Project> projects)
{
    private readonly CSharpCompilation template = CreateTemplate(projects);

    internal void Verify(string root, Snippet[] snippets, Response response, CancellationToken token)
    {
        foreach (var snippet in snippets)
        {
            if (snippet is null)
                throw new InvalidDataException("A snippet must be an object.");
            if (string.IsNullOrWhiteSpace(snippet.Path) || snippet.Line < 1 || snippet.Column < 1)
                throw new InvalidDataException("A snippet requires a source path and a one-based line and column.");
        }
        var options = projects.FirstOrDefault()?.Options ?? CSharpParseOptions.Default;
        var excerpts = new Excerpt?[snippets.Length];
        var errors = new List<Error>?[snippets.Length];
        Parallel.For(0, snippets.Length, new ParallelOptions { CancellationToken = token }, index =>
        {
            var source = snippets[index];
            try
            {
                if (source.File is not null)
                    source = Include(root, projects, source);
                if (source.Region is not null)
                    source = Region(source, options);
                if (string.IsNullOrWhiteSpace(source.Code))
                    throw new InvalidDataException("The verified snippet is empty.");
                if (source.File is not null || source.Region is not null)
                    excerpts[index] = new(index, source.Code);
                var tree = CSharpSyntaxTree.ParseText(source.Code, options, source.Path, cancellationToken: token);
                var compilation = template.AddSyntaxTrees(tree);
                if (tree.GetCompilationUnitRoot(token).Members.Any(m => m is GlobalStatementSyntax))
                    compilation = compilation.WithOptions(template.Options.WithOutputKind(OutputKind.ConsoleApplication));
                foreach (var diagnostic in compilation.GetDiagnostics(token))
                {
                    if (diagnostic.Severity != DiagnosticSeverity.Error)
                        continue;
                    var position = diagnostic.Location.SourceTree == tree ? diagnostic.Location.GetLineSpan().StartLinePosition : default;
                    (errors[index] ??= []).Add(new(source.Path, source.Line + position.Line,
                        (position.Line == 0 ? source.Column : 1) + position.Character, diagnostic.Id, diagnostic.GetMessage()));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                errors[index] = [new(source.Path, source.Line, source.Column, "LSDOC301", e.Message)];
            }
        });
        response.Excerpts.AddRange(excerpts.OfType<Excerpt>());
        foreach (var group in errors)
            if (group is not null)
                response.Errors.AddRange(group);
    }

    internal const string StandardUsings = "global using System;\nglobal using System.Collections.Generic;\nglobal using System.Linq;\nglobal using System.Threading.Tasks;";

    internal static IEnumerable<PortableExecutableReference> PlatformAssemblies()
    {
        var platform = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var directory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        return platform.Split(Path.PathSeparator).Where(file => Path.GetDirectoryName(file) == directory)
            .Select(file => MetadataReference.CreateFromFile(file));
    }

    private static CSharpCompilation CreateTemplate(List<Project> projects)
    {
        var options = projects.FirstOrDefault()?.Options ?? CSharpParseOptions.Default;
        IEnumerable<PortableExecutableReference> references;
        string imports;
        if (projects.Count == 0)
        {
            references = PlatformAssemblies();
            imports = StandardUsings;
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
        var compilationOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, concurrentBuild: false,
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
            && !projects.Any(p => p.Build?.Items.Compile.Any(t => comparer.Equals(t.FullPath, file)) == true))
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
