using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LithoSharp.Build;
using LithoSharp.Diagnostics;
using LithoSharp.Internal;

namespace LithoSharp.Mdx;

internal sealed class MdxWorker(MdxOptions options, bool render = false) : IAsyncDisposable
{
    private Process? process;
    private bool disposed;
    private Task? stderrTask;
    private CancellationTokenSource? outputDrain;
    private string stderr = string.Empty;
    private readonly char[] buffer = new char[4096];
    private int offset;
    private int buffered;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly WatchLifecycleSidecar lifecycle = WatchLifecycleSidecar.FromEnvironment();
    private Guid workerId;
    private WatchLifecycleReason startReason = WatchLifecycleReason.FirstRequest;
    internal int Starts { get; private set; }

    internal async Task<JsonElement> SendAsync<T>(T request, JsonTypeInfo<T> type, string requestId, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout);
        var phase = "worker-readiness";
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (process is null)
            {
                if (render && (!File.Exists(Path.Combine(options.WorkerDirectory, "worker.mjs"))
                    || !Directory.Exists(Path.Combine(options.WorkerDirectory, "node_modules"))))
                    throw Failure("LSMDX002", $"Install the MDX worker and run npm ci in '{options.WorkerDirectory}'.");
                var start = new ProcessStartInfo(options.NodeExecutable)
                {
                    WorkingDirectory = options.WorkerDirectory,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardInputEncoding = new UTF8Encoding(false),
                    StandardOutputEncoding = new UTF8Encoding(false, true),
                    StandardErrorEncoding = new UTF8Encoding(false)
                };
                start.ArgumentList.Add(Path.Combine(options.WorkerDirectory, "worker.mjs"));
                start.Environment.Clear();
                foreach (var name in new[] { "PATH", "SystemRoot", "TEMP", "TMP" })
                    if (System.Environment.GetEnvironmentVariable(name) is { } value)
                        start.Environment[name] = value;
                start.Environment["NODE_ENV"] = "production";
                foreach (var pair in options.Environment)
                {
                    if (pair.Key is "NODE_OPTIONS" or "NODE_PATH")
                        throw new ArgumentException("Node loader overrides must not be passed as MDX environment data.");
                    start.Environment[pair.Key] = pair.Value;
                }
                ChildProcess.Configure(start, killOnParentExit: true);
                process = StartWorker(start);
                stderr = string.Empty;
                workerId = Guid.NewGuid();
                lifecycle.Write(WatchLifecycleEvent.WorkerStarted, startReason, workerId: workerId);
                Starts++;
                outputDrain = ChildProcess.CreateOutputDrain();
                stderrTask = DrainErrorsAsync(process.StandardError, outputDrain?.Token ?? CancellationToken.None);
                var ready = await ReadMessageAsync(timeout.Token).ConfigureAwait(false);
                if (ready.GetProperty("protocol").GetInt32() != 1 || ready.GetProperty("type").GetString() != "ready"
                    || ready.GetProperty("node").GetString() != "24.13.0" || ready.GetProperty("mdx").GetString() != "3.1.1"
                    || ready.GetProperty("react").GetString() != "19.3.1" || ready.GetProperty("esbuild").GetString() != "0.28.2")
                    throw Failure("LSMDX003", ReadinessMismatchMessage(ready));
            }
            phase = "request-write";
            var message = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(message))
                JsonSerializer.Serialize(writer, request, type);
            if (message.WrittenCount > options.MaximumMessageBytes)
                throw Failure("LSMDX003", "MDX request exceeds the configured message size.");
            message.Write("\n"u8);
            var input = process.StandardInput.BaseStream;
            await input.WriteAsync(message.WrittenMemory, timeout.Token).AsTask().WaitAsync(timeout.Token).ConfigureAwait(false);
            await input.FlushAsync(timeout.Token).ConfigureAwait(false);
            phase = "response-read";
            var response = await ReadMessageAsync(timeout.Token).ConfigureAwait(false);
            if (response.GetProperty("protocol").GetInt32() != 1 || response.GetProperty("requestId").GetString() != requestId)
                throw Failure("LSMDX003", "The worker returned an unexpected protocol or request ID.");
            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await StopAsync(WatchLifecycleReason.Cancellation).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException)
        {
            await StopAsync(WatchLifecycleReason.Timeout).ConfigureAwait(false);
            throw Failure("LSMDX004", $"The MDX worker timed out during {phase}; the existing site was not published over.");
        }
        catch (Exception error) when (!disposed && error is IOException or JsonException or KeyNotFoundException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            await StopAsync(WatchLifecycleReason.ProtocolOrIoFailure).ConfigureAwait(false);
            if (error is SiteBuildExtensionException)
                throw;
            throw Failure("LSMDX003", $"The MDX worker failed: {error.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    private static string ReadinessMismatchMessage(JsonElement ready)
    {
        // Only known bounded scalar fields may enter diagnostics. Never emit
        // arbitrary worker JSON, paths, stderr, environment, or unknown values.
        string Version(string name)
        {
            if (!ready.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String)
                return "[invalid]";
            var value = item.GetString();
            if (value is null || value.Length > 11)
                return "[invalid]";
            var parts = value.Split('.');
            return parts.Length == 3 && parts.All(part => part.Length is >= 1 and <= 3 && part.All(char.IsAsciiDigit))
                ? value : "[invalid]";
        }
        var protocol = ready.TryGetProperty("protocol", out var protocolItem)
            && protocolItem.ValueKind == JsonValueKind.Number && protocolItem.TryGetInt32(out var number)
            && number is >= 0 and <= 999
            ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : "[invalid]";
        var type = ready.TryGetProperty("type", out var typeItem) && typeItem.ValueKind == JsonValueKind.String
            && typeItem.GetString() == "ready" ? "ready" : "[invalid]";
        return "The worker protocol or toolchain does not match the supported locked versions. "
            + "Readiness tuple: expected(protocol=1,type=ready,node=24.13.0,mdx=3.1.1,react=19.3.1,esbuild=0.28.2) "
            + $"reported(protocol={protocol},type={type},node={Version("node")},mdx={Version("mdx")},react={Version("react")},esbuild={Version("esbuild")})";
    }

    private async Task<JsonElement> ReadMessageAsync(CancellationToken cancellationToken)
    {
        var message = new StringBuilder();
        while (true)
        {
            if (offset == buffered)
            {
                buffered = await process!.StandardOutput.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                offset = 0;
                if (buffered == 0)
                    throw Failure(render ? "LSMDX002" : "LSMDX003", "The worker closed its response stream. " + stderr);
            }
            var end = Array.IndexOf(buffer, '\n', offset, buffered - offset);
            var count = (end < 0 ? buffered : end) - offset;
            if (count > options.MaximumMessageBytes - message.Length)
                throw Failure("LSMDX003", "Worker response exceeds the configured message size.");
            message.Append(buffer, offset, count);
            offset += count;
            if (end >= 0)
            {
                offset++;
                var json = message.ToString();
                if (Encoding.UTF8.GetByteCount(json) > options.MaximumMessageBytes)
                    throw Failure("LSMDX003", "Worker response exceeds the configured message size.");
                using var document = JsonDocument.Parse(json, new() { MaxDepth = 256 });
                return document.RootElement.Clone();
            }
        }
    }

    private async Task DrainErrorsAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        using (reader)
        {
            var chars = new char[2048];
            int count;
            while ((count = await reader.ReadAsync(chars.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
            {
                var value = stderr + new string(chars, 0, count);
                stderr = value.Length > 4096 ? value[^4096..] : value;
            }
        }
    }

    private async Task StopAsync(WatchLifecycleReason reason)
    {
        if (process is null)
            return;
        lifecycle.Write(WatchLifecycleEvent.WorkerStopRequested, reason, workerId: workerId);
        startReason = reason;
        using var drain = outputDrain;
        using var output = process.StandardOutput;
        try
        {
            try
            {
                if (reason == WatchLifecycleReason.Dispose && !process.HasExited)
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try
                    {
                        process.StandardInput.Close();
                        await ChildProcess.WaitForExitAsync(process, deadline.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
                    catch (IOException) { }
                }
                await ChildProcess.KillTreeAsync(process).ConfigureAwait(false);
            }
            finally
            {
                if (stderrTask is not null)
                    await ChildProcess.FinishOutputAsync(drain, stderrTask).ConfigureAwait(false);
            }
            lifecycle.Write(WatchLifecycleEvent.WorkerExited, reason, workerId: workerId, exitCode: process.ExitCode);
        }
        finally
        {
            process.Dispose();
            process = null;
            buffered = offset = 0;
            stderrTask = null;
            outputDrain = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            disposed = true;
            await StopAsync(WatchLifecycleReason.Dispose).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    internal static SiteBuildExtensionException Failure(string id, string message, string? file = null, int? line = null, int? column = null) =>
        new([new SiteDiagnostic(id, SiteDiagnosticSeverity.Error, message, file is null ? null : new SiteSourceLocation(file, line, column))]);

    private Process StartWorker(ProcessStartInfo start)
    {
        try
        {
            return Process.Start(start) ?? throw Failure("LSMDX002", NodeStartMessage());
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
            or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            throw Failure("LSMDX002", NodeStartMessage());
        }
    }

    private string NodeStartMessage() =>
        $"The Node worker could not be started ('{options.NodeExecutable}'). Install Node.js 24.13.0 and restore the worker dependencies.";
}

internal static class MdxJson
{
    internal static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
