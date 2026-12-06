using System.Diagnostics;
using System.Text;

namespace LithoSharp.Internal;

internal static class ChildProcess
{
    internal static void Configure(ProcessStartInfo start, bool killOnParentExit = false)
    {
#if NET11_0_OR_GREATER
        start.InheritedHandles = [];
        if (killOnParentExit && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsAndroid()))
            start.KillOnParentExit = true;
#endif
    }

    internal static Task WaitForExitAsync(Process process, CancellationToken cancellationToken = default) =>
#if NET11_0_OR_GREATER
        process.WaitForExitStatusAsync(cancellationToken);
#else
        process.WaitForExitAsync(cancellationToken);
#endif

    internal static async Task WaitForExitOrKillTreeAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            await WaitForExitAsync(process, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await KillTreeAsync(process).ConfigureAwait(false);
            throw;
        }
    }

    internal static Task KillTreeAsync(Process process)
    {
        if (!process.HasExited)
            process.Kill(entireProcessTree: true);
        return WaitForExitAsync(process);
    }

    internal static CancellationTokenSource? CreateOutputDrain(CancellationToken cancellationToken = default) =>
#if NET11_0_OR_GREATER
        CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
#else
        null;
#endif

    internal static void LimitOutputDrain(CancellationTokenSource? drain) => drain?.CancelAfter(TimeSpan.FromSeconds(2));

    internal static async Task FinishOutputAsync(CancellationTokenSource? drain, Task output)
    {
        LimitOutputDrain(drain);
        try
        {
            await output.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (drain?.IsCancellationRequested == true) { }
    }

    internal static async Task<string> CaptureOutputAsync(StreamReader reader, CancellationToken cancellationToken, int? limit = null)
    {
        using (reader)
        {
#if NET11_0_OR_GREATER
            limit ??= 1024 * 1024;
#endif
            if (limit is not int maximumCharacters)
                return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

            var text = new StringBuilder();
            var buffer = new char[4096];
            try
            {
                int count;
                while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
                    text.Append(buffer, 0, Math.Min(count, maximumCharacters - text.Length));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            return text.ToString();
        }
    }
}
