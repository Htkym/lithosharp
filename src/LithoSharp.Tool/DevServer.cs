using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;

namespace LithoSharp.Tool;

internal static partial class DevServer
{
    private const string ReloadScript = """
        (() => {
          const events = new EventSource('/_lithosharp/reload');
          let latest = 0;
          const revision = doc => doc.querySelector('script[data-ls-assets]')?.dataset.lsAssets;
          const interactive = doc => doc.querySelector('#docs-main .mdx script, [data-island]');
          document.addEventListener('lithosharp:before-navigate', () => ++latest);
          events.onmessage = async event => {
            const request = ++latest;
            if (event.data === 'reload') {
              document.getElementById('__lithosharp_error')?.remove();
              if (!document.dispatchEvent(new Event('lithosharp:reload', {cancelable:true}))) return;
              const url = location.href;
              const current = () => request === latest && location.href === url;
              const client = globalThis[Symbol.for('lithosharp.client')];
              if (!client || interactive(document)) return location.reload();
              let next;
              try {
                const response = await fetch(url, {cache: 'no-store'});
                if (!current()) return;
                if (!response.ok || response.redirected) return location.reload();
                next = new DOMParser().parseFromString(await response.text(), 'text/html');
              } catch {
                if (current()) location.reload();
                return;
              }
              if (!current()) return;
              const main = document.getElementById('docs-main'), updated = next.getElementById('docs-main');
              const sidebar = document.getElementById('docs-sidebar'), menu = next.getElementById('docs-sidebar');
              if (!main || !updated || !sidebar || !menu || interactive(next) || !revision(next) ||
                  revision(document) !== revision(next)) return location.reload();
              const x = scrollX, y = scrollY;
              const search = main.querySelector('[data-site-search]');
              const input = search?.querySelector('input[type=search]');
              const focused = input && input === document.activeElement;
              document.dispatchEvent(new Event('lithosharp:before-navigate'));
              if (search) updated.querySelector('[data-site-search]')?.replaceWith(search);
              document.querySelector('.docs-toc')?.remove();
              main.replaceWith(updated);
              const toc = next.querySelector('.docs-toc');
              if (toc) updated.after(toc);
              sidebar.replaceWith(menu);
              document.title = next.title;
              client.page();
              if (focused) input.focus({preventScroll: true});
              window.scrollTo(x, y);
            } else if (event.data === 'error') {
              const response = await fetch('/_lithosharp/diagnostics');
              const data = await response.json();
              if (latest !== request || data.success) return;
              let panel = document.getElementById('__lithosharp_error');
              if (!panel) {
                panel = document.body.appendChild(document.createElement('pre'));
                panel.id = '__lithosharp_error';
                panel.setAttribute('role', 'alert');
                Object.assign(panel.style, {position:'fixed',inset:'0',margin:'0',padding:'1rem',overflow:'auto',
                  zIndex:2147483647,color:'#fff',background:'#400'});
              }
              panel.textContent = data.error || data.diagnosticsText || 'Build failed';
            }
          };
        })();
        """;

    private sealed class ServeController
    {
        private readonly TextWriter output = Console.Out;
        private readonly CancellationTokenSource stopSource;
        private readonly Lock controlGate = new();
        private bool controlCompleted;

        public ServeController(CancellationTokenSource stopSource) => this.stopSource = stopSource;

        public void CompleteControl()
        {
            lock (controlGate)
                controlCompleted = true;
        }

        public void RequestShutdown(string? requestId)
        {
            lock (controlGate)
            {
                if (controlCompleted)
                    return;
                if (requestId is not null)
                    WriteControl(requestId, null);
                stopSource.Cancel();
            }
        }

        public void WriteControl(string? requestId, string? error)
        {
            var response = SiteCommands.Envelope(error is null, error is null ? 0 : 1);
            response["event"] = error is null ? "control-ack" : "control-error";
            response["requestId"] = requestId;
            if (error is not null)
                response["error"] = error;
            lock (controlGate)
            {
                if (!controlCompleted)
                    output.WriteLine(response.ToJsonString());
            }
        }
    }

