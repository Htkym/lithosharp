using LithoSharp.Diagnostics;

namespace LithoSharp.Routing;

internal sealed partial class SiteRouteTable
{
    private readonly List<RouteRegistration> _routes = [];
    private readonly List<OutputReservation> _reservations = [];
    private readonly List<SiteDiagnostic> _diagnostics = [];

    public SiteRouteTable()
    {
    }

    internal SiteRouteTable Copy()
    {
        var copy = new SiteRouteTable();
        copy._routes.AddRange(_routes);
        copy._reservations.AddRange(_reservations);
        copy._diagnostics.AddRange(_diagnostics);
        return copy;
    }

    public void Register(
        SiteRoute route,
        string ownerId,
        SiteSourceLocation? sourceLocation = null)
    {
        AddRoute(route, ownerId, sourceLocation, claimsOutput: true);
    }

    internal void RegisterPublicRoute(
        SiteRoute route,
        string ownerId,
        SiteSourceLocation? sourceLocation = null)
    {
        AddRoute(route, ownerId, sourceLocation, claimsOutput: false);
    }

    internal void RegisterInvalidRoute(
        string path,
        string ownerId,
        Exception failure,
        SiteSourceLocation? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(failure);
        ValidateOwnerId(ownerId);
        _reservations.Add(new OutputReservation(
            path,
            NormalizedPath: null,
            ownerId,
            sourceLocation,
            $"{failure.GetType().Name}: {failure.Message}"));
    }

    internal void RegisterDiagnostic(SiteDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        _diagnostics.Add(diagnostic);
    }

    public void ReserveOutputPath(
        string relativeOutputPath,
        string ownerId,
        SiteSourceLocation? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(relativeOutputPath);
        ValidateOwnerId(ownerId);

        try
        {
            var normalizedPath = SiteRoute.NormalizeRelativeOutputPath(relativeOutputPath);
            _reservations.Add(new OutputReservation(
                relativeOutputPath,
                normalizedPath,
                ownerId,
                sourceLocation,
                ErrorMessage: null));
        }
        catch (Exception exception) when (exception is ArgumentException or UriFormatException)
        {
            _reservations.Add(new OutputReservation(
                relativeOutputPath,
                NormalizedPath: null,
                ownerId,
                sourceLocation,
                exception.Message));
        }
    }

    public SiteRouteValidationResult Validate()
    {
        var diagnostics = new List<SiteDiagnostic>(_diagnostics);
        var routes = _routes
            .OrderBy(registration => registration.Route.PublicPath, StringComparer.Ordinal)
            .ThenBy(registration => registration.Route.RelativeOutputPath, StringComparer.Ordinal)
            .ThenBy(registration => registration.OwnerId, StringComparer.Ordinal)
            .ThenBy(registration => registration.SourceLocation?.FilePath, StringComparer.Ordinal)
            .ThenBy(registration => registration.SourceLocation?.Line)
            .ThenBy(registration => registration.SourceLocation?.Column)
            .GroupBy(registration => new RouteClaimIdentity(
                registration.Route.PublicPath,
                registration.Route.RelativeOutputPath,
                registration.OwnerId))
            .Select(group =>
            {
                var first = group.First();
                return first with
                {
                    SourceLocation = group
                        .Select(registration => registration.SourceLocation)
                        .FirstOrDefault(location => location is not null),
                    ClaimsOutput = group.Any(registration => registration.ClaimsOutput),
                };
            })
            .ToArray();
        var reservations = _reservations
            .OrderBy(reservation => reservation.NormalizedPath ?? reservation.OriginalPath, StringComparer.Ordinal)
            .ThenBy(reservation => reservation.OwnerId, StringComparer.Ordinal)
            .ThenBy(reservation => reservation.SourceLocation?.FilePath, StringComparer.Ordinal)
            .ThenBy(reservation => reservation.SourceLocation?.Line)
            .ThenBy(reservation => reservation.SourceLocation?.Column)
            .DistinctBy(reservation => new ReservationClaimIdentity(
                reservation.NormalizedPath,
                reservation.NormalizedPath is null ? reservation.OriginalPath : null,
                reservation.OwnerId))
            .ToArray();

        AddInvalidRouteDiagnostics(routes, reservations, diagnostics);
        AddRouteCollisionDiagnostics(routes, diagnostics);
        AddReservationCollisionDiagnostics(routes, reservations, diagnostics);
        AddOutputPathAncestorConflictDiagnostics(routes, reservations, diagnostics);

        var orderedDiagnostics = diagnostics
            .OrderBy(diagnostic => diagnostic.Id, StringComparer.Ordinal)
            .ThenBy(diagnostic => diagnostic.Message, StringComparer.Ordinal)
            .ThenBy(diagnostic => diagnostic.Location?.FilePath, StringComparer.Ordinal)
            .ThenBy(diagnostic => diagnostic.Location?.Line)
            .ThenBy(diagnostic => diagnostic.Location?.Column)
            .ToArray();
        return new SiteRouteValidationResult(orderedDiagnostics);
    }

    public SiteRouteValidationResult ValidateOrThrow()
    {
        var result = Validate();
        if (!result.IsValid)
        {
            throw new SiteRouteValidationException(result.Diagnostics);
        }

        return result;
    }
}
