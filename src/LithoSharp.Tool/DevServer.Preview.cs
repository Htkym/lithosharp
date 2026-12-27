using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.Json.Serialization;
using LithoSharp.Internal;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace LithoSharp.Tool;

internal static partial class DevServer
{
    internal static async Task<int> PreviewAsync(BuildRequest request, CommandOptions options, CancellationToken token, IProjectSite? project)
    {
        var machine = options.Value("format") == "json";
        var control = options.Has("control-stdin");
        if (control && !machine)
            throw new CliUsageException("serve --control-stdin requires --format json.");
        var port = ParsePort(options.Value("port"));
        var host = options.Value("host") ?? "127.0.0.1";
        if (host is "*" or "+")
            throw new CliUsageException("Use an explicit address for --host.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var controller = new ServeController(stop);
        if (control)
            _ = Task.Run(() => ControlLoop(controller, token));
        var started = false;
        try
        {
            return await RunPreviewAsync(request, project, stop, machine, host, port, options.Has("open"), () => started = true);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !started)
        {
            if (machine)
            {
                var shutdown = SiteCommands.Envelope(true, 0);
                shutdown["event"] = "shutdown";
                shutdown["generation"] = 0;
                Console.WriteLine(shutdown.ToJsonString());
            }
            return 0;
        }
        catch (Exception e) when (machine && !started)
        {
            var failure = SiteCommands.Envelope(false, 1, BuildDiagnostics.Read(SiteCommands.Message(e)));
            failure["event"] = "startup-failed";
            failure["generation"] = 0;
            failure["requestedPort"] = port;
            failure["error"] = SiteCommands.Message(e);
            Console.WriteLine(failure.ToJsonString());
            return 1;
        }
        finally
        {
            controller.CompleteControl();
        }
    }

    private sealed record PreviewState(BuildOutput Site, int Generation, string Error = "")
    {
        internal string Diagnostics()
        {
            var success = Error.Length == 0;
            var data = SiteCommands.Envelope(success, success ? 0 : 1, success
                ? BuildDiagnostics.Read(string.Join('\n', Site.Warnings), LithoSharp.Diagnostics.SiteDiagnosticSeverity.Warning)
                : BuildDiagnostics.Read(Error));
            data["generation"] = Generation;
            data["error"] = Error;
            data["buildReport"] = new JsonObject
            {
                ["cacheHitCount"] = Site.ReusedPages,
                ["cacheMissCount"] = Site.ParsedPages
            };
            return data.ToJsonString();
        }
    }

    private static async Task<int> RunPreviewAsync(BuildRequest request, IProjectSite? project, CancellationTokenSource stop,
        bool machine, string host, int port, bool open, Action listening)
    {
        var root = Path.GetDirectoryName(request.Project)!;
        var changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropWrite
        });
        await using var session = new CompilerSession();
        await using var mdx = new Mdx.MdxRenderer();
        var hub = new ReloadHub();
        var generation = 1;
        var ignored = new[] { Path.GetFullPath(request.StateDir ?? ".lithosharp", root), Path.GetFullPath(request.Output ?? "dist", root) };
        var publicRoot = Path.Combine(root, "public");
        var progress = new WatchBuildProgress();
        var owner = Guid.NewGuid();
        await using var queue = new WatchEventQueue(root, (path, change, _) =>
        {
            if (stop.IsCancellationRequested)
                return;
            var reasons = project is null || !IsWithin(root, path) ? 0 : change == WatcherChangeTypes.All ? WatchRestartReason.WatcherError :
                IsWithin(Volatile.Read(ref publicRoot), path) ? 0 : Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".cs" => WatchRestartReason.CSharp,
                    ".csproj" or ".props" or ".targets" => WatchRestartReason.Project,
                    _ => 0
                };
            var added = project is not null && IsWithin(root, path) && change is WatcherChangeTypes.Created or WatcherChangeTypes.Renamed
                && path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
            progress.Invalidate((int)reasons, added ? path.Normalize() : null);
            changes.Writer.TryWrite(true);
        }, stop.Cancel);
        using var watcher = CreateWatcher(root, () => ignored, queue);
        using var bundles = new BundleWatchers(root, queue);
        var compiler = new SiteBuild(preview: true, mdx: mdx) { Compiler = session, WatchBundles = bundles.Update };
        async Task<BuildOutput> BuildAsync(WatchBuildBatch batch)
        {
            var input = request;
            if (project is not null)
            {
                var site = await project.CreateAsync(batch.RestartReasons != 0, stop.Token, addedMarkdown: batch.AddedMarkdown);
                Volatile.Write(ref publicRoot, Path.GetFullPath(site.PublicDir, root));
                input = request with { Definition = site };
            }
            using var redirect = project is not null && machine ? new FactoryOutput() : null;
            return await compiler.RunAsync(input, stop.Token);
        }
        var current = new PreviewState(await BuildAsync(default), generation);
        var initial = progress.Witness(new(0, 0), project?.Id ?? owner, null);
        progress.Complete(new(0, 0), generation, initial, true);
        Volatile.Write(ref ignored[1], current.Site.Directory);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://{host}:{port}");
        await using var app = builder.Build();
        app.MapGet("/_lithosharp/reload", context => hub.ConnectAsync(context, stop.Token));
        app.MapGet("/_lithosharp/reload.js", async context =>
        {
            context.Response.ContentType = "text/javascript; charset=utf-8";
            await context.Response.WriteAsync(ReloadScript, context.RequestAborted);
        });
        app.MapGet("/_lithosharp/diagnostics", async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(Volatile.Read(ref current).Diagnostics(), context.RequestAborted);
        });
        if (machine)
            app.MapPost("/_lithosharp/watch-barrier", async context =>
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stop.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(60));
                await queue.FlushAsync(deadline.Token);
                var barrier = await progress.BarrierAsync(deadline.Token);
                context.Response.ContentType = "application/json";
                await JsonSerializer.SerializeAsync(context.Response.Body, barrier, PreviewJson.Default.WatchBarrier, deadline.Token);
            });
        app.MapFallback("/{**path}", async context =>
        {
            var snapshot = Volatile.Read(ref current).Site;
            var path = context.Request.Path.Value ?? "/";
            var prefix = Uri.UnescapeDataString(snapshot.BasePath);
            var name = path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : "";
            if (name.Length == 0 || name.EndsWith('/'))
                name += "index.html";
            if (!path.StartsWith(prefix, StringComparison.Ordinal) || !snapshot.Preview!.TryGetValue(name, out var body))
            {
                context.Response.StatusCode = 404;
                name = "404.html";
                body = snapshot.Preview!["404.html"];
            }
            context.Response.ContentType = AtomicPublisher.Mime(name);
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.Body.WriteAsync(body, context.RequestAborted);
            if (name.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                await context.Response.WriteAsync(
                    $"""<script src="/_lithosharp/reload.js" data-ls-assets="{snapshot.AssetRevision}" defer></script>""",
                    context.RequestAborted);
        });
        await app.StartAsync(stop.Token);
        listening();
        var url = app.Urls.First();
        var startup = Event("startup");
        startup["watch"] = JsonSerializer.SerializeToNode(initial, PreviewJson.Default.WatchGeneration);
        startup["url"] = url;
        startup["host"] = host;
        startup["requestedPort"] = port;
        startup["actualPort"] = new Uri(url).Port;
        startup["basePath"] = current.Site.BasePath;
        startup["siteBasePath"] = current.Site.BasePath;
        startup["routes"] = new JsonArray(current.Site.Files.Select(p => (JsonNode)new JsonObject
        { ["path"] = p, ["publicPath"] = current.Site.BasePath + PublicPath(p) }).ToArray());
        if (machine)
            Console.WriteLine(startup.ToJsonString());
        else
            Console.WriteLine($"Serving {current.Site.Directory} at {url}{current.Site.BasePath}");
        if (open)
            OpenBrowser(url + current.Site.BasePath);
        try
        {
            await foreach (var signal in changes.Reader.ReadAllAsync(stop.Token))
            {
                while (changes.Reader.TryRead(out _))
                {
                }
                var batch = progress.BeginBuild();
                var previous = project?.Id ?? owner;
                var success = false;
                generation++;
                try
                {
                    if (machine)
                        Console.WriteLine(Event("rebuild-started").ToJsonString());
                    var next = await BuildAsync(batch);
                    var refresh = !next.Cached || current.Error.Length != 0;
                    Volatile.Write(ref current, new PreviewState(next, generation));
                    if (refresh)
                        hub.Publish("reload");
                    success = true;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Volatile.Write(ref current, new PreviewState(current.Site, generation, SiteCommands.Message(e)));
                    hub.Publish("error");
                    Console.Error.WriteLine(current.Error);
                    progress.RememberRestart(batch.RestartReasons);
                }
                var witness = progress.Witness(batch, project?.Id ?? owner, previous);
                if (machine)
                {
                    var line = Event(success ? "rebuild-succeeded" : "rebuild-failed", success);
                    line["watch"] = JsonSerializer.SerializeToNode(witness, PreviewJson.Default.WatchGeneration);
                    line["routeCount"] = current.Site.Files.Length;
                    if (!success)
                        line["error"] = current.Error;
                    Console.WriteLine(line.ToJsonString());
                }
                progress.Complete(batch, generation, witness, success);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            watcher.EnableRaisingEvents = false;
            queue.Stop();
            stop.Cancel();
            await app.StopAsync();
        }
        if (machine)
            Console.WriteLine(Event("shutdown").ToJsonString());
        return 0;

        static string PublicPath(string path) => path == "index.html" || path.EndsWith("/index.html", StringComparison.Ordinal)
            ? path[..^"index.html".Length]
            : path;

        JsonObject Event(string kind, bool success = true)
        {
            var line = SiteCommands.Envelope(success, success ? 0 : 1);
            line["event"] = kind;
            line["generation"] = generation;
            line["outputDirectory"] = current.Site.Directory;
            return line;
        }
    }

    private sealed class BundleWatchers(string root, WatchEventQueue queue) : IDisposable
    {
        private readonly Dictionary<string, FileSystemWatcher> watchers =
            new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        internal void Update(string[] directories)
        {
            foreach (var old in watchers.Keys.Except(directories, watchers.Comparer).ToArray())
                if (watchers.Remove(old, out var watcher))
                    watcher.Dispose();
            foreach (var directory in directories)
                if (!IsWithin(root, directory) && !watchers.ContainsKey(directory) && Directory.Exists(directory))
                    watchers.Add(directory, CreateWatcher(directory, static () => [], queue));
        }

        public void Dispose()
        {
            foreach (var watcher in watchers.Values)
                watcher.Dispose();
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WatchBarrier))]
[JsonSerializable(typeof(WatchGeneration))]
internal partial class PreviewJson : JsonSerializerContext;