    private static void ControlLoop(ServeController controller, CancellationToken lifetime)
    {
        // Synchronous stdin reads block the calling thread, so this loop owns a
        // worker thread the main flow never awaits. Fragments across writes are
        // reassembled into lines by the reader itself. Duplicate shutdowns are
        // acked idempotently; the loop ends on EOF, a broken pipe, or process
        // exit (which abandons a parked read).
        while (!lifetime.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = Console.In.ReadLine();
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                return;
            }

            if (lifetime.IsCancellationRequested)
                return;
            if (line is null)
            {
                // Stdin EOF (or the parent controller is gone) is a normal stop request.
                controller.RequestShutdown(null);
                return;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            JsonDocument message;
            try
            {
                message = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                controller.WriteControl(null, "Unknown control format. Send one JSON object per line.");
                continue;
            }

            using (message)
            {
                var root = message.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    controller.WriteControl(null, "Unknown control format. Send one JSON object per line.");
                    continue;
                }

                var requestId = root.TryGetProperty("requestId", out var id)
                    && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
                if (string.IsNullOrEmpty(requestId) || requestId.Length > 256)
                {
                    controller.WriteControl(null, "Control requests require a string requestId.");
                    continue;
                }

                var schema = root.TryGetProperty("schemaVersion", out var version)
                    && version.ValueKind == JsonValueKind.String ? version.GetString() ?? "" : "";
                if (!ToolingCompatibility.IsCompatible(schema))
                {
                    controller.WriteControl(requestId, "Unsupported control schema version. Use schema version 1.0.");
                    continue;
                }

                if (!root.TryGetProperty("command", out var command)
                    || command.ValueKind != JsonValueKind.String
                    || command.GetString() != "shutdown")
                {
                    controller.WriteControl(requestId, "Unknown control command. The only supported command is shutdown.");
                    continue;
                }

                controller.RequestShutdown(requestId);
            }
        }
    }

    private static FileSystemWatcher CreateWatcher(
        string root, Func<IReadOnlyList<string>> ignoredPaths, WatchEventQueue events)
    {
        var watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        FileSystemEventHandler onChange = (_, eventArgs) =>
        {
            if (ShouldWatch(root, ignoredPaths(), eventArgs.FullPath))
                events.Enqueue(eventArgs.FullPath, eventArgs.ChangeType);
        };
        RenamedEventHandler onRename = (_, eventArgs) =>
        {
            var ignored = ignoredPaths();
            if (ShouldWatch(root, ignored, eventArgs.FullPath)
                || ShouldWatch(root, ignored, eventArgs.OldFullPath))
                events.Enqueue(eventArgs.FullPath, WatcherChangeTypes.Renamed, eventArgs.OldFullPath);
        };
        watcher.Changed += onChange;
        watcher.Created += onChange;
        watcher.Deleted += onChange;
        watcher.Renamed += onRename;
        watcher.Error += (_, eventArgs) =>
        {
            events.Enqueue(root, WatcherChangeTypes.All, error: eventArgs.GetException());
        };
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    internal static bool ShouldWatch(string root, IReadOnlyList<string> ignoredPaths, string path)
    {
        var full = Path.GetFullPath(path);
        if (ignoredPaths.Any(ignored => IsWithin(ignored, full)))
            return false;
        var relative = Path.GetRelativePath(root, full).Replace('\\', '/');
        return !relative.Split('/').Any(segment => segment is ".git" or "node_modules" or "bin" or "obj" or ".lithosharp"
            || segment.StartsWith(".lithosharp-", StringComparison.Ordinal));
    }

    private static bool IsWithin(string root, string path) =>
        path.Equals(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
        || path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static int ParsePort(string? value) => value is null ? 0
        : int.TryParse(value, out var port) && port is >= 0 and <= 65535 ? port
        : throw new CliUsageException("--port must be between 0 and 65535.");

    private static void OpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"Unable to open a browser: {exception.Message}");
        }
    }

    private sealed class ReloadHub
    {
        private readonly ConcurrentDictionary<Guid, Channel<string>> clients = new();
        public void Publish(string message)
        {
            foreach (var client in clients.Values)
                client.Writer.TryWrite(message);
        }
        public async Task ConnectAsync(HttpContext context, CancellationToken stoppingToken)
        {
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.ContentType = "text/event-stream";
            var id = Guid.NewGuid();
            var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.DropOldest
            });
            clients[id] = channel;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stoppingToken);
            try
            {
                await context.Response.WriteAsync(": connected\n\n", linked.Token);
                await context.Response.Body.FlushAsync(linked.Token);
                await foreach (var message in channel.Reader.ReadAllAsync(linked.Token))
                {
                    await context.Response.WriteAsync($"data: {message}\n\n", linked.Token);
                    await context.Response.Body.FlushAsync(linked.Token);
                }
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            finally
            {
                clients.TryRemove(id, out _);
            }
        }
    }
}
