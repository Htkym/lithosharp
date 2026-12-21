[CmdletBinding()]
param([string] $ToolPath = (Join-Path $PSScriptRoot '../src/LithoSharp.Tool/bin/Release/net11.0/LithoSharp.Tool.dll'))

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$ToolPath = [IO.Path]::GetFullPath($ToolPath)
$toolDirectory = [IO.Path]::GetDirectoryName($ToolPath)
$runtime = Get-Content -LiteralPath ([IO.Path]::ChangeExtension($ToolPath, '.runtimeconfig.json')) -Raw | ConvertFrom-Json
$framework = $runtime.runtimeOptions.tfm
$killWithParent = $framework -eq 'net11.0' -and ($IsWindows -or $IsLinux)
$platform = [Runtime.InteropServices.RuntimeInformation]::OSDescription
$temporaryParent = [IO.Path]::GetFullPath((Join-Path $repo '.tmp'))
$fixture = Join-Path $temporaryParent ('process-lifetime-' + [Guid]::NewGuid().ToString('N'))
$site = Join-Path $fixture 'site'
$project = Join-Path $site 'ProcessFixture.csproj'
$processes = [Collections.Generic.List[Diagnostics.Process]]::new()

function Assert-True([bool] $Condition, [string] $Message) {
    if (!$Condition) { throw $Message }
}

function Start-Case([string] $Name, [string] $Command, [string] $Scenario) {
    $root = Join-Path $fixture $Name
    $null = New-Item -ItemType Directory -Path $root
    $null = New-Item -ItemType Directory -Path (Join-Path $root 'node_modules')
    Copy-Item -LiteralPath (Join-Path $repo 'tests/fixtures/process-lifetime/worker.mjs') -Destination (Join-Path $root 'render.mjs')
    [IO.File]::WriteAllText((Join-Path $root 'scenario.txt'), $Scenario)
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.UseShellExecute = $false
    $start.WindowStyle = 'Hidden'
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.WorkingDirectory = $site
    $start.Environment['LITHOSHARP_PROCESS_FIXTURE'] = $root
    $start.Environment['MSBUILDDISABLENODEREUSE'] = '1'
    foreach ($argument in @($ToolPath, $Command, $project, '-c', 'Release', '-o', (Join-Path $root 'output'), '--format', 'json')) {
        $start.ArgumentList.Add($argument)
    }
    if ($Command -eq 'serve') {
        foreach ($argument in '--port', '0', '--control-stdin') { $start.ArgumentList.Add($argument) }
    }
    $started = [DateTime]::Now
    $process = [Diagnostics.Process]::Start($start)
    $processes.Add($process)
    return [pscustomobject]@{ Name = $Name; Root = $root; Process = $process; Started = $started
        Error = $process.StandardError.ReadToEndAsync(); Output = $process.StandardOutput }
}

function Wait-FixtureProcess($Case, [string] $Name) {
    $path = Join-Path $Case.Root ($Name + '.pid')
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path -LiteralPath $path)) {
        if ($Case.Process.HasExited) {
            $errorText = $Case.Error.WaitAsync([TimeSpan]::FromSeconds(5)).GetAwaiter().GetResult()
            throw "$($Case.Name) exited before $Name was ready. $errorText"
        }
        Assert-True ($timer.Elapsed.TotalSeconds -lt 90) "Timed out waiting for $($Case.Name) $Name."
        Start-Sleep -Milliseconds 50
    }
    $fixturePid = [int][IO.File]::ReadAllText($path)
    $running = [Diagnostics.Process]::GetProcessById($fixturePid)
    $null = $running.Handle
    Assert-True ($running.StartTime -ge $Case.Started.AddSeconds(-1) -and !$running.HasExited) "Expected a live $Name for $($Case.Name)."
    $processes.Add($running)
    return $running
}

function Wait-WatchEvent($Case, [string] $Name, [int] $Seconds) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (($remaining = [TimeSpan]::FromSeconds($Seconds) - $timer.Elapsed).Ticks -gt 0) {
        $line = $Case.Output.ReadLineAsync().WaitAsync($remaining).GetAwaiter().GetResult()
        if ($null -eq $line) { break }
        $event = $line | ConvertFrom-Json
        if ($event.event -eq $Name) { return $event }
        if ($event.event -in 'startup-failed', 'rebuild-failed') {
            throw "$($Case.Name) failed: $($line.Substring(0, [Math]::Min(4096, $line.Length)))"
        }
    }
    throw "$($Case.Name) did not report '$Name'."
}

