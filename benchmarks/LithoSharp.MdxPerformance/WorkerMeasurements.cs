using System.Text.Json;

internal sealed class WorkerMeasurements
{
    private readonly List<(double Milliseconds, JsonElement Metrics)> requests = [];

    public void Record(JsonElement result, double milliseconds)
    {
        requests.Add((milliseconds, result.GetProperty("metrics").Clone()));
    }

    public object Report()
    {
        double Time(string property) => requests.Sum(r => r.Metrics.GetProperty("workMetrics").GetProperty(property).GetDouble());
        int Count(string property) => requests.Sum(r => r.Metrics.GetProperty("workMetrics").GetProperty(property).GetInt32());
        var work = new
        {
            hasCompleteReports = requests.All(r => r.Metrics.GetProperty("workMetrics").GetProperty("complete").GetBoolean()),
            requestAttempts = requests.Count,
            workerStarts = requests.Count,
            requestMilliseconds = requests.Sum(r => r.Milliseconds),
            workerMilliseconds = Time("totalMilliseconds"),
            compiledModules = Count("compiledModules"),
            renderedPages = Count("renderedPages"),
            serverBundleMilliseconds = Time("serverBundleMilliseconds"),
            browserBundleMilliseconds = Time("browserBundleMilliseconds"),
            renderMilliseconds = Time("renderMilliseconds"),
            liveRuntimeMilliseconds = Time("liveRuntimeMilliseconds"),
            pluginBundleMilliseconds = Time("pluginBundleMilliseconds"),
            mdxCompileInvocations = Count("mdxCompileInvocations"),
            renderInvocations = Count("renderInvocations"),
            esbuildInvocations = Count("esbuildInvocations"),
            browserBuildInvocations = Count("browserBuildInvocations"),
            browserEntryBuildAttempts = Count("browserEntryBuildAttempts")
        };
        var bundledPages = requests.Sum(r => r.Metrics.GetProperty("bundledPages").GetInt32());
        return new
        {
            work.workerStarts,
            work.workerMilliseconds,
            work.compiledModules,
            work.renderedPages,
            work.serverBundleMilliseconds,
            work.renderMilliseconds,
            work.browserBundleMilliseconds,
            bundledPages,
            rebundledPages = bundledPages,
            nodeHeapUsedBytes = requests.Max(r => r.Metrics.GetProperty("heapUsed").GetInt64()),
            nodeReadyMilliseconds = requests.Select(r => r.Metrics.GetProperty("ready").GetDouble()).ToArray(),
            work
        };
    }

    public int Rendered => requests.Sum(r => r.Metrics.GetProperty("workMetrics").GetProperty("renderedPages").GetInt32());
}
