using System.Diagnostics;
using System.Text.Json;
using LithoSharp.Internal;

namespace LithoSharp;

internal sealed class CompilerSession : IAsyncDisposable
{
    private readonly SemaphoreSlim mutex = new(1);
    private Process? process;
    private Task<string>? errors;
    private sealed record Compilation(string Key, CompilerResponse Response);
    private Compilation? cached;
    private bool disposed;

    internal CompilerResponse? Find(string key) => cached is { } hit && hit.Key == key ? hit.Response : null;

    internal void Remember(string key, CompilerResponse response) => cached = new(key, response);

    internal async Task<CompilerResponse> CompileAsync(CompilerRequest request, CancellationToken token)
    {
        await mutex.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (process is null || process.HasExited)
            {
                process?.Dispose();
                process = CompilerBridge.Start(request.BaseDir, "compiler", "Compiler", true);
                errors = process.StandardError.ReadToEndAsync();
            }
            var json = JsonSerializer.Serialize(request, SiteJson.Default.CompilerRequest);
            await process.StandardInput.WriteLineAsync(json.AsMemory(), token);
            var line = await process.StandardOutput.ReadLineAsync(token)
                ?? throw new InvalidDataException($"The compiler stopped unexpectedly. {await errors!}");
            return JsonSerializer.Deserialize(line, SiteJson.Default.CompilerResponse)
                ?? throw new InvalidDataException("Invalid compiler response.");
        }
        catch
        {
            if (process is not null)
            {
                await ChildProcess.KillTreeAsync(process);
                process.Dispose();
                process = null;
            }
            throw;
        }
        finally
        {
            mutex.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await mutex.WaitAsync();
        try
        {
            disposed = true;
            if (process is null)
                return;
            using var child = process;
            process = null;
            child.StandardInput.Close();
            await ChildProcess.WaitForExitAsync(child);
            await errors!;
        }
        finally
        {
            mutex.Release();
        }
    }
}
