using LithoSharp.Diagnostics;

namespace LithoSharp.Routing;

internal sealed partial class SiteRouteTable
{
    private static void AddInvalidRouteDiagnostics(
        IReadOnlyList<RouteRegistration> routes,
        IReadOnlyList<OutputReservation> reservations,
        ICollection<SiteDiagnostic> diagnostics)
    {
        foreach (var registration in routes)
        {
            try
            {
                var normalized = SiteRoute.NormalizeRelativeOutputPath(
                    registration.Route.RelativeOutputPath);
                if (!StringComparer.Ordinal.Equals(normalized, registration.Route.RelativeOutputPath)
                    || !IsSafePublicPath(registration.Route.PublicPath))
                {
                    AddInvalidRouteDiagnostic(
                        registration.Route.RelativeOutputPath,
                        registration.OwnerId,
                        registration.SourceLocation,
                        "The route is not canonical.");
                }
            }
            catch (Exception exception) when (exception is ArgumentException or UriFormatException)
            {
                AddInvalidRouteDiagnostic(
                    registration.Route.RelativeOutputPath,
                    registration.OwnerId,
                    registration.SourceLocation,
                    exception.Message);
            }
        }

        foreach (var reservation in reservations)
        {
            if (reservation.ErrorMessage is not null)
            {
                AddInvalidRouteDiagnostic(
                    reservation.OriginalPath,
                    reservation.OwnerId,
                    reservation.SourceLocation,
                    reservation.ErrorMessage);
            }
        }

        void AddInvalidRouteDiagnostic(
            string path,
            string ownerId,
            SiteSourceLocation? location,
            string reason) =>
            diagnostics.Add(new SiteDiagnostic(
                SiteRouteDiagnosticIds.InvalidRoute,
                SiteDiagnosticSeverity.Error,
                $"所有者 '{ownerId}' の出力パス '{path}' は無効です: {reason}",
                location));
    }

    private static void AddRouteCollisionDiagnostics(
        IReadOnlyList<RouteRegistration> routes,
        ICollection<SiteDiagnostic> diagnostics)
    {
        foreach (var group in routes.GroupBy(
                     route => route.Route.PublicPath,
                     StringComparer.Ordinal))
        {
            AddPairDiagnostics(group, (left, right) =>
            {
                var location = right.SourceLocation ?? left.SourceLocation;
                diagnostics.Add(Collision(
                    SiteRouteDiagnosticIds.DuplicatePublicPath,
                    $"公開パス '{left.Route.PublicPath}' は所有者 '{left.OwnerId}' と '{right.OwnerId}' で重複しています。",
                    location));
            });
        }

        var outputRoutes = routes.Where(route => route.ClaimsOutput).ToArray();
        foreach (var group in outputRoutes.GroupBy(
                     route => route.Route.RelativeOutputPath,
                     StringComparer.Ordinal))
        {
            AddPairDiagnostics(group, (left, right) =>
            {
                diagnostics.Add(Collision(
                    SiteRouteDiagnosticIds.DuplicateOutputPath,
                    $"出力パス '{left.Route.RelativeOutputPath}' は所有者 '{left.OwnerId}' と '{right.OwnerId}' で重複しています。",
                    right.SourceLocation ?? left.SourceLocation));
            });
        }

        foreach (var group in outputRoutes.GroupBy(
                     route => route.Route.RelativeOutputPath,
                     StringComparer.OrdinalIgnoreCase))
        {
            AddPairDiagnostics(group, (left, right) =>
            {
                if (!StringComparer.Ordinal.Equals(
                        left.Route.RelativeOutputPath,
                        right.Route.RelativeOutputPath))
                {
                    diagnostics.Add(Collision(
                        SiteRouteDiagnosticIds.OutputPathCaseCollision,
                        $"出力パス '{left.Route.RelativeOutputPath}' と '{right.Route.RelativeOutputPath}' は大文字と小文字だけが異なります。",
                        right.SourceLocation ?? left.SourceLocation));
                }
            });
        }
    }