function Wait-ToolExit($Case, [int] $Code, [int] $Seconds) {
    Assert-True ($Case.Process.WaitForExit($Seconds * 1000)) "$($Case.Name) did not exit within $Seconds seconds."
    if ($Case.Process.ExitCode -ne $Code) {
        $errorText = $Case.Error.WaitAsync([TimeSpan]::FromSeconds(5)).GetAwaiter().GetResult()
        throw "$($Case.Name) exited $($Case.Process.ExitCode), expected $Code. $errorText"
    }
}

function Request-Shutdown($Case) {
    $Case.Process.StandardInput.WriteLine('{"schemaVersion":"1.0","command":"shutdown","requestId":"fixture"}')
    $Case.Process.StandardInput.Flush()
    $ack = Wait-WatchEvent $Case 'control-ack' 10
    Assert-True ($ack.requestId -ceq 'fixture' -and $ack.success) "$($Case.Name) rejected shutdown."
    $null = Wait-WatchEvent $Case 'shutdown' 15
    Wait-ToolExit $Case 0 15
}

function Assert-FactoryOwner($Case) {
    $ownerId = [int][IO.File]::ReadAllText((Join-Path $Case.Root 'host.pid'))
    Assert-True ($ownerId -eq $Case.Process.Id) "$($Case.Name) ran the factory outside the managed CLI."
}

function Assert-FactoryLogs($Case) {
    $logs = $Case.Error.WaitAsync([TimeSpan]::FromSeconds(5)).GetAwaiter().GetResult()
    Assert-True ($logs.Contains('fixture stdout') -and $logs.Contains('fixture stderr')) 'The CLI lost factory output.'
    Assert-True (!$logs.Contains('beyond the limit') -and $logs.Length -lt 16KB) 'The CLI leaked oversized worker diagnostics.'
}

function Get-Preview($Startup) {
    $body = (Invoke-WebRequest "$($Startup.url)/fixture.html" -NoProxy -TimeoutSec 5).Content
    Assert-True ($body.Contains('Rendered fixture') -and $body -match '<footer[^>]*>([a-f0-9]{32})</footer>') 'Expected rendered content and factory identity.'
    return $Matches[1]
}

function Assert-ParentExit($Parent, $Child, [string] $Name) {
    $Parent.Kill()
    Assert-True ($Parent.WaitForExit(10000)) "$Name parent did not exit."
    if ($killWithParent) {
        Assert-True ($Child.WaitForExit(10000)) "$Name child survived its parent."
    } else {
        Assert-True (!$Child.WaitForExit(1000)) "$Name child unexpectedly exited with its parent."
        $Child.Kill($true)
        Assert-True ($Child.WaitForExit(10000)) "$Name child could not be cleaned up."
    }
    Write-Host "$platform $framework $Name parent exit verified (automatic child termination=$killWithParent)."
}

