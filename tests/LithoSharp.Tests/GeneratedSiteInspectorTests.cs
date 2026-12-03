using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using TUnit.Core.Enums;
using LithoSharp.Quality;

namespace LithoSharp.Tests;

public sealed class GeneratedSiteInspectorTests
{
    private const string BaseUrl = "https://example.test/guide/";

    [Test]
    public async Task ReadsActualJapaneseBasePathOutputWithoutWritesAndRechecksChangedBytes()
    {
        using var workspace = new TemporaryWorkspace();
        var output = Path.Combine(workspace.Root, "output");
        Directory.CreateDirectory(Path.Combine(output, "話題"));
        Directory.CreateDirectory(Path.Combine(output, "styles"));
        var home = Path.Combine(output, "index.html");
        await File.WriteAllTextAsync(home, Page("index.html", "Home",
            "<a href='話題/index.html#節'>Topic</a><link rel='stylesheet' href='styles/site.css'>"));
        await File.WriteAllTextAsync(Path.Combine(output, "話題", "index.html"), Page("%E8%A9%B1%E9%A1%8C/", "Topic", "<h2 id='節'>Section</h2>"));
        await File.WriteAllTextAsync(Path.Combine(output, "styles", "site.css"), "body { background:url('../picture.png') }");
        await File.WriteAllBytesAsync(Path.Combine(output, "picture.png"), [0, 255, 1]);
        await File.WriteAllTextAsync(Path.Combine(output, ".lithosharp-output-manifest.json"), "{\"version\":1,\"files\":[\"absent.html\"]}");
        await File.WriteAllTextAsync(Path.Combine(workspace.Root, "source-sentinel.txt"), "source");
        var before = Snapshot(workspace.Root);
        var report = await GeneratedSiteInspector.InspectAsync(output, BaseUrl);
        await Assert.That(report.Diagnostics.Count).IsEqualTo(0);
        await Assert.That(report.HtmlParseCount).IsEqualTo(2);
        await Assert.That(report.HtmlFactsCacheHitCount).IsEqualTo(0);
        await Assert.That(Snapshot(workspace.Root).SequenceEqual(before)).IsTrue();

        var timestamp = File.GetLastWriteTimeUtc(home);
        var original = await File.ReadAllTextAsync(home);
        await File.WriteAllTextAsync(home, original.Replace("#節", "#欠", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(home, timestamp);
        before = Snapshot(workspace.Root);
        report = await GeneratedSiteInspector.InspectAsync(output, BaseUrl);
        await Assert.That(report.Diagnostics.Single(diagnostic => diagnostic.Id == "LSQ002").Location!.FilePath).IsEqualTo("index.html");
        await Assert.That(Snapshot(workspace.Root).SequenceEqual(before)).IsTrue();
    }

    [Test]
    public async Task NativeRedirectsKeepIndependentCanonicalValidationAndReportChainsCyclesAndMissingTargets()
    {
        using var workspace = new TemporaryWorkspace();
        await File.WriteAllTextAsync(Path.Combine(workspace.Root, "index.html"), Page("index.html", "Home", ""));
        var old = Path.Combine(workspace.Root, "old.html");
        await File.WriteAllTextAsync(old, Redirect("index.html"));
        var report = await GeneratedSiteInspector.InspectAsync(workspace.Root, BaseUrl);
        await Assert.That(report.Diagnostics.Count).IsEqualTo(0);
        await File.WriteAllTextAsync(old, Redirect("index.html").Replace("rel='canonical' href='" + BaseUrl + "index.html'",
            "rel='canonical' href='" + BaseUrl + "old.html'", StringComparison.Ordinal));
        report = await GeneratedSiteInspector.InspectAsync(workspace.Root, BaseUrl);
        await Assert.That(report.Diagnostics.Any(diagnostic => diagnostic.Id == "LSQ003")).IsTrue();

        await File.WriteAllTextAsync(old, Redirect("middle.html"));
        var middle = Path.Combine(workspace.Root, "middle.html");
        await File.WriteAllTextAsync(middle, Redirect("index.html"));
        report = await GeneratedSiteInspector.InspectAsync(workspace.Root, BaseUrl);
        await Assert.That(report.Diagnostics.Single(diagnostic => diagnostic.Id == "LSQ005").Location!.FilePath).IsEqualTo("old.html");
        await File.WriteAllTextAsync(middle, Redirect("old.html"));
        report = await GeneratedSiteInspector.InspectAsync(workspace.Root, BaseUrl);
        await Assert.That(report.Diagnostics.Count(diagnostic => diagnostic.Id == "LSQ004")).IsEqualTo(2);
        await File.WriteAllTextAsync(old, Redirect("missing.html"));
        report = await GeneratedSiteInspector.InspectAsync(workspace.Root, BaseUrl);
        await Assert.That(report.Diagnostics.Any(diagnostic => diagnostic.Id == "LSQ006")).IsTrue();
    }

    [Test]
    public async Task RejectsOutputLinksAndRootAncestorLinksWithoutChangingOutsideFiles()
    {
        using var workspace = new TemporaryWorkspace();
        using var outside = new TemporaryWorkspace();
        var site = Path.Combine(outside.Root, "site");
        Directory.CreateDirectory(site);
        await File.WriteAllTextAsync(Path.Combine(site, "index.html"), Page("index.html", "Home", ""));
        await File.WriteAllTextAsync(Path.Combine(workspace.Root, "index.html"), Page("index.html", "Home", ""));
        var before = Snapshot(outside.Root);
        var link = Path.Combine(workspace.Root, "linked");
        await CreateDirectoryLink(link, outside.Root);
        try
        {
            await Assert.That(async () => await GeneratedSiteInspector.InspectAsync(workspace.Root, BaseUrl)).Throws<InvalidOperationException>();
            await Assert.That(async () => await GeneratedSiteInspector.InspectAsync(link, BaseUrl)).Throws<InvalidOperationException>();
            await Assert.That(async () => await GeneratedSiteInspector.InspectAsync(Path.Combine(link, "site"), BaseUrl)).Throws<InvalidOperationException>();
            await Assert.That(Snapshot(outside.Root).SequenceEqual(before)).IsTrue();
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Test]
    public async Task AcceptsOnlyUtf8WithOptionalBomForHtmlAndCss()
    {
        using var workspace = new TemporaryWorkspace();
        var home = Path.Combine(workspace.Root, "index.html");
        var stylesheet = Path.Combine(workspace.Root, "site.css");
        var html = Page("index.html", "Home", "日本語<link rel='stylesheet' href='site.css'>");
        const string css = "/* 日本語 */ body { color: black }";
        foreach (var encoding in new[] { new UTF8Encoding(false, true), new UTF8Encoding(true, true) })
        {
            await File.WriteAllBytesAsync(home, [.. encoding.GetPreamble(), .. encoding.GetBytes(html)]);
            await File.WriteAllBytesAsync(stylesheet, [.. encoding.GetPreamble(), .. encoding.GetBytes(css)]);
            var report = await GeneratedSiteInspector.InspectAsync(workspace.Root, BaseUrl);
            await Assert.That(report.Diagnostics.Count).IsEqualTo(0);
        }
        var encodings = new Encoding[] { Encoding.Unicode, Encoding.BigEndianUnicode,
            new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true) };
        var rejected = encodings.Select(encoding => encoding.GetPreamble().Concat(encoding.GetBytes(html)).ToArray())
            .Prepend([0xc3, 0x28]).Prepend([0xef, 0xbb, 0xbf, 0xc3, 0x28]);
        foreach (var bytes in rejected)
        {
            await File.WriteAllTextAsync(stylesheet, css);
            await File.WriteAllBytesAsync(home, bytes);
            await Assert.That(async () => await GeneratedSiteInspector.InspectAsync(workspace.Root, BaseUrl)).Throws<DecoderFallbackException>();
            await File.WriteAllTextAsync(home, html);
            await File.WriteAllBytesAsync(stylesheet, bytes);
            await Assert.That(async () => await GeneratedSiteInspector.InspectAsync(workspace.Root, BaseUrl)).Throws<DecoderFallbackException>();
        }
    }

    [Test, RunOn(OS.Linux | OS.MacOs)]
    public async Task RejectsUnixLiteralBackslashNamesInsteadOfInventingBinaryTargets()
    {
        using var workspace = new TemporaryWorkspace();
        await File.WriteAllTextAsync(Path.Combine(workspace.Root, "index.html"),
            Page("index.html", "Home", "<img src='assets/picture.png'>"));
        await File.WriteAllBytesAsync(Path.Combine(workspace.Root, @"assets\picture.png"), [0, 255, 1]);
        await Assert.That(async () => await GeneratedSiteInspector.InspectAsync(workspace.Root, BaseUrl))
            .Throws<InvalidOperationException>().WithMessageContaining("literal backslash");
    }

    [Test, RunOn(OS.Linux | OS.MacOs)]
    public async Task RejectsUnixFifosBeforeOpeningHtmlOrAcceptingBinaryTargets()
    {
        const string childRootVariable = "LITHOSHARP_OWNED_OUTPUT_FIFO_ROOT";
        const string outputDirectory = "output";
        const string startedFile = "started";
        const string inspectedFile = "inspected";
        if (Environment.GetEnvironmentVariable(childRootVariable) is { } childRoot)
        {
            var output = Path.Combine(childRoot, outputDirectory);
            File.WriteAllText(Path.Combine(childRoot, startedFile), string.Empty);
            await Assert.That(async () => await GeneratedSiteInspector.InspectAsync(output, BaseUrl))
                .Throws<InvalidOperationException>().WithMessageContaining("regular file");
            File.WriteAllText(Path.Combine(childRoot, inspectedFile), string.Empty);
            return;
        }
        foreach (var name in new[] { "stuck.html", "asset.bin" })
        {
            using var workspace = new TemporaryWorkspace();
            var output = Directory.CreateDirectory(Path.Combine(workspace.Root, outputDirectory)).FullName;
            await File.WriteAllTextAsync(Path.Combine(output, "index.html"), Page("index.html", "Home", ""));
            var fifo = Path.Combine(output, name);
            var start = new ProcessStartInfo("mkfifo") { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add(fifo);
            try
            {
                using (var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start mkfifo."))
                {
                    var exited = process.WaitForExitAsync();
                    try
                    {
                        await exited.WaitAsync(TimeSpan.FromSeconds(5));
                    }
                    finally
                    {
                        await StopOwnedProcessAsync(process, exited);
                    }
                    await Assert.That(process.ExitCode).IsEqualTo(0);
                }
                var childStart = new ProcessStartInfo("dotnet")
                {
                    WorkingDirectory = workspace.Root,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                childStart.ArgumentList.Add(typeof(GeneratedSiteInspectorTests).Assembly.Location);
                childStart.ArgumentList.Add("--treenode-filter");
                childStart.ArgumentList.Add($"/*/*/{nameof(GeneratedSiteInspectorTests)}/{nameof(RejectsUnixFifosBeforeOpeningHtmlOrAcceptingBinaryTargets)}");
                childStart.ArgumentList.Add("--results-directory");
                childStart.ArgumentList.Add(workspace.Root);
                childStart.Environment[childRootVariable] = workspace.Root;
                childStart.Environment["TUNIT_DISABLE_HTML_REPORTER"] = "1";
                childStart.Environment["TUNIT_DISABLE_GITHUB_REPORTER"] = "1";
                childStart.Environment["TUNIT_AGGREGATE_REPORTS"] = "off";
                await VerifyInspectionChildAsync(childStart, name,
                    Path.Combine(workspace.Root, startedFile), Path.Combine(workspace.Root, inspectedFile));
            }
            finally
            {
                File.Delete(fifo);
            }
        }
    }

    private static async Task VerifyInspectionChildAsync(ProcessStartInfo start, string name, string started, string inspected)
    {
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the inspector test child.");
        var output = Task.WhenAll(child.StandardOutput.ReadToEndAsync(), child.StandardError.ReadToEndAsync());
        var exited = child.WaitForExitAsync();
        var phase = "starting the selected test";
        Exception? failure = null;
        try
        {
            await WaitForCheckpointAsync(started, exited, TimeSpan.FromSeconds(20));
            phase = "inspecting the output";
            await WaitForCheckpointAsync(inspected, exited, TimeSpan.FromSeconds(15));
            phase = "exiting the test runner";
            await exited.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception exception) when (exception is TimeoutException or InvalidOperationException)
        {
            failure = exception;
        }
        finally
        {
            await StopOwnedProcessAsync(child, exited);
        }
        var logs = await output.WaitAsync(TimeSpan.FromSeconds(5));
        if (failure is not null || child.ExitCode != 0)
            throw new InvalidOperationException(
                $"Inspector child for '{name}' failed while {phase} (exit code {child.ExitCode}).{Environment.NewLine}{string.Join(Environment.NewLine, logs)}",
                failure);
    }

    private static async Task WaitForCheckpointAsync(string path, Task exited, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        while (!File.Exists(path))
        {
            if (exited.IsCompleted)
            {
                await exited;
                if (File.Exists(path))
                    return;
                throw new InvalidOperationException($"The test runner exited before writing '{Path.GetFileName(path)}'.");
            }
            await Task.WhenAny(exited, Task.Delay(25, deadline.Token));
            if (deadline.IsCancellationRequested)
                throw new TimeoutException($"The test runner did not write '{Path.GetFileName(path)}' within {timeout}.");
        }
    }

    private static async Task StopOwnedProcessAsync(Process process, Task exited)
    {
        if (process.HasExited)
            return;
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
        }
        await exited.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static string[] Snapshot(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(path => Path.GetRelativePath(root, path) + ":" + File.GetLastWriteTimeUtc(path).Ticks
            + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();

    private static string Page(string publicPath, string title, string body) =>
        $"<!doctype html><html><head><title>{title}</title><link rel='canonical' href='{BaseUrl}{publicPath}'><meta name='description' content='Description'><meta property='og:title' content='{title}'><meta property='og:description' content='Description'><meta property='og:url' content='{BaseUrl}{publicPath}'></head><body>{body}</body></html>";

    private static string Redirect(string target) =>
        $"<!doctype html><html><head><title>Redirect</title><link rel='canonical' href='{BaseUrl}{target}'><meta http-equiv='refresh' content='0;url={BaseUrl}{target}'></head><body><a href='{BaseUrl}{target}'>Continue</a></body></html>";

    private static async Task CreateDirectoryLink(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add(target);
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }
}