    private static void AddReservationCollisionDiagnostics(
        IReadOnlyList<RouteRegistration> routes,
        IReadOnlyList<OutputReservation> reservations,
        ICollection<SiteDiagnostic> diagnostics)
    {
        var validReservations = reservations
            .Where(reservation => reservation.NormalizedPath is not null)
            .ToArray();
        var outputRoutesByPath = routes
            .Where(route => route.ClaimsOutput)
            .GroupBy(
                route => route.Route.RelativeOutputPath,
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);

        foreach (var reservation in validReservations)
        {
            if (!outputRoutesByPath.TryGetValue(reservation.NormalizedPath!, out var matchingRoutes))
            {
                continue;
            }

            foreach (var route in matchingRoutes)
            {
                if (!StringComparer.Ordinal.Equals(reservation.OwnerId, route.OwnerId))
                {
                    diagnostics.Add(Collision(
                        SiteRouteDiagnosticIds.ReservedOutputPathCollision,
                        $"予約済み出力パス '{reservation.NormalizedPath}' の所有者 '{reservation.OwnerId}' とルート所有者 '{route.OwnerId}' が競合しています。",
                        route.SourceLocation ?? reservation.SourceLocation));
                }
            }
        }

        foreach (var group in validReservations.GroupBy(
                     reservation => reservation.NormalizedPath!,
                     StringComparer.OrdinalIgnoreCase))
        {
            AddPairDiagnostics(group, (reservation, other) =>
            {
                if (!StringComparer.Ordinal.Equals(reservation.OwnerId, other.OwnerId)
                    && reservation.NormalizedPath is not null)
                {
                    diagnostics.Add(Collision(
                        SiteRouteDiagnosticIds.ReservedOutputPathCollision,
                        $"出力パス '{reservation.NormalizedPath}' は所有者 '{reservation.OwnerId}' と '{other.OwnerId}' に予約されています。",
                        other.SourceLocation ?? reservation.SourceLocation));
                }
            });
        }
    }

    private static void AddOutputPathAncestorConflictDiagnostics(
        IReadOnlyList<RouteRegistration> routes,
        IReadOnlyList<OutputReservation> reservations,
        ICollection<SiteDiagnostic> diagnostics)
    {
        var claims = routes
            .Where(route => route.ClaimsOutput)
            .Select(route => new OutputClaim(
                route.Route.RelativeOutputPath,
                route.OwnerId,
                route.SourceLocation))
            .Concat(reservations
                .Where(reservation => reservation.NormalizedPath is not null)
                .Select(reservation => new OutputClaim(
                    reservation.NormalizedPath!,
                    reservation.OwnerId,
                    reservation.SourceLocation)))
            .OrderBy(claim => claim.Path, StringComparer.Ordinal)
            .ThenBy(claim => claim.OwnerId, StringComparer.Ordinal)
            .ThenBy(claim => claim.SourceLocation?.FilePath, StringComparer.Ordinal)
            .ThenBy(claim => claim.SourceLocation?.Line)
            .ThenBy(claim => claim.SourceLocation?.Column)
            .DistinctBy(claim => new OutputClaimIdentity(claim.Path, claim.OwnerId))
            .ToArray();
        var claimsByPath = claims
            .GroupBy(claim => claim.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);

        foreach (var descendant in claims)
        {
            foreach (var ancestorPath in EnumerateAncestorPaths(descendant.Path))
            {
                if (!claimsByPath.TryGetValue(ancestorPath, out var ancestors))
                {
                    continue;
                }

                foreach (var ancestor in ancestors)
                {
                    diagnostics.Add(Collision(
                        SiteRouteDiagnosticIds.OutputPathAncestorConflict,
                        $"出力パス '{ancestor.Path}' の所有者 '{ancestor.OwnerId}' と子出力パス '{descendant.Path}' の所有者 '{descendant.OwnerId}' は、ファイルとディレクトリとして共存できません。",
                        descendant.SourceLocation ?? ancestor.SourceLocation));
                }
            }
        }
    }

    private static IEnumerable<string> EnumerateAncestorPaths(string path)
    {
        for (var index = path.IndexOf('/'); index >= 0; index = path.IndexOf('/', index + 1))
        {
            yield return path[..index];
        }
    }

    private static void AddPairDiagnostics<T>(
        IEnumerable<T> values,
        Action<T, T> addDiagnostic)
    {
        var items = values.ToArray();
        for (var leftIndex = 0; leftIndex < items.Length; leftIndex++)
        {
            for (var rightIndex = leftIndex + 1; rightIndex < items.Length; rightIndex++)
            {
                addDiagnostic(items[leftIndex], items[rightIndex]);
            }
        }
    }

    private static SiteDiagnostic Collision(
        string id,
        string message,
        SiteSourceLocation? location) =>
        new(id, SiteDiagnosticSeverity.Error, message, location);
}
