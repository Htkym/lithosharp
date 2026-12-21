using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace LithoSharp.Routing;

/// <summary>Pairs the normalized public URL path with its slash-separated, output-root-relative file path.</summary>
#if NETSTANDARD2_0
internal sealed partial class SiteRoute : IEquatable<SiteRoute>
#else
public sealed partial class SiteRoute : IEquatable<SiteRoute>
#endif
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly char[] SlashSeparator = ['/'];
    private static readonly char[] DotSeparator = ['.'];

    private SiteRoute(string publicPath, string relativeOutputPath)
    {
        PublicPath = publicPath;
        RelativeOutputPath = relativeOutputPath;
    }

    public string PublicPath { get; }

    public string RelativeOutputPath { get; }

    /// <summary>Requires a safe relative file URL; a null base URL uses the site root.</summary>
    public static SiteRoute ForFile(string relativePath, string? baseUrl = null)
    {
        if (relativePath is null)
            throw new ArgumentNullException(nameof(relativePath));

        if (relativePath.Length == 0)
        {
            throw new ArgumentException("A file route must not be empty.", nameof(relativePath));
        }

        if (IsOnlySeparators(relativePath))
        {
            throw new ArgumentException("A file route must name a relative file.", nameof(relativePath));
        }

        if (EndsWithSeparator(relativePath))
        {
            throw new ArgumentException("A file route must not end with a separator.", nameof(relativePath));
        }

        var route = NormalizeRelativePath(relativePath, nameof(relativePath));
        var basePath = NormalizeBaseUrlPath(baseUrl);
        return new SiteRoute(
            BuildPublicPath(basePath, route.EncodedPath, trailingSlash: false),
            route.OutputPath);
    }

    /// <summary>Uses a trailing-slash URL and index.html output; an empty path or slash denotes the site root. A null base URL uses the site root.</summary>
    public static SiteRoute ForDirectoryIndex(string relativePath, string? baseUrl = null)
    {
        if (relativePath is null)
            throw new ArgumentNullException(nameof(relativePath));

        var isRoot = relativePath.Length == 0 || IsOnlySeparators(relativePath);
        var route = isRoot
            ? NormalizedPath.Empty
            : NormalizeRelativePath(relativePath, nameof(relativePath));
        var basePath = NormalizeBaseUrlPath(baseUrl);
        var outputPath = route.OutputPath.Length == 0
            ? "index.html"
            : $"{route.OutputPath}/index.html";

        return new SiteRoute(
            BuildPublicPath(basePath, route.EncodedPath, trailingSlash: true),
            outputPath);
    }

    public bool Equals(SiteRoute? other) =>
        other is not null
        && StringComparer.Ordinal.Equals(PublicPath, other.PublicPath)
        && StringComparer.Ordinal.Equals(RelativeOutputPath, other.RelativeOutputPath);

    public override bool Equals(object? obj) => obj is SiteRoute other && Equals(other);

#if NETSTANDARD2_0
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(PublicPath) ^ StringComparer.Ordinal.GetHashCode(RelativeOutputPath);
#else
    public override int GetHashCode() =>
        HashCode.Combine(
            StringComparer.Ordinal.GetHashCode(PublicPath),
            StringComparer.Ordinal.GetHashCode(RelativeOutputPath));
