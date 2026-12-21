using LithoSharp.Build;
using LithoSharp.Diagnostics;
using LithoSharp.Quality;
using LithoSharp.Routing;

namespace LithoSharp.Testing;

#pragma warning disable RS0026 // Factory/context and definition overloads have disjoint required argument types.

/// <summary>Generates a site in an isolated temporary directory and checks its outputs.</summary>
/// <remarks>Dispose the host to remove its output, caches, and ownership files. Source files are never copied or deleted.</remarks>
public sealed class SiteTestHost : IAsyncDisposable
{
    private readonly string root;
    private bool disposed;
    private SiteTestHost(string root)
    {
        this.root = root;
        OutputDirectory = Path.Combine(root, "output");
    }

    /// <summary>Gets the temporary output directory. It is removed on disposal.</summary>
    public string OutputDirectory { get; }
    /// <summary>Gets the generation result, or null when structured validation failed.</summary>
    public SiteGenerationResult? Result { get; private set; }
    /// <summary>Gets generation or validation diagnostics.</summary>
    public IReadOnlyList<SiteDiagnostic> Diagnostics { get; private set; } = [];
    /// <summary>Gets whether generation committed successfully.</summary>
    public bool Succeeded => Result is not null;

    /// <summary>Loads and generates a factory's site using the supplied source context.</summary>
    /// <exception cref="ArgumentNullException">Factory or context is null.</exception>
    /// <exception cref="InvalidOperationException">The factory returns null.</exception>
    /// <remarks>Factory, renderer, I/O, and cancellation exceptions propagate. Only structured generation validation is captured.</remarks>
    public static async Task<SiteTestHost> CreateAsync(ISiteFactory factory, SiteFactoryContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        var definition = await factory.CreateAsync(context, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The site factory returned null.");
        return await GenerateAsync(definition, context.ProjectDirectory, cancellationToken).ConfigureAwait(false);
    }

    public static Task<SiteTestHost> CreateAsync(DocsSite definition, CancellationToken cancellationToken = default) =>
        GenerateAsync(definition, Directory.GetCurrentDirectory(), cancellationToken);

    private static async Task<SiteTestHost> GenerateAsync(DocsSite definition, string project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        cancellationToken.ThrowIfCancellationRequested();
        var host = new SiteTestHost(Directory.CreateTempSubdirectory("lithosharp-test-").FullName);
        try
        {
            var request = new BuildRequest(Path.Combine(project, "lithosharp.json"), host.OutputDirectory,
                Path.Combine(host.root, ".lithosharp"), Definition: definition);
            var result = await new SiteBuild(mdx: definition.Renderer).RunAsync(request, cancellationToken).ConfigureAwait(false);
            var routes = result.Files.Select(name => name == "index.html" || name.EndsWith("/index.html", StringComparison.Ordinal)
                ? SiteRoute.ForDirectoryIndex(name[..^10], definition.Site.BaseUrl)
                : SiteRoute.ForFile(name, definition.Site.BaseUrl)).ToArray();
            host.Result = new SiteGenerationResult(host.OutputDirectory,
                routes.Count(r => r.RelativeOutputPath.EndsWith(".html", StringComparison.Ordinal)), result.Files)
                { Routes = routes };
            host.Diagnostics = result.Warnings.Select(w => new SiteDiagnostic("LMD101", SiteDiagnosticSeverity.Warning, w)).ToArray();
            return host;
        }
        catch (InvalidDataException error)
        {
            host.Diagnostics = [new SiteDiagnostic("LMD", SiteDiagnosticSeverity.Error, error.Message)];
            return host;
        }
        catch
        {
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Asserts that generation succeeded, including any configured quality threshold.</summary>
    /// <exception cref="SiteTestException">Generation failed.</exception>
    /// <exception cref="ObjectDisposedException">The host has been disposed.</exception>
    public void AssertSucceeded()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!Succeeded)
            throw new SiteTestException("Site generation failed: " + string.Join(Environment.NewLine, Diagnostics.Select(d => $"{d.Id}: {d.Message}")));
    }

    /// <summary>Asserts an exact public path, optionally checking its relative output path.</summary>
    /// <exception cref="SiteTestException">Generation failed or the route does not match.</exception>
    /// <exception cref="ArgumentException">The public path is blank.</exception>
    public SiteRoute AssertRoute(string publicPath, string? relativeOutputPath = null)
    {
        AssertSucceeded();
        ArgumentException.ThrowIfNullOrWhiteSpace(publicPath);
        var route = Result!.Routes.FirstOrDefault(route => route.PublicPath == publicPath);
        if (route is null || (relativeOutputPath is not null && route.RelativeOutputPath != relativeOutputPath))
            throw new SiteTestException($"Expected route '{publicPath}' with output '{relativeOutputPath ?? "any"}'.");
        return route;
    }

    /// <summary>Asserts that no generated route has the exact public path.</summary>
    /// <exception cref="SiteTestException">Generation failed or the route exists.</exception>
    /// <exception cref="ArgumentException">The public path is blank.</exception>
    public void AssertNoRoute(string publicPath)
    {
        AssertSucceeded();
        ArgumentException.ThrowIfNullOrWhiteSpace(publicPath);
        if (Result!.Routes.Any(route => route.PublicPath == publicPath))
            throw new SiteTestException($"Unexpected route '{publicPath}'.");
    }

    /// <summary>Asserts that a declared artifact exists as a regular contained file, returning its absolute path.</summary>
    /// <exception cref="SiteTestException">Generation failed or the artifact is undeclared or missing.</exception>
    /// <exception cref="ArgumentException">The relative output path is invalid.</exception>
    /// <exception cref="InvalidOperationException">The artifact crosses a link or escapes the output directory.</exception>
    public string AssertArtifact(string relativeOutputPath)
    {
        var path = ArtifactPath(relativeOutputPath);
        var normalized = SiteRoute.NormalizeRelativeOutputPath(relativeOutputPath);
        if (!Result!.Routes.Any(route => route.RelativeOutputPath == normalized) || !File.Exists(path))
            throw new SiteTestException($"Expected generated artifact '{relativeOutputPath}'.");
        using var stream = BuildInputFingerprint.OpenVerifiedContainedRead(OutputDirectory, path);
        return path;
    }

    /// <summary>Asserts that a path is neither declared nor present in the output directory.</summary>
    /// <exception cref="SiteTestException">Generation failed or the artifact exists.</exception>
    /// <exception cref="ArgumentException">The relative output path is invalid.</exception>
    /// <exception cref="InvalidOperationException">The path crosses a link or escapes the output directory.</exception>
    public void AssertNoArtifact(string relativeOutputPath)
    {
        var path = ArtifactPath(relativeOutputPath);
        var normalized = SiteRoute.NormalizeRelativeOutputPath(relativeOutputPath);
        if (Result!.Routes.Any(route => route.RelativeOutputPath == normalized) || Path.Exists(path))
            throw new SiteTestException($"Unexpected artifact '{relativeOutputPath}'.");
    }

    /// <summary>Returns the first diagnostic matching an ID and optional severity and ordinal message substring.</summary>
    /// <exception cref="SiteTestException">No diagnostic matches.</exception>
    /// <exception cref="ArgumentException">The ID is blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The severity is undefined.</exception>
    public SiteDiagnostic AssertDiagnostic(string id, SiteDiagnosticSeverity? severity = null, string? messageContains = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (severity is not null && !Enum.IsDefined(severity.Value))
            throw new ArgumentOutOfRangeException(nameof(severity));
        return Diagnostics.FirstOrDefault(d => d.Id == id && (severity is null || d.Severity == severity)
            && (messageContains is null || d.Message.Contains(messageContains, StringComparison.Ordinal)))
            ?? throw new SiteTestException($"Expected diagnostic '{id}'.");
    }

    /// <summary>Asserts that no diagnostics meet or exceed the minimum severity.</summary>
    /// <exception cref="SiteTestException">A diagnostic meets the threshold.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The severity is undefined.</exception>
    public void AssertNoDiagnostics(SiteDiagnosticSeverity minimumSeverity = SiteDiagnosticSeverity.Warning)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!Enum.IsDefined(minimumSeverity))
            throw new ArgumentOutOfRangeException(nameof(minimumSeverity));
        var unexpected = Diagnostics.Where(d => d.Severity >= minimumSeverity).ToArray();
        if (unexpected.Length != 0)
            throw new SiteTestException(string.Join(Environment.NewLine, unexpected.Select(d => $"{d.Id}: {d.Message}")));
    }

    /// <summary>Opens the HTML artifact for an exact public route without running scripts or network requests.</summary>
    /// <exception cref="SiteTestException">The route or artifact is missing, or does not name HTML.</exception>
    /// <exception cref="InvalidOperationException">The path crosses a link or escapes the output directory.</exception>
    public async Task<SiteTestDocument> OpenPageAsync(string publicPath, CancellationToken cancellationToken = default)
    {
        var route = AssertRoute(publicPath);
        if (!route.RelativeOutputPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            throw new SiteTestException($"Route '{publicPath}' is not an HTML page.");
        var path = AssertArtifact(route.RelativeOutputPath);
        await using var stream = BuildInputFingerprint.OpenVerifiedContainedRead(OutputDirectory, path, asynchronous: true);
        using var reader = new StreamReader(stream);
        var document = SiteTestDocument.Parse(await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
        document.Route = route;
        return document;
    }

    /// <summary>Removes this host's temporary tree. Repeated disposal is harmless.</summary>
    /// <exception cref="InvalidOperationException">A temporary path has been replaced by a symbolic link or junction.</exception>
    /// <remarks>Rejects linked paths before deleting. The tree is retained if cleanup fails so it can be inspected.</remarks>
    public ValueTask DisposeAsync()
    {
        if (disposed)
            return ValueTask.CompletedTask;
        SiteGenerator.EnsureContainedPathHasNoNameSurrogateReparsePoints(root, root);
        if (Directory.Exists(root))
        {
            DeleteTree(root);
        }
        disposed = true;
        return ValueTask.CompletedTask;
    }

    private string ArtifactPath(string relativeOutputPath)
    {
        AssertSucceeded();
        var path = Path.Combine(OutputDirectory, SiteRoute.NormalizeRelativeOutputPath(relativeOutputPath));
        SiteGenerator.EnsureContainedPathHasNoNameSurrogateReparsePoints(root, path);
        return path;
    }

    private void DeleteTree(string directory)
    {
        SiteGenerator.EnsureContainedPathHasNoNameSurrogateReparsePoints(root, directory);
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            SiteGenerator.EnsureContainedPathHasNoNameSurrogateReparsePoints(root, entry);
            if (Directory.Exists(entry))
                DeleteTree(entry);
            else
                File.Delete(entry);
        }
        SiteGenerator.EnsureContainedPathHasNoNameSurrogateReparsePoints(root, directory);
        Directory.Delete(directory);
    }
}
