namespace LithoSharp.Build;

internal sealed record CachedBuildArtifact(string ArtifactId, string RelativePath, long Length, string Sha256);
