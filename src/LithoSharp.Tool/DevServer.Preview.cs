using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace LithoSharp.Tool;

internal static partial class DevServer
{
    internal static async Task<int> PreviewAsync(BuildRequest request, CommandOptions options, CancellationToken token)
    {
        var root = Path.GetDirectoryName(request.Project)!;
        var machine = options.Value("format") == "json";
        var control = options.Has("control-stdin");
        if (control && !machine)
            throw new CliUsageException("serve --control-stdin requires --format json.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite
        });
        var compiler = new SiteBuild(preview: true);
        var hub = new ReloadHub();
        var error = "";
        var generation = 1;
        var ignored = new[] { Path.GetFullPath(request.StateDir ?? ".lithosharp", root), Path.GetFullPath(request.Output ?? "dist", root) };
        await using var queue = new WatchEventQueue(root, (_, _, _) => changes.Writer.TryWrite(true), stop.Cancel);
        using var watcher = CreateWatcher(root, () => ignored, queue);
        var current = await compiler.RunAsync(request, stop.Token);
        ignored[1] = current.Directory;
        var port = ParsePort(options.Value("port"));
        var host = options.Value("host") ?? "127.0.0.1";
        if (host is "*" or "+")
            throw new CliUsageException("Use an explicit address for --host.");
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
            await context.Response.WriteAsync(new JsonObject { ["error"] = Volatile.Read(ref error) }.ToJsonString(), context.RequestAborted);
        });
        app.MapFallback("/{**path}", async context =>
        {
            var snapshot = Volatile.Read(ref current);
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
                await context.Response.WriteAsync(ReloadScriptTag, context.RequestAborted);
        });
        await app.StartAsync(stop.Token);
        var url = app.Urls.First();
        var startup = Event("startup");
        startup["url"] = url;
        startup["host"] = host;
        startup["requestedPort"] = port;
        startup["actualPort"] = new Uri(url).Port;
        startup["basePath"] = current.BasePath;
        startup["siteBasePath"] = current.BasePath;
        startup["routes"] = new JsonArray(current.Files.Select(p => (JsonNode)new JsonObject
            { ["path"] = p, ["publicPath"] = current.BasePath + p }).ToArray());
        if (machine)
            Console.WriteLine(startup.ToJsonString());
        else
            Console.WriteLine($"Serving {current.Directory} at {url}{current.BasePath}");
        if (options.Has("open"))
            OpenBrowser(url + current.BasePath);
        var controller = new ServeController(machine, stop) { Generation = generation };
        if (control)
            _ = Task.Run(() => ControlLoop(controller, stop.Token));
        try
        {
            await foreach (var _ in changes.Reader.ReadAllAsync(stop.Token))
            {
                try
                {
                    if (machine)
                        Console.WriteLine(Event("rebuild-started").ToJsonString());
                    var next = await compiler.RunAsync(request, stop.Token);
                    Volatile.Write(ref current, next);
                    Volatile.Write(ref error, "");
                    hub.Publish("reload");
                    controller.Generation = ++generation;
                    if (machine)
                        Console.WriteLine(Event("rebuild-succeeded").ToJsonString());
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Volatile.Write(ref error, SiteCommands.Message(e));
                    hub.Publish("error");
                    Console.Error.WriteLine(error);
                    if (machine)
                    {
                        var failure = Event("rebuild-failed", false);
                        failure["error"] = error;
                        Console.WriteLine(failure.ToJsonString());
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            watcher.EnableRaisingEvents = false;
            stop.Cancel();
            await app.StopAsync();
        }
        if (machine)
            Console.WriteLine(Event("shutdown").ToJsonString());
        return 0;

        JsonObject Event(string kind, bool success = true)
        {
            var line = SiteCommands.Envelope(success, success ? 0 : 1);
            line["event"] = kind;
            line["generation"] = generation;
            line["outputDirectory"] = current.Directory;
            return line;
        }
    }
}
