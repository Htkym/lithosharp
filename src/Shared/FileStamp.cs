namespace LithoSharp;

internal sealed record FileStamp(string Path, long Size, long LastWriteUtcTicks, string Sha256)
{
    internal bool Matches(FileInfo file) => file.Length == Size && file.LastWriteTimeUtc.Ticks == LastWriteUtcTicks;
}