#endif

    internal SiteRoute WithBaseUrl(string baseUrl)
    {
        if (baseUrl is null)
            throw new ArgumentNullException(nameof(baseUrl));
        var encodedOutputPath = string.Join("/", RelativeOutputPath.Split('/').Select(EncodeSegment));
        if (PublicPath.EndsWith("/", StringComparison.Ordinal))
        {
            var relativeDirectory = RelativeOutputPath == "index.html"
                ? string.Empty
                : encodedOutputPath.Substring(0, encodedOutputPath.Length - "/index.html".Length);
            return ForDirectoryIndex(relativeDirectory, baseUrl);
        }

        return ForFile(encodedOutputPath, baseUrl);
    }

    internal static string NormalizeRelativeOutputPath(string relativeOutputPath)
    {
        if (relativeOutputPath is null)
            throw new ArgumentNullException(nameof(relativeOutputPath));

        if (relativeOutputPath.Length == 0)
        {
            throw new ArgumentException(
                "A relative output path must not be empty.",
                nameof(relativeOutputPath));
        }

        if (IsOnlySeparators(relativeOutputPath))
        {
            throw new ArgumentException(
                "A relative output path must name a file.",
                nameof(relativeOutputPath));
        }

        if (EndsWithSeparator(relativeOutputPath))
        {
            throw new ArgumentException(
                "A relative output path must not end with a separator.",
                nameof(relativeOutputPath));
        }

        if (LooksRooted(relativeOutputPath))
        {
            throw new ArgumentException(
                "An output path must be relative.",
                nameof(relativeOutputPath));
        }

        var segments = relativeOutputPath
            .Replace('\\', '/')
            .Split(SlashSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => NormalizeAndValidateSegment(segment, nameof(relativeOutputPath)));
        return string.Join("/", segments);
    }

    private static NormalizedPath NormalizeRelativePath(string path, string parameterName)
    {
        if (LooksRooted(path))
        {
            throw new ArgumentException("A site route must be a relative path.", parameterName);
        }

        if (path.IndexOfAny(['?', '#']) >= 0)
        {
            throw new ArgumentException("A site route must not contain a query string or fragment.", parameterName);
        }

        var decodedSegments = new List<string>();
        var encodedSegments = new List<string>();
        foreach (var rawSegment in path.Replace('\\', '/').Split(SlashSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var segment = NormalizeAndValidateSegment(
                DecodeSegment(rawSegment, parameterName),
                parameterName);
            decodedSegments.Add(segment);
            encodedSegments.Add(EncodeSegment(segment));
        }

        if (decodedSegments.Count == 0)
        {
            throw new ArgumentException("A site route must name a relative path.", parameterName);
        }

        return new NormalizedPath(
            string.Join("/", encodedSegments),
            string.Join("/", decodedSegments));
    }

    private static string NormalizeBaseUrlPath(string? baseUrl)
    {
        if (baseUrl is null)
        {
            return "";
        }

        if (baseUrl.Length == 0)
        {
            throw new UriFormatException("The base URL must be an absolute HTTP or HTTPS URI.");
        }

        if (baseUrl.IndexOf('\\') >= 0)
        {
            throw new UriFormatException("The base URL must use '/' as its URI path separator.");
        }

        ValidatePercentEncoding(baseUrl, nameof(baseUrl));
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !uri.IsWellFormedOriginalString())
        {
            throw new UriFormatException("The base URL must be an absolute HTTP or HTTPS URI.");
        }

        if (baseUrl.IndexOfAny(['?', '#']) >= 0)
        {
            throw new UriFormatException("The base URL must not contain a query string or fragment.");
        }

        var rawPath = ExtractRawUriPath(baseUrl);
        if (rawPath.Length == 0)
        {
            return "";
        }

        try
        {
            ValidateBasePath(rawPath);
        }
        catch (ArgumentException exception)
        {
            throw new UriFormatException("The base URL contains an unsafe or ambiguous path segment.", exception);
        }

        var escapedPath = $"/{uri.GetComponents(UriComponents.Path, UriFormat.UriEscaped)}";
        return escapedPath.EndsWith("/", StringComparison.Ordinal) ? escapedPath : $"{escapedPath}/";
    }

    private static void ValidateBasePath(string rawPath)
    {
        if (rawPath.StartsWith("//", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "A base URL path must not produce a network-path reference.",
                nameof(rawPath));
        }

        foreach (var rawSegment in rawPath.Split(SlashSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var segment = DecodeSegment(rawSegment, nameof(rawPath));
            if (segment is "." or "..")
            {
                throw new ArgumentException(
                    "A base URL must not contain '.' or '..' path segments.",
                    nameof(rawPath));
            }

            foreach (var character in segment)
            {
                if (character is '/' or '\\' || char.IsControl(character))
                {
                    throw new ArgumentException(
                        $"The base URL path segment '{segment}' contains an unsafe character.",
                        nameof(rawPath));
                }
            }
        }
    }

    private static string ExtractRawUriPath(string baseUrl)
    {
        var authorityStart = baseUrl.IndexOf("://", StringComparison.Ordinal);
        var pathStart = baseUrl.IndexOf('/', authorityStart + 3);
        if (pathStart < 0)
        {
            return "";
        }

        var pathEnd = baseUrl.IndexOfAny(['?', '#'], pathStart);
        return pathEnd < 0
            ? baseUrl.Substring(pathStart)
            : baseUrl.Substring(pathStart, pathEnd - pathStart);
    }
}
