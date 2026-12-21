namespace LithoSharp;

/// <summary>Creates a site definition shared by library callers and the command-line tool.</summary>
public interface ISiteFactory
{
    /// <summary>Loads the site's settings, content, and rendering options.</summary>
    /// <param name="context">The directory containing the site project.</param>
    /// <param name="cancellationToken">Cancels content loading.</param>
    /// <returns>The site to generate.</returns>
    Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default);
}

/// <summary>Identifies the source directory of a site project.</summary>
public sealed record SiteFactoryContext
{
    /// <summary>Creates a context with an absolute project directory.</summary>
    /// <param name="ProjectDirectory">The project directory, independent of the tool's executable directory.</param>
    /// <exception cref="ArgumentException">The path is blank or invalid.</exception>
    public SiteFactoryContext(string ProjectDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ProjectDirectory);
        this.ProjectDirectory = Path.GetFullPath(ProjectDirectory);
    }

    /// <summary>Gets the absolute project directory.</summary>
    public string ProjectDirectory { get; }
}
