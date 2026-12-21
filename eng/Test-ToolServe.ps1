. (Join-Path $PSScriptRoot 'WatchImportedWindow.ps1')
. (Join-Path $PSScriptRoot 'WatchInput.ps1')
function Wait-Until([scriptblock] $Condition, [string] $Description) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 150
    }
    throw "Timed out waiting for $Description. Logs: $logs"
}

function Get-Http([string] $Url, [string] $Method = 'Get') {
    return Invoke-WebRequest -Uri $Url -Method $Method -NoProxy -SkipHttpErrorCheck -TimeoutSec 5
}

function Test-CompletedContentGeneration($Baseline, $Before, $State, [string] $Html, $After, [string] $ExpectedContent) {
    if ($null -eq (ConvertTo-WatchBarrier $Baseline) -or $null -eq (ConvertTo-WatchBarrier $Before) -or
        !(Test-WatchTerminalBarrier $Before $After)) { return $false }
    if ($null -eq $State) { return $false }
    foreach ($name in @('schemaVersion', 'success', 'generation', 'buildReport')) {
        if ($null -eq $State.PSObject.Properties[$name]) { return $false }
    }
    if ($State.schemaVersion -cne '1.0' -or $State.success -isnot [bool] -or !$State.success -or
        ($State.generation -isnot [long] -and $State.generation -isnot [int]) -or
        $null -eq $State.buildReport) { return $false }
    foreach ($name in @('cacheHitCount', 'cacheMissCount')) {
        if ($null -eq $State.buildReport.PSObject.Properties[$name]) { return $false }
        $count = $State.buildReport.$name
        if (($count -isnot [long] -and $count -isnot [int]) -or $count -lt 0) { return $false }
    }
    return $Before.generation -gt $Baseline.generation -and
        $Before.generation -eq $State.generation -and $State.generation -eq $After.generation -and
        $Before.watch.ownerId -ceq $Baseline.watch.ownerId -and $Before.watch.hostId -ceq $Baseline.watch.hostId -and
        $Before.watch.previousHostId -ceq $Baseline.watch.hostId -and $Before.watch.restartReasons -eq 0 -and
        $Before.watch.inputRevision -gt $Baseline.watch.inputRevision -and $Html.Contains($ExpectedContent)
}

function Get-AssetRevision([string] $Html) {
    if ($Html -cnotmatch 'data-ls-assets="([a-f0-9]{64})"') { throw 'Missing preview asset revision.' }
    return $Matches[1]
}

function Wait-Sse([string] $Event) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        $read = $sseReader.ReadLineAsync()
        $remaining = [Math]::Max(1, [int](($TimeoutSeconds - $watch.Elapsed.TotalSeconds) * 1000))
        if (!$read.Wait($remaining)) { throw "Timed out waiting for SSE '$Event'." }
        $line = $read.GetAwaiter().GetResult()
        if ($null -eq $line) { throw 'The SSE connection ended unexpectedly.' }
        if ($line -eq "data: $Event") { return }
    }
    throw "Did not receive SSE '$Event'."
}

