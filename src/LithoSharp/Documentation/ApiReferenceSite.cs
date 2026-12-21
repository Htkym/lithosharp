using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Internal;
using LithoSharp.Pages;
using LithoSharp.Routing;

namespace LithoSharp.Documentation;

/// <summary>A documented API identity, including overload and generic XML IDs. Equality uses the five positional values; use <see cref="ApiReferenceSite.Compare"/> to compare symbol facts.</summary>
internal sealed record ApiMember(string Id, string Title, string Summary, string BodyHtml, bool Deprecated = false)
{
    /// <summary>Explicit symbol facts, or null when the input supplies documentation only.</summary>
    public ApiSymbol? Symbol { get; init; }
    /// <summary>The explicit assembly identity, when a symbol source was registered.</summary>
    public string? AssemblyName { get; init; }
    internal string? DocumentationContent { get; init; }
    internal string? ContractContent { get; init; }
    internal string? ObsoleteContent { get; init; }
    internal string? ParsedBodyHtml { get; init; }
    /// <summary>Compares the original documented values independently of symbol source objects and internal comparison data.</summary>
    public bool Equals(ApiMember? other) => other is not null && Id == other.Id && Title == other.Title && Summary == other.Summary
        && BodyHtml == other.BodyHtml && Deprecated == other.Deprecated;
    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, Title, Summary, BodyHtml, Deprecated);
}
/// <summary>A change between two explicitly selected API snapshots.</summary>
/// <param name="Id">The exact API identity.</param>
/// <param name="Kind">One of added, removed, signature, visibility, deprecated, obsolete, documentation or symbol-information. A category alone does not assert that a change is breaking.</param>
internal sealed record ApiChange(string Id, string Kind);
/// <summary>An API input with the same identity and route dimensions as documentation.</summary>
internal sealed record ApiReferenceInput(string Collection, DocumentVariant Variant, string FilePath);

