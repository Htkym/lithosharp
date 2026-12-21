using LithoSharp.Build;
using LithoSharp.Diagnostics;
using LithoSharp.Inspection;
using LithoSharp.Routing;

namespace LithoSharp;

public sealed partial class SiteGenerator
{
    private static async Task<(IReadOnlyList<SiteCatalogPreparation?> Catalogs, SitePreflightReport Report)>
        InspectGenerationCatalogsAsync(SiteBuildContext context, SiteRouteTable routes, CancellationToken cancellationToken)
    {
        var catalogs = new List<SiteCatalogPreparation?>();
        var diagnostics = new List<SiteDiagnostic>();
        var deferred = new List<string> { "The catalog phase does not inspect final HTML, template-owned output or compiled assets." };
        if (context.Options.Extensions.Count == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (catalogs, new("trusted-catalog", "catalog", diagnostics, deferred));
        }
        // Inspection owner IDs belong to the declared catalog. A third-party
        // inspector need not use Core's internal prepared-content identity.
        routes = routes.Copy();
        var collections = context.Options.ContentCollections.ToList();
        foreach (var extension in context.Options.Extensions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(extension);
            SiteCatalogPreparation? snapshot = null;
            SiteCatalogPreflightContribution? contribution = null;
            if (extension is ISiteCatalogPreparationExtension participant)
            {
                snapshot = await participant.InspectForGenerationAsync(context, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("A catalog inspector returned no snapshot.");
                contribution = snapshot.Contribution;
                deferred.AddRange(snapshot.DeferredReasons);
                collections.AddRange(snapshot.ContentCollections);
                ValidateContentCollectionIds(collections);
            }
            else if (extension is ISiteCatalogPreflightExtension inspector)
            {
                contribution = await inspector.InspectCatalogAsync(context, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("A catalog inspector returned no contribution.");
                deferred.Add($"Extension '{extension.GetType().FullName}' has no catalog snapshot handoff; its preparation is checked again after acquisition.");
            }
            else
                deferred.Add($"Extension '{extension.GetType().FullName}' has no nonrendering catalog inspector; its preparation remains Deferred.");
            catalogs.Add(snapshot);
            cancellationToken.ThrowIfCancellationRequested();
            if (contribution is null)
                continue;
            snapshot?.ThrowIfSourceFailed();
            diagnostics.AddRange(contribution.Diagnostics);
            new SitePreflightReport("trusted-catalog", "catalog", diagnostics, deferred).ThrowIfFailed();
            foreach (var claim in contribution.Routes)
                routes.Register(claim.Route, claim.OwnerId, claim.Location);
            routes.ValidateOrThrow();
        }
        // Detect changes caused by a later inspector before *any* prepare hook.
        foreach (var snapshot in catalogs)
            if (snapshot is not null)
                await snapshot.ValidateInputsAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return (catalogs, new("trusted-catalog", "catalog", diagnostics, deferred));
    }
}
