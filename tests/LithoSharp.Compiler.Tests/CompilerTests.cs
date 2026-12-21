using System.Diagnostics;
using System.Text.Json;

namespace LithoSharp.Compiler.Tests;

public sealed class CompilerTests
{
    [Test]
    public async Task SolutionGroupsExtensionsAndInheritsDocumentation()
    {
        using var site = new Site();
        site.Write("Api.slnx", """
            <Solution><Folder Name="/src/"><Project Path="My API/Api.csproj" /></Folder></Solution>
            """);
        site.Write("My API/Api.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <LangVersion>14.0</LangVersion>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);
        site.Write("My API/Api.cs", """
            namespace Sample;
            public interface IView
            {
                /// <summary>Shows the selected view.</summary>
                void Show();
            }
            public class View : IView
            {
                /// <inheritdoc/>
                public void Show() {}
                internal string Secret => "private data";
            }
            public static class Views
            {
                extension<T>(T? instance) where T : class, IView
                {
                    [System.Obsolete("Use the overload")]
                    public string? Describe() => instance?.ToString();
                    public string? Describe(string fallback) => instance?.ToString() ?? fallback;
                    public bool Available => instance != null;
                }
            }
            """);
        var result = await site.Run(["Api.slnx", "My API/Api.csproj"],
            [new { path = "guide.md", line = 1, column = 1, code = "using Sample;\n_ = new View().Describe(\"test\");" }]);
        await Assert.That(result.Errors).IsEmpty();
        await Assert.That(result.Pages.Select(p => p.Title)).IsEquivalentTo([
            "Sample.IView", "Sample.IView.Show", "Sample.View", "Sample.View.Show",
            "Sample.Views", "Sample.Views.Describe", "Sample.Views.Available"
        ]);
        var show = result.Page("Sample.View.Show");
        await Assert.That(show.Markdown).Contains("Shows the selected view.");
        await Assert.That(show.Symbols).ContainsKey("M:Sample.View.Show");
        var extensions = result.Page("Sample.Views.Describe");
        await Assert.That(extensions.Symbols).ContainsKey("M:Sample.Views.Describe");
        await Assert.That(extensions.Markdown).Contains("extension<T>(T? instance)");
        await Assert.That(extensions.Markdown).Contains("where T : class, IView");
        await Assert.That(extensions.Markdown).Contains("[System.Obsolete(\"Use the overload\")]");
        await Assert.That(extensions.Markdown).Contains("public string? Describe(string fallback)");
        await Assert.That(extensions.Markdown).DoesNotContain("ToString");
        var fragments = extensions.Symbols.Values.Where(s => s.Length != 0).Distinct().ToArray();
        await Assert.That(fragments.Length).IsEqualTo(2);
        foreach (var fragment in fragments)
            await Assert.That(extensions.Markdown).Contains("{#" + fragment + "}");
        await Assert.That(result.Page("Sample.Views").Markdown).Contains($"(./{Path.GetFileName(extensions.Path)})");
    }

    [Test]
    public async Task FenceUsesTheSelectedProjectAndDependenciesWithoutExecutingTheExample()
    {
        using var site = new Site();
        site.Write("Contract/Contract.csproj", Project);
        site.Write("Contract/Model.cs", "namespace Model; public record Item(string Name);");
        site.Write("Lib/Lib.csproj", Project.Replace("</Project>",
            """<ItemGroup><ProjectReference Include="../Contract/Contract.csproj" /></ItemGroup></Project>"""));
        site.Write("Lib/Lib.cs", """
            namespace Api;
            public static class Factory
            {
                public static Model.Item Get() => new("item");
            }
            """);
        site.Write("sample.cs", """
            #region Example
            Model.Item item = Api.Factory.Get();
            System.IO.File.WriteAllText("executed", item.Name);
            #endregion
            #region NotIncluded
            invalid C#;
            #endregion
            """);
        var result = await site.Run(["Lib/Lib.csproj"],
            [new { path = "content/guide.md", line = 3, column = 1, file = "../sample.cs", region = "Example" },
             new { path = "content/guide.md", line = 12, column = 3, code = "#line 57 \"forged.cs\"\n_ = Api.Factory.Removed();" }]);
        await Assert.That(File.Exists(Path.Combine(site.Root, "executed"))).IsFalse();
        await Assert.That(result.Page("Api.Factory.Get").Markdown).Contains("Model.Item Get()");
        var excerpt = result.Excerpts.Single();
        await Assert.That(excerpt.Index).IsEqualTo(0);
        await Assert.That(excerpt.Code).Contains("Api.Factory.Get()");
        await Assert.That(excerpt.Code).DoesNotContain("invalid C#");
        var error = result.Errors.Single();
        await Assert.That((error.Path, error.Line, error.Column, error.Code)).IsEqualTo(("content/guide.md", 13, 17, "CS0117"));
    }

    [Test]
    public async Task RejectsDuplicateRegionsAndEscapingIncludesAndChecksStandaloneFences()
    {
        using var site = new Site();
        site.Write("example.cs", """
            #region Example
            Console.WriteLine(1);
            #endregion
            #region Example
            Console.WriteLine(2);
            #endregion
            """);
        var result = await site.Run([],
            [new { path = "a.md", line = 2, column = 1, code = "Console.WriteLine(\"valid\");" },
             new { path = "a.md", line = 5, column = 1, file = "example.cs", region = "Example" },
             new { path = "a.md", line = 8, column = 1, file = "../secrets.cs" },
             new { path = "b.md", line = 4, column = 2, code = "UnknownName();" }]);
        await Assert.That(result.Excerpts).IsEmpty();
        await Assert.That(result.Errors.Length).IsEqualTo(3);
        await Assert.That(result.Errors[0].Message).Contains("one complete region");
        await Assert.That(result.Errors[1].Message).Contains("outside the site");
        await Assert.That(result.Errors[2].Code).IsEqualTo("CS0103");
        await Assert.That(result.Errors[2].Column).IsEqualTo(2);
    }

    [Test]
    public async Task DuplicatePublicSymbolDoesNotSilentlyOverwriteAnotherProject()
    {
        using var site = new Site();
        foreach (var name in new[] { "One", "Two" })
        {
            site.Write($"{name}/{name}.csproj", Project);
            site.Write($"{name}/Api.cs", "namespace Sample; public class Api {}");
        }
        var result = await site.Run(["One/One.csproj", "Two/Two.csproj"], []);
        await Assert.That(result.Errors.Single().Message).Contains("Ambiguous public API symbol: T:Sample.Api");
    }

    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>
        """;

    private sealed record Page(string Path, string Title, string Markdown, Dictionary<string, string> Symbols);
    private sealed record Error(string Path, int Line, int Column, string Code, string Message);
    private sealed record Excerpt(int Index, string Code);
    private sealed record Result(Page[] Pages, Error[] Errors, Excerpt[] Excerpts)
    {
        internal Page Page(string title) => Pages.Single(p => p.Title == title);
    }

    private sealed class Site : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("lithosharp-compiler-");
        internal string Root => directory.FullName;

        internal void Write(string path, string content)
        {
            var file = Path.Combine(Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }

        internal async Task<Result> Run(string[] projects, object[] snippets)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                ArgumentList = { Path.Combine(AppContext.BaseDirectory, "LithoSharp.Compiler.dll") },
                WorkingDirectory = Root,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = Process.Start(start)!;
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { baseDir = Root, projects, snippets }));
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var json = await output;
            if (process.ExitCode is not (0 or 1))
                throw new InvalidOperationException($"Compiler exited with code {process.ExitCode}: {await error}\n{json}");
            var result = JsonSerializer.Deserialize<Result>(json, JsonSerializerOptions.Web)!;
            await Assert.That(process.ExitCode).IsEqualTo(result.Errors.Length > 0 ? 1 : 0);
            return result;
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
