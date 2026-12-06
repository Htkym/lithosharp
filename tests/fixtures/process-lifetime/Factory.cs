using System.Diagnostics;
using System.Globalization;
using LithoSharp;
using LithoSharp.Build;
using LithoSharp.Configuration;
using LithoSharp.Mdx;

public sealed class Factory : ISiteFactory
{
    private static readonly TimeSpan FixtureLifetime = TimeSpan.FromMinutes(2);

    public async Task<SiteDefinition> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default)
    {
        var evidence = Environment.GetEnvironmentVariable("LITHOSHARP_PROCESS_FIXTURE")!;
        var scenario = Environment.GetEnvironmentVariable("LITHOSHARP_PROCESS_CASE");
        var firstHost = !File.Exists(Path.Combine(evidence, "host.pid"));
        if (firstHost)
        {
            WritePid(evidence, "host");
            if (scenario == "owner")
                await Task.Delay(FixtureLifetime, cancellationToken);
            else if (scenario == "worker")
            {
                await using var inspection = new MdxInspectionSession(new(context.ProjectDirectory, context.ProjectDirectory)
                {
                    Environment = new Dictionary<string, string> { ["LITHOSHARP_PROCESS_FIXTURE"] = evidence }
                });
                await inspection.AnalyzeAsync("fixture.mdx", "# Fixture", cancellationToken: cancellationToken);
            }
            else
            {
                var start = new ProcessStartInfo("node");
                start.ArgumentList.Add(Path.Combine(context.ProjectDirectory, "worker.mjs"));
                start.ArgumentList.Add("hold");
                using var holder = Process.Start(start) ?? throw new IOException("Cannot start the pipe holder.");
                while (!File.Exists(Path.Combine(evidence, "holder.pid")))
                {
                    if (holder.HasExited)
                        throw new IOException($"The pipe holder exited with {holder.ExitCode} before reporting readiness.");
                    await Task.Delay(25, cancellationToken);
                }
                if (scenario == "cancel")
                    await Task.Delay(FixtureLifetime, cancellationToken);
                if (scenario == "capture")
                {
                    var large = new string('x', 1024 * 1024);
                    Console.WriteLine(large + "stdout beyond the limit");
                    Console.Error.WriteLine(large + "stderr beyond the limit");
                }
            }
        }

        return new(new SiteSettings { Title = "Process fixture", BaseUrl = "https://example.test/" }, [])
        {
            Options = new SiteGenerationOptions
            {
                BuildTimestamp = DateTimeOffset.UnixEpoch,
                Extensions = firstHost && scenario == "timeout" ? [new SlowDisposal()] : []
            }
        };
    }

    private static void WritePid(string directory, string name)
    {
        var path = Path.Combine(directory, name + ".pid");
        File.WriteAllText(path + ".tmp", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        File.Move(path + ".tmp", path);
    }

    private sealed class SlowDisposal : ISiteBuildExtension, IAsyncDisposable
    {
        public Task<SiteBuildContribution> PrepareAsync(SiteBuildContext context, CancellationToken cancellationToken) => Task.FromResult(new SiteBuildContribution());

        public ValueTask DisposeAsync() => new(Task.Delay(FixtureLifetime));
    }
}