$controllerPath = Join-Path $fixture 'serve-controller.ps1'
[IO.File]::WriteAllText($controllerPath, @'
param([string] $Mode, [string] $Tool, [string] $Project, [string] $Output, [string] $PidFile, [int] $Port, [int] $SignalPid, [string] $Format)
$ErrorActionPreference = 'Stop'
if ($IsWindows) {
    Add-Type -TypeDefinition @"
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class ToolTestConsole {
    private delegate bool Handler(uint signal);
    private static readonly Handler Ignore = signal => true;
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool AllocConsole();
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool GenerateConsoleCtrlEvent(uint signal, uint group);
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool SetConsoleCtrlHandler(Handler handler, bool add);
    [DllImport("kernel32.dll")] private static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    public static void Create() {
        FreeConsole();
        if (!AllocConsole()) throw new Win32Exception(Marshal.GetLastWin32Error());
        ShowWindow(GetConsoleWindow(), 0);
        SetConsoleCtrlHandler(Ignore, true);
    }
    public static void Signal(int processId) {
        FreeConsole();
        if (!AttachConsole((uint)processId)) throw new Win32Exception(Marshal.GetLastWin32Error());
        SetConsoleCtrlHandler(Ignore, true);
        if (!GenerateConsoleCtrlEvent(0, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        System.Threading.Thread.Sleep(300);
        FreeConsole();
    }
}
"@
}
if ($Mode -eq 'signal') {
    if ($IsWindows) { [ToolTestConsole]::Signal($SignalPid) }
    else {
        $signalStart = [Diagnostics.ProcessStartInfo]::new('kill')
        $signalStart.UseShellExecute = $false
        foreach ($argument in @('-INT', $SignalPid.ToString())) { $signalStart.ArgumentList.Add($argument) }
        $signal = [Diagnostics.Process]::Start($signalStart)
        $signal.WaitForExit()
        exit $signal.ExitCode
    }
    exit 0
}
if ($IsWindows) { [ToolTestConsole]::Create() }
$start = [Diagnostics.ProcessStartInfo]::new('dotnet')
$start.UseShellExecute = $false
$start.CreateNoWindow = !$IsWindows
$start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
foreach ($argument in @($Tool, 'serve', $Project, '-c', 'Release', '-o', $Output, '--port', $Port.ToString())) { $start.ArgumentList.Add($argument) }
if ($Format) { $start.ArgumentList.Add('--format'); $start.ArgumentList.Add($Format) }
$server = [Diagnostics.Process]::Start($start)
[IO.File]::WriteAllText($PidFile, $server.Id.ToString())
$stdout = $server.StandardOutput.ReadToEndAsync()
$stderr = $server.StandardError.ReadToEndAsync()
try {
    $server.WaitForExit()
    [Console]::Out.Write($stdout.GetAwaiter().GetResult())
    [Console]::Error.Write($stderr.GetAwaiter().GetResult())
    exit $server.ExitCode
}
finally {
    if (!$server.HasExited) { $server.Kill($true); $server.WaitForExit() }
    $server.Dispose()
}
'@)
Write-Host 'Checking serve, rebuilds, diagnostics, traversal, and cancellation...'
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$url = "http://127.0.0.1:$port"
$serverOutput = Join-Path $site 'server-output'
$null = New-Item -ItemType Directory -Path $serverOutput
$public = Join-Path $site 'public'
$null = New-Item -ItemType Directory -Path $public
$assetPath = Join-Path $public 'status.txt'
[IO.File]::WriteAllText($assetPath, 'asset-v1')
$serverPidPath = Join-Path $fixture 'server.pid'
$pwsh = (Get-Process -Id $PID).Path
$server = Start-TestProcess $pwsh @('-NoProfile', '-File', $controllerPath, '-Mode', 'serve', '-Tool', $ToolPath,
    '-Project', $project, '-Output', $serverOutput, '-PidFile', $serverPidPath, '-Port', $port.ToString(), '-Format', 'json') 'serve'
Wait-Until {
    if ($server.Process.HasExited) { throw "Serve exited before listening: $($server.Error.GetAwaiter().GetResult())" }
    try { return (Get-Http "$url/typed/one/").StatusCode -eq 200 } catch { return $false }
} 'serve startup'
$html = (Get-Http "$url/typed/one/").Content
Assert-True ($html.Contains('src="/_lithosharp/reload.js"') -and $html.Contains('layout-v1')) 'Serve omitted HTML reload injection or custom layout.'
$assetRevision = Get-AssetRevision $html
Assert-True ((Get-Http "$url/status.txt").Content -ceq 'asset-v1') 'The initial preview omitted the public asset.'
$reloadClient = Get-Http "$url/_lithosharp/reload.js"
Assert-True ($reloadClient.StatusCode -eq 200 -and $reloadClient.Content.Contains("EventSource('/_lithosharp/reload')")) 'Serve omitted the external reload client.'
Assert-True ((Get-Snapshot $serverOutput) -ceq '{}') 'Memory-only preview wrote production files.'

$handler = [Net.Http.HttpClientHandler]::new()
$handler.UseProxy = $false
$http = [Net.Http.HttpClient]::new($handler)
$http.Timeout = [Threading.Timeout]::InfiniteTimeSpan
$request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, "$url/_lithosharp/reload")
$connect = $http.SendAsync($request, [Net.Http.HttpCompletionOption]::ResponseHeadersRead)
Assert-True ($connect.Wait(10000)) 'SSE endpoint did not send headers.'
$sseResponse = $connect.GetAwaiter().GetResult()
Assert-True ([int]$sseResponse.StatusCode -eq 200) 'SSE connection failed.'
$sseReader = [IO.StreamReader]::new($sseResponse.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
$beforeContentEdit = $null
Wait-Until {
    try {
        $script:beforeContentEdit = (Get-Http "$url/_lithosharp/watch-barrier" -Method 'Post').Content | ConvertFrom-Json
        return $beforeContentEdit.success
    } catch { return $false }
} 'completed generation before content edit'
[IO.File]::WriteAllText((Join-Path $site 'one.txt'), 'content-v2')
Wait-Sse 'reload'
$completedContentState = $null
Wait-Until {
    try {
        $before = (Get-Http "$url/_lithosharp/watch-barrier" -Method 'Post').Content | ConvertFrom-Json
        $observed = (Get-Http "$url/_lithosharp/diagnostics").Content | ConvertFrom-Json
        $observedHtml = (Get-Http "$url/typed/one/").Content
        $after = (Get-Http "$url/_lithosharp/watch-barrier" -Method 'Post').Content | ConvertFrom-Json
    } catch { return $false }
    if (!(Test-CompletedContentGeneration $beforeContentEdit $before $observed $observedHtml $after 'content-v2')) { return $false }
    Assert-True ((Get-AssetRevision $observedHtml) -ceq $assetRevision) 'A text-only edit invalidated public assets.'
    $script:completedContentState = $observed
    return $true
} 'content HTML and counts from the same completed generation'
$state = $completedContentState
Assert-True ($state.success -and $state.buildReport.cacheHitCount -gt 0 -and ($state.buildReport.cacheHitCount + $state.buildReport.cacheMissCount) -eq 2) 'Content rebuild failed to reuse the unmodified page or count both pages.'

$beforeAsset = Invoke-RestMethod "$url/_lithosharp/watch-barrier" -Method Post -NoProxy -TimeoutSec $TimeoutSeconds
$null = Invoke-WatchInputEdit { [IO.File]::WriteAllText($assetPath, 'asset-v2') }
Wait-Sse 'reload'
Wait-Until {
    $before = Invoke-RestMethod "$url/_lithosharp/watch-barrier" -Method Post -NoProxy -TimeoutSec $TimeoutSeconds
    $asset = Get-Http "$url/status.txt"
    $currentHtml = (Get-Http "$url/typed/one/").Content
    $after = Invoke-RestMethod "$url/_lithosharp/watch-barrier" -Method Post -NoProxy -TimeoutSec $TimeoutSeconds
    if (!(Test-WatchTerminalBarrier $before $after) -or $before.generation -le $beforeAsset.generation) { return $false }
    Assert-True ($before.watch.ownerId -ceq $beforeAsset.watch.ownerId -and $before.watch.hostId -ceq $beforeAsset.watch.hostId -and
        $before.watch.restartReasons -eq 0 -and $before.watch.inputRevision -gt $beforeAsset.watch.inputRevision) 'A public file edit restarted the factory or reused a stale revision.'
    return $asset.StatusCode -eq 200 -and $asset.Content -ceq 'asset-v2' -and (Get-AssetRevision $currentHtml) -cne $assetRevision
} 'reloaded public assets with a new revision'

$source = $source.Replace('layout-v1', 'layout-v2')
$null = Invoke-WatchInputEdit { [IO.File]::WriteAllText($sourcePath, $source) }
Wait-Sse 'reload'
Wait-Until { (Get-Http "$url/typed/one/").Content.Contains('layout-v2') } 'C# layout rebuild'
$beforeError = Get-Snapshot $serverOutput
$compileFailureWatch = [Diagnostics.Stopwatch]::StartNew()
$null = Invoke-WatchInputEdit { [IO.File]::WriteAllText($sourcePath, $source + "`nthis is invalid C#;`n") }
Wait-Sse 'error'
$compileFailureWatch.Stop()
$failedBarrier = Invoke-RestMethod "$url/_lithosharp/watch-barrier" -Method Post -NoProxy -TimeoutSec $TimeoutSeconds
$state = (Get-Http "$url/_lithosharp/diagnostics").Content | ConvertFrom-Json
Assert-True (!$failedBarrier.success -and !$state.success -and $state.generation -eq $failedBarrier.generation -and
    $state.error.Contains('LSC7002') -and ($failedBarrier.watch.restartReasons -band 32)) 'Compile error did not reach diagnostics endpoint.'
Assert-True ($beforeError -ceq (Get-Snapshot $serverOutput)) 'Compile failure changed the previous output.'
Assert-True ((Get-Http "$url/typed/one/").Content.Contains('layout-v2')) 'Serve lost the last successful page after compile failure.'

$probeResponse = $null
$probeReader = $null
$probeRead = $null
try {
    $probeRequest = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, "$url/_lithosharp/reload")
    $probeConnect = $http.SendAsync($probeRequest, [Net.Http.HttpCompletionOption]::ResponseHeadersRead)
    Assert-True ($probeConnect.Wait(10000)) 'Ignore-path probe could not connect to SSE.'
    $probeResponse = $probeConnect.GetAwaiter().GetResult()
    $probeReader = [IO.StreamReader]::new($probeResponse.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
    foreach ($expected in @(': connected', '')) {
        $line = $probeReader.ReadLineAsync()
        Assert-True ($line.Wait(10000) -and $line.GetAwaiter().GetResult() -ceq $expected) 'Unexpected SSE connection preamble.'
    }
    $probeRead = $probeReader.ReadLineAsync()
    [IO.File]::WriteAllText((Join-Path $serverOutput 'unowned-watch-probe.txt'), 'Output changes remain ignored after a failed build.')
    $quietMilliseconds = [int][Math]::Min($TimeoutSeconds * 1000, [Math]::Max(2000, $compileFailureWatch.Elapsed.TotalMilliseconds * 2 + 500))
    Assert-True (!$probeRead.Wait($quietMilliseconds)) 'Writing ignored output after a compile failure caused another rebuild/SSE event.'
    $afterOutput = Invoke-RestMethod "$url/_lithosharp/watch-barrier" -Method Post -NoProxy -TimeoutSec $TimeoutSeconds
    Assert-True ($afterOutput.generation -eq $failedBarrier.generation -and $afterOutput.watch.inputRevision -eq $failedBarrier.watch.inputRevision) 'Ignored output was admitted after compiler failure.'
}
finally {
    if ($probeReader) { $probeReader.Dispose() }
    if ($probeResponse) { $probeResponse.Dispose() }
    if ($probeRead -and $probeRead.IsFaulted) { $null = $probeRead.Exception }
}
$null = Invoke-WatchInputEdit { [IO.File]::WriteAllText($sourcePath, $source) }
Wait-Sse 'reload'
$recovered = Invoke-RestMethod "$url/_lithosharp/watch-barrier" -Method Post -NoProxy -TimeoutSec $TimeoutSeconds
Assert-True ($recovered.success -and $recovered.generation -gt $failedBarrier.generation -and
    $recovered.watch.hostId -cne $failedBarrier.watch.hostId -and $recovered.watch.ownerId -ceq $failedBarrier.watch.ownerId) 'Compiler recovery did not replace the failed factory generation.'

$outside = Join-Path $fixture 'outside'
$null = New-Item -ItemType Directory -Path $outside
[IO.File]::WriteAllText((Join-Path $outside 'secret.txt'), 'OUTSIDE_TOOL_TEST_SECRET')
foreach ($path in @('/%2e%2e%2foutside%2fsecret.txt', '/..%5coutside%5csecret.txt')) {
    $response = Get-Http ($url + $path)
    Assert-True ($response.StatusCode -ne 200 -and !$response.Content.Contains('OUTSIDE_TOOL_TEST_SECRET')) "Traversal was served: $path"
}
$link = Join-Path $serverOutput 'outside-link'
$null = New-Item -ItemType $(if ($IsWindows) { 'Junction' } else { 'SymbolicLink' }) -Path $link -Target $outside
try {
    $response = Get-Http "$url/outside-link/secret.txt"
    Assert-True ($response.StatusCode -eq 404 -and !$response.Content.Contains('OUTSIDE_TOOL_TEST_SECRET')) 'Serve followed an outside directory link.'
}
finally { Remove-Item -LiteralPath $link -Force }

[IO.File]::WriteAllText((Join-Path $site 'wait.flag'), 'wait')
$factoryPidPath = Join-Path $fixture 'active-host.pid'
Wait-Until { (Test-Path -LiteralPath $factoryPidPath) -and (Get-Content -LiteralPath $factoryPidPath -Raw) } 'waiting in-process factory'
$hostPid = [int](Get-Content -LiteralPath $factoryPidPath -Raw)
$toolPid = [int](Get-Content -LiteralPath $serverPidPath -Raw)
Assert-True ($hostPid -eq $toolPid) 'Factory did not execute inside the managed process.'
if ($SkipCancellation) {
    Write-Host 'Skipping the console-signal cancellation check (-SkipCancellation).'
    Stop-TestProcess $server
}
else {
    $signal = Start-TestProcess $pwsh @('-NoProfile', '-File', $controllerPath, '-Mode', 'signal', '-SignalPid', $toolPid.ToString()) 'cancel'
    $null = Complete-TestProcess $signal
    $null = Complete-TestProcess $server @(0, 130)
}
Assert-True ($null -eq (Get-Process -Id $toolPid -ErrorAction SilentlyContinue)) 'Serve process remained alive after cancellation.'
Remove-Item -LiteralPath (Join-Path $site 'wait.flag') -ErrorAction SilentlyContinue
if ($sseReader) { $sseReader.Dispose(); $sseReader = $null }
if ($sseResponse) { $sseResponse.Dispose(); $sseResponse = $null }
if ($http) { $http.Dispose(); $http = $null }

$conflictListener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$conflictListener.Start()
$conflictPort = $conflictListener.LocalEndpoint.Port
try {
    $conflictOut = Invoke-Dotnet -Arguments @($ToolPath, 'serve', $project, '-c', 'Release', '-o', (Join-Path $site 'conflict-output'), '--port', $conflictPort.ToString(), '--format', 'json') -ExpectedExit 1
    $conflictLines = @($conflictOut -split "`r?`n" | Where-Object { ![string]::IsNullOrWhiteSpace($_) })
    Assert-True ($conflictLines.Count -eq 1) 'Port conflict did not emit a single machine event.'
    $conflictEvent = $conflictLines[0] | ConvertFrom-Json
    Assert-True ($conflictEvent.event -eq 'startup-failed' -and $conflictEvent.schemaVersion -eq '1.0' -and $conflictEvent.success -eq $false) 'Port conflict omitted structured startup-failed.'
} finally { $conflictListener.Stop() }
$oneBackup = Get-Content -LiteralPath (Join-Path $site 'one.txt') -Raw
Remove-Item -LiteralPath (Join-Path $site 'one.txt')
try {
    $failOut = Invoke-Dotnet -Arguments @($ToolPath, 'serve', $project, '-c', 'Release', '-o', (Join-Path $site 'fail-output'), '--port', '0', '--format', 'json') -ExpectedExit 1
    $failEvent = ($failOut -split "`r?`n" | Where-Object { ![string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1) | ConvertFrom-Json
    Assert-True ($failEvent.event -eq 'startup-failed' -and $failEvent.schemaVersion -eq '1.0') 'Initial build failure omitted structured startup-failed.'
} finally { [IO.File]::WriteAllText((Join-Path $site 'one.txt'), $oneBackup) }
if ($SkipCancellation) {
    Write-Host 'Skipping the machine console-signal shutdown check (-SkipCancellation).'
}
else {
    $gmListener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $gmListener.Start()
    $gmPort = $gmListener.LocalEndpoint.Port
    $gmListener.Stop()
    $gmUrl = "http://127.0.0.1:$gmPort"
    $gmOutput = Join-Path $site 'server-grace-output'
    $gmPidFile = Join-Path $fixture 'grace-machine.pid'
    $gmServer = Start-TestProcess $pwsh @('-NoProfile', '-File', $controllerPath, '-Mode', 'serve', '-Tool', $ToolPath,
        '-Project', $project, '-Output', $gmOutput, '-PidFile', $gmPidFile, '-Port', $gmPort.ToString(), '-Format', 'json') 'serve-machine'
    Wait-Until {
        if ($gmServer.Process.HasExited) { throw "Machine serve exited before listening." }
        try { return (Get-Http "$gmUrl/typed/one/").StatusCode -eq 200 } catch { return $false }
    } 'machine graceful startup'
    $gmToolPid = [int](Get-Content -LiteralPath $gmPidFile -Raw)
    $gmSignal = Start-TestProcess $pwsh @('-NoProfile', '-File', $controllerPath, '-Mode', 'signal', '-SignalPid', $gmToolPid.ToString()) 'cancel-machine'
    $null = Complete-TestProcess $gmSignal
    $gmStdout = Complete-TestProcess $gmServer @(0, 130)
    $gmLines = @($gmStdout -split "`r?`n" | Where-Object { ![string]::IsNullOrWhiteSpace($_) -and !$_.StartsWith('WARNING:') })
    foreach ($line in $gmLines) { try { $null = $line | ConvertFrom-Json } catch { throw "Graceful machine stdout was not pure JSON Lines: $line" } }
    $gmParsed = @($gmLines | ForEach-Object { $_ | ConvertFrom-Json })
    Assert-True (($gmParsed | Where-Object { $_.event -eq 'startup' }).Count -eq 1) 'Graceful machine run omitted startup.'
    Assert-True (($gmParsed | Where-Object { $_.event -eq 'shutdown' }).Count -eq 1) 'Graceful machine run omitted shutdown.'
    $gmStartup = $gmParsed | Where-Object { $_.event -eq 'startup' } | Select-Object -First 1
    Assert-True ($gmStartup.url -eq $gmUrl -and $gmStartup.actualPort -eq $gmPort) 'Graceful machine startup URL did not match selected port.'
    Assert-True ($null -eq (Get-Process -Id $gmToolPid -ErrorAction SilentlyContinue)) 'Machine serve remained alive after cancellation.'
}