try {
    $null = New-Item -ItemType Directory -Path $site
    Copy-Item -LiteralPath (Join-Path $repo 'tests/fixtures/process-lifetime/Factory.cs') -Destination $site
    $references = foreach ($assembly in 'LithoSharp', 'LithoSharp.Mdx') {
        $hint = [Security.SecurityElement]::Escape((Join-Path $toolDirectory ($assembly + '.dll')))
        "<Reference Include=`"$assembly`"><HintPath>$hint</HintPath></Reference>"
    }
    [IO.File]::WriteAllText($project, @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$framework</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>$references</ItemGroup>
</Project>
"@)

    $build = Start-Case 'build-capture' 'build' 'capture'
    $response = $build.Output.ReadToEndAsync()
    Wait-ToolExit $build 0 90
    $result = $response.WaitAsync([TimeSpan]::FromSeconds(5)).GetAwaiter().GetResult() | ConvertFrom-Json
    Assert-True $result.success 'The CLI did not return the successful site response.'
    Assert-FactoryOwner $build
    Assert-FactoryLogs $build
    Assert-True ([IO.File]::ReadAllText((Join-Path $build.Root 'output/fixture.html')).Contains('Rendered fixture')) 'Missing worker output.'

    $watch = Start-Case 'watch-restart' 'serve' 'ordinary'
    $startup = Wait-WatchEvent $watch 'startup' 90
    Assert-FactoryOwner $watch
    $identity = Get-Preview $startup
    $barrier = Invoke-RestMethod "$($startup.url)/_lithosharp/watch-barrier" -Method Post -NoProxy -TimeoutSec 15
    [IO.File]::WriteAllText((Join-Path $site 'Restart.cs'), 'internal sealed class Restart { }')
    $restart = Wait-WatchEvent $watch 'rebuild-succeeded' 45
    Assert-True ($restart.generation -gt $barrier.generation -and $restart.watch.inputRevision -gt $barrier.watch.inputRevision -and
        $restart.watch.ownerId -ceq $barrier.watch.ownerId -and $restart.watch.previousHostId -ceq $barrier.watch.hostId -and
        $restart.watch.hostId -cne $barrier.watch.hostId -and ($restart.watch.restartReasons -band 32) -and
        !$watch.Process.HasExited -and (Get-Preview $startup) -cne $identity) 'The recompile did not replace the factory while serving.'
    Request-Shutdown $watch
    Assert-FactoryLogs $watch
    Write-Host "$platform $framework in-process watch factory replacement verified."

    foreach ($scenario in 'cancel', 'rebuild') {
        $cancelled = Start-Case "watch-$scenario" 'serve' $scenario
        if ($scenario -eq 'rebuild') {
            $startup = Wait-WatchEvent $cancelled 'startup' 90
            $identity = Get-Preview $startup
            [IO.File]::WriteAllText((Join-Path $site 'Trigger.txt'), 'rebuild')
            $null = Wait-WatchEvent $cancelled 'rebuild-started' 30
        }
        $worker = Wait-FixtureProcess $cancelled 'worker'
        $holder = Wait-FixtureProcess $cancelled 'holder'
        Assert-FactoryOwner $cancelled
        if ($scenario -eq 'rebuild') {
            Assert-True ((Get-Preview $startup) -ceq $identity) 'The in-flight render displaced the last good preview.'
        }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        Request-Shutdown $cancelled
        Assert-True ($worker.WaitForExit(10000) -and $holder.WaitForExit(10000)) 'Watch cancellation left part of its tree running.'
        Write-Host "$platform $framework watch $scenario cancelled and its tree exited in $($timer.ElapsedMilliseconds) ms."
    }

    foreach ($command in 'build', 'serve') {
        $owner = Start-Case "$command-parent-exit" $command 'owner'
        $worker = Wait-FixtureProcess $owner 'worker'
        Assert-FactoryOwner $owner
        Assert-ParentExit $owner.Process $worker "$command MDX worker"
    }

    $failed = Start-Case 'worker-exit' 'build' 'owner'
    $response = $failed.Output.ReadToEndAsync()
    $worker = Wait-FixtureProcess $failed 'worker'
    $worker.Kill()
    Wait-ToolExit $failed 1 15
    $failure = $response.WaitAsync([TimeSpan]::FromSeconds(5)).GetAwaiter().GetResult()
    Assert-True ($failure.Contains('LSMDX002') -and !($failure | ConvertFrom-Json).success) 'The CLI did not report the unexpected worker exit.'
    Assert-True (!(Test-Path -LiteralPath (Join-Path $failed.Root 'output/fixture.html'))) 'A failed worker published content.'

    $pipes = Start-Case 'build-pipes' 'build' 'pipes'
    $response = $pipes.Output.ReadToEndAsync()
    $holder = Wait-FixtureProcess $pipes 'holder'
    $worker = Wait-FixtureProcess $pipes 'initial'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    [IO.File]::WriteAllText((Join-Path $pipes.Root 'release'), 'complete')
    Wait-ToolExit $pipes 0 15
    Assert-True $worker.HasExited 'The CLI returned before its direct worker exited.'
    $result = $response.WaitAsync([TimeSpan]::FromSeconds(5)).GetAwaiter().GetResult() | ConvertFrom-Json
    Assert-True ($result.success -and [IO.File]::ReadAllText((Join-Path $pipes.Root 'output/fixture.html')).Contains('Rendered fixture')) 'The CLI lost the worker response with inherited pipes.'
    Assert-FactoryLogs $pipes
    Write-Host "$platform $framework build completed $($timer.ElapsedMilliseconds) ms after the inherited pipes were observed."
} finally {
    $cleanup = foreach ($running in $processes) {
        try {
            if (!$running.HasExited) {
                $running.Kill($true)
                Assert-True ($running.WaitForExit(10000)) "Fixture process $($running.Id) did not exit during cleanup."
            }
        } catch { $_ } finally { $running.Dispose() }
    }
    if ($cleanup) { throw $cleanup[0] }
    $resolved = [IO.Path]::GetFullPath($fixture)
    Assert-True ([IO.Path]::GetDirectoryName($resolved) -eq $temporaryParent -and [IO.Path]::GetFileName($resolved).StartsWith('process-lifetime-')) 'Unexpected process fixture location.'
    if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
