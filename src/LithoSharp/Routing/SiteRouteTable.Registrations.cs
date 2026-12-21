using LithoSharp.Diagnostics;

namespace LithoSharp.Routing;

internal sealed partial class SiteRouteTable
{
    private static bool IsSafePublicPath(string publicPath) =>
        publicPath.Length > 0
        && publicPath[0] == '/'
        && !publicPath.Contains('\\')
        && publicPath.IndexOfAny(['?', '#']) < 0
        && !publicPath.Any(char.IsControl);

    private static void ValidateOwnerId(string ownerId)
    {
        ArgumentNullException.ThrowIfNull(ownerId);
        if (string.IsNullOrWhiteSpace(ownerId))
        {
            throw new ArgumentException("A route owner identifier must not be empty.", nameof(ownerId));
        }
    }

    private void AddRoute(
        SiteRoute route,
        string ownerId,
        SiteSourceLocation? sourceLocation,
        bool claimsOutput)
    {
        ArgumentNullException.ThrowIfNull(route);
        ValidateOwnerId(ownerId);
        _routes.Add(new RouteRegistration(route, ownerId, sourceLocation, claimsOutput));
    }

    private sealed record RouteRegistration(
        SiteRoute Route,
        string OwnerId,
        SiteSourceLocation? SourceLocation,
        bool ClaimsOutput);

    private sealed record OutputReservation(
        string OriginalPath,
        string? NormalizedPath,
        string OwnerId,
        SiteSourceLocation? SourceLocation,
        string? ErrorMessage);

    private sealed record OutputClaim(
        string Path,
        string OwnerId,
        SiteSourceLocation? SourceLocation);

    private readonly record struct RouteClaimIdentity(
        string PublicPath,
        string RelativeOutputPath,
        string OwnerId);

    private readonly record struct ReservationClaimIdentity(
        string? NormalizedPath,
        string? InvalidOriginalPath,
        string OwnerId);

    private readonly record struct OutputClaimIdentity(string Path, string OwnerId);
}
