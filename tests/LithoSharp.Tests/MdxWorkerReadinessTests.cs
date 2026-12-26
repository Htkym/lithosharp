using System.Text.Json;
using LithoSharp.Build;
using LithoSharp.Mdx;

namespace LithoSharp.Tests;

public sealed class MdxWorkerReadinessTests
{
    private static Dictionary<string, object> Ready() => new()
    {
        ["protocol"] = 1,
        ["type"] = "ready",
        ["node"] = "24.13.0",
        ["mdx"] = "3.1.1",
        ["react"] = "19.3.1",
        ["esbuild"] = "0.28.2",
    };

    private static async Task<MdxInspectionSession> SessionAsync(TemporaryWorkspace workspace, Dictionary<string, object> ready)
    {
        var worker = Path.Combine(workspace.Root, "worker");
        Directory.CreateDirectory(worker);
        await File.WriteAllTextAsync(Path.Combine(worker, "worker.mjs"),
            "import {createInterface} from 'node:readline';\nconsole.log(JSON.stringify(" + JsonSerializer.Serialize(ready) + "));\n"
            + "for await(const line of createInterface({input:process.stdin})){const request=JSON.parse(line);console.log(JSON.stringify({protocol:1,requestId:request.requestId,success:true,result:{headings:[{depth:1,text:'Ready',id:'ready',line:1}],links:[],islands:[],imports:[],diagnostics:[],text:'Ready'}}));}\n");
        return new MdxInspectionSession(new(workspace.Root, worker) { Timeout = TimeSpan.FromSeconds(10) });
    }

    [Test]
    [Arguments("node", "25.0.0")]
    [Arguments("mdx", "3.2.0")]
    [Arguments("react", "20.0.0")]
    [Arguments("esbuild", "0.29.0")]
    public async Task WrongSupportedFieldRemainsRejectedAndReportsBoundedTuple(string field, string version)
    {
        using var workspace = new TemporaryWorkspace();
        var ready = Ready();
        ready[field] = version;
        await using var session = await SessionAsync(workspace, ready);
        SiteBuildExtensionException? failure = null;
        try
        {
            await session.AnalyzeAsync("ready.mdx", "# Ready\n");
        }
        catch (SiteBuildExtensionException error)
        {
            failure = error;
        }
        await Assert.That(failure).IsNotNull();
        var diagnostic = failure!.Diagnostics.Single();
        await Assert.That(diagnostic.Id).IsEqualTo("LSMDX003");
        await Assert.That(diagnostic.Message).Contains("The worker protocol or toolchain does not match the supported locked versions.");
        await Assert.That(diagnostic.Message).Contains("expected(protocol=1,type=ready,node=24.13.0,mdx=3.1.1,react=19.3.1,esbuild=0.28.2)");
        await Assert.That(diagnostic.Message).Contains(field + "=" + version);
        await Assert.That(diagnostic.Message.Length).IsLessThan(400);
    }

    [Test]
    public async Task ExactSupportedTupleStillAnalyzes()
    {
        using var workspace = new TemporaryWorkspace();
        await using var session = await SessionAsync(workspace, Ready());
        var result = await session.AnalyzeAsync("ready.mdx", "# Ready\n");
        await Assert.That(result.Diagnostics.Count).IsEqualTo(0);
        await Assert.That(result.Title).IsEqualTo("Ready");
    }

    [Test]
    [Arguments("worker-readiness")]
    [Arguments("request-write")]
    [Arguments("response-read")]
    public async Task TimeoutReportsTheBlockedPhaseWithoutExportingWorkerOrRequestData(string phase)
    {
        using var workspace = new TemporaryWorkspace();
        var worker = Path.Combine(workspace.Root, "worker");
        Directory.CreateDirectory(worker);
        var script = "console.error('PRIVATE_STDERR_SENTINEL');setInterval(()=>{},1000);\n";
        if (phase == "request-write")
            script += "console.log(JSON.stringify(" + JsonSerializer.Serialize(Ready()) + "));\n";
        if (phase == "response-read")
        {
            script += "import {createInterface} from 'node:readline';\nconsole.log(JSON.stringify(" + JsonSerializer.Serialize(Ready()) + "));\n"
                + "let first=true;for await(const line of createInterface({input:process.stdin})){if(first){first=false;const request=JSON.parse(line);console.log(JSON.stringify({protocol:1,requestId:request.requestId,success:true,result:{headings:[],links:[],islands:[],imports:[],diagnostics:[],text:'Ready'}}));}}\n";
        }
        await File.WriteAllTextAsync(Path.Combine(worker, "worker.mjs"), script);
        await using var session = new MdxInspectionSession(new(workspace.Root, worker) { Timeout = TimeSpan.FromSeconds(10) });
        if (phase == "response-read")
        {
            // The response timeout starts with an already responsive worker.
            var warmup = await session.AnalyzeAsync("ready.mdx", "# Ready\n");
            await Assert.That(warmup.Diagnostics.Count).IsEqualTo(0);
        }

        SiteBuildExtensionException? failure = null;
        try
        {
            var body = phase == "request-write" ? new string('x', 1024 * 1024) : "";
            await session.AnalyzeAsync("PRIVATE_PATH_SENTINEL.mdx", "# PRIVATE_TEXT_SENTINEL\n" + body);
        }
        catch (SiteBuildExtensionException error)
        {
            failure = error;
        }
        await Assert.That(failure).IsNotNull();
        var diagnostic = failure!.Diagnostics.Single();
        await Assert.That(diagnostic.Id).IsEqualTo("LSMDX004");
        await Assert.That(diagnostic.Message).Contains("timed out during " + phase + ";");
        await Assert.That(diagnostic.Message).Contains("the existing site was not published over.");
        await Assert.That(diagnostic.Message).DoesNotContain("PRIVATE");
        await Assert.That(diagnostic.Message.Length).IsLessThan(200);
    }

    [Test]
    public async Task UnknownReadinessDataNeverExportsPathsSecretsOrArbitraryFields()
    {
        using var workspace = new TemporaryWorkspace();
        var ready = Ready();
        ready["protocol"] = 2;
        ready["type"] = "PRIVATE_TYPE_SENTINEL";
        ready["node"] = "/Users/PRIVATE_PATH_SENTINEL/node";
        ready["mdx"] = "SECRET_SENTINEL";
        ready["react"] = "1.2.3\nPRIVATE_LOG_SENTINEL";
        ready["esbuild"] = new string('9', 1000);
        ready["unknown"] = "PRIVATE_UNKNOWN_SENTINEL";
        await using var session = await SessionAsync(workspace, ready);
        SiteBuildExtensionException? failure = null;
        try
        {
            await session.AnalyzeAsync("ready.mdx", "# Ready\n");
        }
        catch (SiteBuildExtensionException error)
        {
            failure = error;
        }
        await Assert.That(failure).IsNotNull();
        var diagnostic = failure!.Diagnostics.Single();
        await Assert.That(diagnostic.Id).IsEqualTo("LSMDX003");
        await Assert.That(diagnostic.Message).Contains("reported(protocol=2,type=[invalid],node=[invalid],mdx=[invalid],react=[invalid],esbuild=[invalid])");
        await Assert.That(diagnostic.Message).DoesNotContain("PRIVATE");
        await Assert.That(diagnostic.Message).DoesNotContain("SECRET");
        await Assert.That(diagnostic.Message.Length).IsLessThan(400);
    }
}