/// <summary>XML comments and OpenAPI providers using typed pages and the common output transaction.</summary>
internal sealed partial class ApiReferenceSite
{
    /// <summary>Separates additions/removals, signatures, visibility, obsolete information and documentation changes.</summary>
    public static IReadOnlyList<ApiChange> Compare(IEnumerable<ApiMember> previous, IEnumerable<ApiMember> current)
    {
        var before = previous.ToDictionary(member => member.Id, StringComparer.Ordinal);
        var after = current.ToDictionary(member => member.Id, StringComparer.Ordinal);
        var changes = new List<ApiChange>();
        foreach (var id in before.Keys.Union(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!before.TryGetValue(id, out var oldMember))
                changes.Add(new(id, "added"));
            else if (!after.TryGetValue(id, out var newMember))
                changes.Add(new(id, "removed"));
            else
            {
                var oldSymbol = oldMember.Symbol;
                var newSymbol = newMember.Symbol;
                if ((oldSymbol is null) != (newSymbol is null)
                    || (oldMember.ContractContent is null) != (newMember.ContractContent is null)
                    || (oldSymbol is not null && newSymbol is not null && (oldSymbol.ReturnType is null) != (newSymbol.ReturnType is null)))
                    changes.Add(new(id, "symbol-information"));
                if (oldSymbol is not null && newSymbol is not null)
                {
                    if (oldSymbol.Signature != newSymbol.Signature || (oldSymbol.ReturnType is not null && newSymbol.ReturnType is not null && oldSymbol.ReturnType != newSymbol.ReturnType)
                        || !oldSymbol.Parameters.Select(parameter => (parameter.Name, parameter.Type)).SequenceEqual(newSymbol.Parameters.Select(parameter => (parameter.Name, parameter.Type)))
                        || !oldSymbol.GenericConstraints.SequenceEqual(newSymbol.GenericConstraints, StringComparer.Ordinal)
                        || !oldSymbol.Inheritance.SequenceEqual(newSymbol.Inheritance, StringComparer.Ordinal))
                        changes.Add(new(id, "signature"));
                    if (oldSymbol.Visibility != newSymbol.Visibility)
                        changes.Add(new(id, "visibility"));
                }
                if (oldMember.ContractContent is not null && newMember.ContractContent is not null && oldMember.ContractContent != newMember.ContractContent)
                    changes.Add(new(id, "signature"));
                if (oldMember.Deprecated != newMember.Deprecated
                    || (oldSymbol is not null && newSymbol is not null && oldSymbol.ObsoleteMessage != newSymbol.ObsoleteMessage)
                    || (oldMember.ObsoleteContent is not null && newMember.ObsoleteContent is not null && oldMember.ObsoleteContent != newMember.ObsoleteContent))
                    changes.Add(new(id, !oldMember.Deprecated && newMember.Deprecated ? "deprecated" : "obsolete"));
                if (oldMember.Title != newMember.Title || oldMember.Summary != newMember.Summary
                    || (oldMember.DocumentationContent is not null && newMember.DocumentationContent is not null
                        && oldMember.BodyHtml == oldMember.ParsedBodyHtml && newMember.BodyHtml == newMember.ParsedBodyHtml
                        ? oldMember.DocumentationContent != newMember.DocumentationContent : oldMember.BodyHtml != newMember.BodyHtml))
                    changes.Add(new(id, "documentation"));
            }
        }
        return changes;
    }
    /// <summary>A stable output route derived from the exact XML or OpenAPI identity.</summary>
    public static SiteRoute RouteFor(string prefix, string id, string? baseUrl = null) => SiteRoute.ForDirectoryIndex(prefix.Trim('/') + "/" +
        UnsafeRouteCharacterRegex().Replace(id.Split('(')[0], "-") + "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..12], baseUrl);

    [GeneratedRegex(@"[^\p{L}\p{N}_.-]")]
    private static partial Regex UnsafeRouteCharacterRegex();

}

internal static partial class DocumentationVerification
{
    /// <summary>Builds XML documentation for a trusted csproj or solution and returns its generated XML files.</summary>
    public static async Task<IReadOnlyList<string>> BuildApiAsync(string projectOrSolution, CancellationToken cancellationToken = default)
    {
        var path = Path.GetFullPath(projectOrSolution);
        if (Path.GetExtension(path) is not (".csproj" or ".sln" or ".slnx"))
            throw new ArgumentException("A project or solution is required.");
        await RunAsync(path, ["build", path, "--no-restore", "-p:GenerateDocumentationFile=true"], cancellationToken).ConfigureAwait(false);
        return Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.xml", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Where(file => file.Split(Path.DirectorySeparatorChar).Contains("bin") && File.Exists(Path.ChangeExtension(file, ".dll"))).Order(StringComparer.Ordinal).ToArray();
    }
    /// <summary>Runs the existing tests of a trusted project with no implicit dependency restore.</summary>
    public static Task VerifyExamplesAsync(string project, CancellationToken cancellationToken = default) => RunAsync(Path.GetFullPath(project), ["test", "--project", Path.GetFullPath(project), "--no-restore"], cancellationToken);
    private static async Task RunAsync(string path, string[] arguments, CancellationToken cancellationToken)
    {
        var result = await RunCommandAsync(path, arguments, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new IOException("Documentation verification failed with exit code " + result.ExitCode + ". Run the same project command directly for diagnostics.");
    }

    internal sealed record CommandResult(int ExitCode, string Output, string Error);

    internal static async Task<CommandResult> RunCommandAsync(string path, string[] arguments, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Documentation verification input does not exist.", path);
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(path)!,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        ChildProcess.Configure(start);
        using var process = Process.Start(start) ?? throw new IOException("Cannot start dotnet.");
        using var outputDrain = ChildProcess.CreateOutputDrain();
        var outputToken = outputDrain?.Token ?? CancellationToken.None;
        var output = ChildProcess.CaptureOutputAsync(process.StandardOutput, outputToken, 16384);
        var error = ChildProcess.CaptureOutputAsync(process.StandardError, outputToken, 16384);
        try
        {
            await ChildProcess.WaitForExitOrKillTreeAsync(process, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await ChildProcess.FinishOutputAsync(outputDrain, Task.WhenAll(output, error)).ConfigureAwait(false);
        }
        return new CommandResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }
}
