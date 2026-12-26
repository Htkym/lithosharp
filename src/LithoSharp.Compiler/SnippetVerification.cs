using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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
                if (source.File is not null || source.Region is not null)
                    source = SnippetSource.Resolve(root, source, options,
                        projects.SelectMany(p => p.Build?.Items.Compile ?? []).Select(item => item.FullPath));
                if (string.IsNullOrWhiteSpace(source.Code))
                    throw new InvalidDataException("The verified snippet is empty.");
                if (source.File is not null || source.Region is not null)
                    excerpts[index] = new(index, source.Code, source.Input);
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
}
