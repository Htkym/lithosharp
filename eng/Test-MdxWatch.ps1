[CmdletBinding()]
param([ValidateRange(30, 600)] [int] $TimeoutSeconds = 180,
    [ValidateRange(5, 1000)] [int] $StressEdits = 20,
    [ValidateRange(0, 120)] [int] $SoakMinutes = 0,
    [ValidateSet('net10.0', 'net11.0')] [string] $Framework)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$frameworks = if ($Framework) { $Framework } else { 'net10.0', 'net11.0' }
foreach ($target in $frameworks) {
    $toolPath = Join-Path $repo "src/LithoSharp.Tool/bin/Release/$target/LithoSharp.Tool.dll"
    if (!(Test-Path -LiteralPath $toolPath -PathType Leaf)) {
        throw "Missing $target watch fixture DLL at $toolPath."
    }
}
if (!$Framework) {
    foreach ($target in $frameworks) {
        & $PSCommandPath @PSBoundParameters -Framework $target
    }
    return
}

Write-Host "Checking MDX watch for $Framework..."
. (Join-Path $PSScriptRoot 'WatchImportedWindow.ps1')
. (Join-Path $PSScriptRoot 'WatchInput.ps1')
$fixture = Join-Path $repo ('.tmp/mdx-watch-' + [Guid]::NewGuid().ToString('N'))
$project = Join-Path $fixture 'site'
$content = Join-Path $project 'content'
$null = New-Item -ItemType Directory -Path $content
$mdxProject = [Security.SecurityElement]::Escape((Join-Path $repo 'src/LithoSharp.Mdx/LithoSharp.Mdx.csproj'))
[IO.File]::WriteAllText((Join-Path $project 'Watch.csproj'), "<Project Sdk=`"Microsoft.NET.Sdk`"><PropertyGroup><TargetFramework>$Framework</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><ProjectReference Include=`"$mdxProject`" /></ItemGroup></Project>")
$worker = (Join-Path $repo 'src/LithoSharp.Mdx/worker').Replace('\', '/')
$factory = @"
using LithoSharp;
using LithoSharp.Configuration;
using LithoSharp.Mdx;
public sealed class WatchFactory : ISiteFactory {
 public Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default) =>
    Task.FromResult(new DocsSite {
        Site = new SiteSettings(), RoutePrefix = "guide", UrlStyle = "clean", Renderer = renderer
    });
 private readonly WatchRenderer renderer = new();
}
internal sealed class WatchRenderer : IMarkdownRenderer, IAsyncDisposable {
 private readonly MdxRenderer inner = new("$worker");
 public ValueTask DisposeAsync() => inner.DisposeAsync();
 private readonly string identity = Guid.NewGuid().ToString("N");
 private int sequence;
 public void Configure(string basePath, IReadOnlyDictionary<string, NavigationEntry> routes) =>
    inner.Configure(basePath, routes);
 public IReadOnlyDictionary<string, byte[]> Assets => inner.Assets;
 public async Task<HtmlNode> RenderAsync(string root, string path, string body, CancellationToken token) {
    var tree = await inner.RenderAsync(root, path, body, token);
    return HtmlNode.Element("div", tree).With(("data-watch-renderer", identity + "-" + (++sequence)));
 }
}
"@
$factoryPath = Join-Path $project 'Factory.cs'
[IO.File]::WriteAllText($factoryPath, $factory)
$pagePath = Join-Path $content 'index.mdx'
$source = "---`ntitle: Watch`n---`nimport Counter from './Counter.jsx';`n`n# Watch`n`n<Counter />`n"
[IO.File]::WriteAllText($pagePath, $source)
$componentPath = Join-Path $content 'Counter.jsx'
$component = "import {useState} from 'react';export default function Counter(){const [n,set]=useState(1);return <button onClick={()=>set(n+1)}>Count {n}</button>}"
[IO.File]::WriteAllText($componentPath, $component)
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()
$origin = "http://127.0.0.1:$port"
$start = [Diagnostics.ProcessStartInfo]::new('dotnet')
$start.UseShellExecute = $false; $start.CreateNoWindow = $true
$start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
$start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
# Only this owned watch process and its hosts receive the bounded capture.
# Place it outside the watched site so diagnostics cannot trigger rebuilds.
$lifecyclePath = Join-Path $fixture 'watch-lifecycle.jsonl'
[IO.File]::WriteAllText($lifecyclePath, '', [Text.UTF8Encoding]::new($false))
$start.Environment['LITHOSHARP_WATCH_DIAGNOSTICS_FILE'] = $lifecyclePath
$start.Environment['LITHOSHARP_WATCH_DIAGNOSTICS_UNTIL'] = [DateTimeOffset]::UtcNow.AddMinutes(5).ToUnixTimeMilliseconds().ToString([Globalization.CultureInfo]::InvariantCulture)
foreach ($argument in @($toolPath, 'serve', (Join-Path $project 'Watch.csproj'), '-c', 'Release', '--port', "$port", '--format', 'json')) { $start.ArgumentList.Add($argument) }
$process = $null; $stdout = $null; $stderr = $null; $stdoutReader = $null
# Only known scalar observations leave the owned fixture. Raw output stays local.
$watchEvidence = [ordered]@{ schemaVersion = 1; outcome = 'RUNNING'; failureCategory = $null; warmupBaselineGeneration = $null; warmupCompletedGeneration = $null; importedEditBaselineGeneration = $null; errorRecovery = [Collections.Generic.List[object]]::new(); droppedPolls = 0; stdoutCaptured = $false; stderrCaptured = $false; cleanupCompleted = $false; cleanupFailures = [Collections.Generic.List[string]]::new(); polls = [Collections.Generic.List[object]]::new() }
$pollPage = $null; $pollState = $null; $activeFailure = $null; $cleanupFailure = $null
$liveTerminalEvents = [Collections.Generic.List[object]]::new()
$liveLastGeneration = $null; $livePendingBuild = $false; $liveStartupSeen = $false; $liveShutdownSeen = $false; $liveDroppedTerminals = 0
$script:watchEvidence.importedEditWitness = $null
$script:watchEvidence.importedEditBarrier = $null
$script:watchEvidence.importedEditClassification = $null
$script:watchEvidence.importedEditMarker = $null
$script:watchEvidence.importedEditRecoveries = [Collections.Generic.List[object]]::new()
$script:watchEvidence.recoveryWarmup = $null
$script:watchEvidence.inputEditRetries = 0
function Record-WatchCleanupFailure([string] $Stage, [Management.Automation.ErrorRecord] $Failure) {
    if ($null -eq $script:cleanupFailure) { $script:cleanupFailure = $Failure }
    if ($script:watchEvidence.cleanupFailures.Count -lt 16) { $script:watchEvidence.cleanupFailures.Add($Stage) }
    $script:watchEvidence.outcome = 'FAIL'
    if ($null -eq $script:activeFailure) { $script:watchEvidence.failureCategory = 'CLEANUP_FAILURE' }
}
function Known-Count($Value) {
    if (($Value -is [int] -or $Value -is [long]) -and $Value -ge 0) { return $Value }
    return $null
}
function Known-Bool($Value) { if ($Value -is [bool]) { return $Value }; return $null }
function Known-Phase([string] $Value) {
    if ($Value -cmatch '^edit [0-9]+ convergence$') { return 'edit-convergence' }
    if ($Value -cin @('initial MDX build', 'renderer baseline', 'recovered renderer warmup', 'complete recovered-host handoff', 'completed MDX warmup', 'completed imported component rebuild', 'MDX diagnostic', 'MDX recovery', 'C# diagnostic', 'factory restart', 'watch add', 'watch delete', 'watch re-add', 'watch rename', 'watch rename cleanup', 'continuous edits convergence', 'stale coalescing', 'long-use MDX diagnostic', 'long-use recovery')) { return $Value }
    return 'unknown'
}
function Add-WatchPoll([string] $Description, [long] $ElapsedMilliseconds, [bool] $Passed) {
    if ($script:watchEvidence.polls.Count -eq 1024) { $script:watchEvidence.polls.RemoveAt(0); $script:watchEvidence.droppedPolls++ }
    $generation = if ($null -ne $script:pollState) { $script:pollState.generation } else { $null }
    $baseline = $script:watchEvidence.importedEditBaselineGeneration
    $script:watchEvidence.polls.Add([ordered]@{
        phase = Known-Phase $Description; elapsedMilliseconds = $ElapsedMilliseconds; conditionPassed = $Passed
        page = $script:pollPage; state = $script:pollState
        generationAdvanced = if ($null -ne $generation -and $null -ne $baseline) { $generation -gt $baseline } else { $null }
        contentConverged = if ($null -ne $script:pollPage) { $script:pollPage.count2 } else { $null }
        strictReuseSatisfied = if ($null -ne $script:watchEvidence.importedEditClassification) { $script:watchEvidence.importedEditClassification.normalReuseProven } else { $null }
    })
}
function Receive-WatchMachineEvents {
    if ($null -eq $script:stdoutReader) { return }
    if ($script:stdoutReader.Completion.IsFaulted -or $script:stdoutReader.Invalid) {
        $script:watchEvidence.failureCategory = 'LIVE_MACHINE_WITNESS_INVALID'
        throw 'Live machine stream failed, overflowed or exceeded its line bound.'
    }
    foreach ($line in $script:stdoutReader.TakePending()) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $record = ConvertFrom-Json -InputObject $line -ErrorAction Stop
        if ($record -isnot [pscustomobject] -or $record.schemaVersion -isnot [string] -or $record.event -isnot [string] -or $record.schemaVersion -cne '1.0' -or $record.event -cnotin @('startup', 'rebuild-started', 'rebuild-succeeded', 'rebuild-failed', 'shutdown')) { throw 'Unknown live machine event schema.' }
        if ($record.event -ceq 'rebuild-started') {
            if (!$script:liveStartupSeen -or $script:livePendingBuild -or (Known-Count $record.generation) -ne $script:liveLastGeneration + 1) { throw 'Unexpected live rebuild-started sequence.' }
            $script:livePendingBuild = $true; continue
        }
        if ($record.event -ceq 'shutdown') { $script:liveShutdownSeen = $true; continue }
        $generation = Known-Count $record.generation
        if ($null -eq $generation -or $generation -lt 1) { throw 'Unknown live machine generation.' }
        if ($record.event -ceq 'startup') {
            if ($script:liveStartupSeen -or $generation -ne 1 -or $null -eq (ConvertTo-WatchWitness $record.watch)) { throw 'Duplicate or unexpected live startup generation.' }
            $script:liveStartupSeen = $true; $script:liveLastGeneration = $generation; continue
        }
        $success = Known-Bool $record.success; $exitCode = Known-Count $record.exitCode
        if (!$script:livePendingBuild -or $generation -ne $script:liveLastGeneration + 1 -or $null -eq $success -or $null -eq $exitCode -or
            ($record.event -ceq 'rebuild-succeeded' -and (!$success -or $exitCode -ne 0)) -or
            ($record.event -ceq 'rebuild-failed' -and $success)) { throw 'Missing, duplicate, conflicting or out-of-order terminal event.' }
        # The bounded tail exceeds the original 1000-edit/80-recovery phase
        # count. Older terminal rows may expire during soak; last-generation
        # sequence checking remains continuous. A required window gap rejects.
        if ($script:liveTerminalEvents.Count -eq 4096) { $script:liveTerminalEvents.RemoveAt(0); $script:liveDroppedTerminals++ }
        $watch = ConvertTo-WatchWitness $record.watch
        if ($null -eq $watch) { throw 'Missing or invalid live watch witness.' }
        $script:liveTerminalEvents.Add([ordered]@{ event = $record.event; generation = $generation; success = $success; exitCode = $exitCode; watch = $watch })
        $script:liveLastGeneration = $generation; $script:livePendingBuild = $false
    }
}
function Write-ImportedEditFailureDiagnostic($Classification, $Barrier, [object[]] $Window, [long] $ObservedGeneration) {
    function Watch-Fields($Value) {
        $row = [ordered]@{ valid = $null -ne (ConvertTo-WatchWitness $Value) }
        foreach ($key in @('ownerId', 'hostId', 'previousHostId')) {
            $fieldValue = Get-WatchField $Value $key
            $row[$key] = if (Test-WatchId $fieldValue) { $fieldValue } else { $null }
        }
        $row.inputRevision = Known-Count (Get-WatchField $Value 'inputRevision')
        $row.restartReasons = Known-Count (Get-WatchField $Value 'restartReasons')
        return $row
    }
    $status = Get-WatchField $Classification 'status'
    $reason = Get-WatchField $Classification 'reason'
    $rows = @($Window | Select-Object -Last 4 | ForEach-Object {
        $eventName = Get-WatchField $_ 'event'
        [ordered]@{
            generation = Known-Count (Get-WatchField $_ 'generation')
            event = if ($eventName -cin @('rebuild-succeeded', 'rebuild-failed')) { $eventName } else { 'unknown' }
            success = Known-Bool (Get-WatchField $_ 'success'); exitCode = Known-Count (Get-WatchField $_ 'exitCode')
            watch = Watch-Fields (Get-WatchField $_ 'watch')
        }
    })
    $diagnostic = [ordered]@{
        schema = 'mdx-imported-edit-failure/1'
        status = if ($status -cin @('INVALID', 'RECOVERY_OBSERVED_REUSE_UNPROVEN')) { $status } else { 'unknown' }
        reason = if ($reason -is [string] -and $reason -cmatch '^[A-Z0-9_]{1,64}$') { $reason } else { 'UNKNOWN' }
        baselineGeneration = Known-Count (Get-WatchField $Barrier 'generation'); observedGeneration = $ObservedGeneration
        barrierWatch = Watch-Fields (Get-WatchField $Barrier 'watch')
        terminalCount = $Window.Count; omittedTerminals = [Math]::Max(0, $Window.Count - 4); terminals = $rows
    }
    Write-Host ('MDX_IMPORTED_EDIT_FAILURE ' + ($diagnostic | ConvertTo-Json -Depth 6 -Compress))
}
function Get-WatchOwnerBarrier([long] $MinimumGeneration) {
    $barrier = Invoke-RestMethod "$origin/_lithosharp/watch-barrier" -Method Post -NoProxy -TimeoutSec 60
    $acknowledged = ConvertTo-WatchBarrier $barrier
    if ($null -eq $acknowledged -or $acknowledged.generation -lt $MinimumGeneration) { throw 'Owner edit barrier is invalid or moved backwards.' }
    return $barrier
}
function Get-WatchRendererBarrier([long] $MinimumGeneration) {
    $script:frozenBarrier = $null
    Wait-For {
        $first = Get-WatchOwnerBarrier $MinimumGeneration
        $null = Page
        $last = Get-WatchOwnerBarrier $first.generation
        if (!(Test-WatchTerminalBarrier $first $last)) { return $false }
        $script:frozenBarrier = $last
        $script:rendererBefore = $script:pollPage
        return $true
    } 'renderer baseline'
    return $script:frozenBarrier
}
function Test-WatchImportedGeneration([switch] $Warmup) {
    Receive-WatchMachineEvents
    $beforeState = State; $before = $script:pollState
    $observedPage = Page; $afterState = State; $after = $script:pollState
    $generation = Known-Count $afterState.generation; $baseline = Known-Count $script:watchEvidence.importedEditBaselineGeneration
    if ($null -eq $baseline -or $baseline -lt 1) { throw 'Unknown imported-edit baseline generation.' }
    if ($null -eq $generation -or $generation -le $baseline -or $before.generation -ne $generation -or
        $before.success -ne $true -or $after.success -ne $true -or $observedPage -notmatch 'Count (<!-- -->)?2') { return $false }
    if ($null -ne $script:watchEvidence.importedEditMarker -and
        !$observedPage.Contains($script:watchEvidence.importedEditMarker)) { return $false }
    Receive-WatchMachineEvents
    # Publication precedes stdout terminal emission; an event not delivered yet
    # is pending, not invented. Retry within the original deadline.
    if ($script:liveShutdownSeen) { throw 'Live shutdown cannot witness a completed imported edit.' }
    if ($script:livePendingBuild -or $script:liveLastGeneration -ne $generation) { return $false }
    $window = @($script:liveTerminalEvents | Where-Object { $_.generation -gt $baseline -and $_.generation -le $generation })
    if ($window.Count -ne $generation - $baseline) { throw 'Imported generation terminal witness window has a gap or overflow.' }
    $closing = Get-WatchOwnerBarrier $generation
    if ($closing.generation -gt $generation) { return $false }
    if (!(Test-WatchTerminalBarrier $window[-1] $closing)) { throw 'Terminal witness disagrees with the owner barrier.' }
    $classification = Get-WatchImportedWindow $script:watchEvidence.importedEditBarrier $window $generation $true $true $script:rendererBefore $script:pollPage -Warmup:$Warmup
    $script:watchEvidence.importedEditClassification = $classification
    if ($classification.status -ceq 'PENDING') { return $false }
    if ($classification.status -ceq 'RECOVERY_OBSERVED_REUSE_UNPROVEN') {
        return $false
    }
    if ($Warmup -and $classification.status -ceq 'WARMUP_COMPLETE') { return $true }
    if ($classification.status -cne 'REUSE_PROVEN') {
        $script:watchEvidence.failureCategory = 'IMPORTED_EDIT_REUSE_FAILED'
        Write-ImportedEditFailureDiagnostic $classification $script:watchEvidence.importedEditBarrier $window $generation
        throw 'Component-edit window has an unknown restart, host change or invalid witness.'
    }
    if ($before.cacheHitCount -ne 1 -or $after.cacheHitCount -ne 1 -or $before.cacheMissCount -ne 0 -or $after.cacheMissCount -ne 0) {
        throw 'A component edit reparsed the unchanged MDX source.'
    }
    $script:watchEvidence.importedEditWitness = $classification
    return $classification.normalReuseProven
}
function Summarize-MachineOutput([string] $Text) {
    $events = [Collections.Generic.List[object]]::new(); $invalid = 0; $dropped = 0
    # Inspect at most the last 1 MiB of characters, then at most 4096 bounded lines.
    $truncated = $Text.Length -gt 1048576
    $tail = if ($truncated) { $Text.Substring($Text.Length - 1048576) } else { $Text }
    $lines = $tail.Split([char]10)
    $startLine = [Math]::Max(0, $lines.Length - 4096)
    for ($lineIndex = $startLine; $lineIndex -lt $lines.Length; $lineIndex++) {
        $line = $lines[$lineIndex]
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        if ($line.Length -gt 65536) { $invalid++; continue }
        try { $record = ConvertFrom-Json -InputObject $line -ErrorAction Stop } catch { $invalid++; continue }
        if ($record.event -isnot [string] -or $record.event -cnotin @('startup', 'rebuild-started', 'rebuild-succeeded', 'rebuild-failed', 'shutdown')) { $invalid++; continue }
        if ($events.Count -eq 256) { $events.RemoveAt(0); $dropped++ }
        $events.Add([ordered]@{ event = $record.event; generation = Known-Count $record.generation; success = Known-Bool $record.success; exitCode = Known-Count $record.exitCode })
    }
    return [ordered]@{ characters = $Text.Length; tailTruncated = $truncated; lineWindowTruncated = $startLine -gt 0; invalidOrUnrecognizedLines = $invalid; droppedEvents = $dropped; events = @($events.ToArray()) }
}
function Read-WatchLifecycleSidecar([string] $Path) {
    $result = [ordered]@{ maximumBytes = 131072; maximumSeconds = 300; maximumLines = 512; maximumLineBytes = 1024
        bytes = 0L; discardedLines = 0; incomplete = $false; byteLimitReached = $false; lineLimitReached = $false; readFailed = $false
        events = @(); completeness = 'Best effort: discarded lines, contention, expiry, byte cap and abrupt termination can omit events; absence is not proof.' }
    $events = [Collections.Generic.List[object]]::new()
    $buffer = [byte[]]::new(131073)
    $stream = $null; $count = 0
    try {
        $stream = [IO.FileStream]::new($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        $result.bytes = $stream.Length
        while ($count -lt $buffer.Length) {
            $read = $stream.Read($buffer, $count, $buffer.Length - $count)
            if ($read -eq 0) { break }; $count += $read
        }
    } catch {
        # Diagnostic ingress cannot replace the watch result or cleanup outcome.
        $result.readFailed = $true; $result.incomplete = $true
        return $result
    } finally { if ($null -ne $stream) { $stream.Dispose() } }
    if ($count -gt 131072) { $result.byteLimitReached = $true; $result.incomplete = $true; $count = 131072 }
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $legacyKeys = @('schemaVersion','utcUnixMilliseconds','writerId','hostId','workerId','event','reason','generation','restartReasons','exitCode','droppedBefore')
    $errorKeys = @('watcherErrorType','watcherHResult','watcherNativeErrorCode')
    $errorTypes = @('InternalBufferOverflowException','IOException','Win32Exception','UnauthorizedAccessException','Other')
    $eventNames = @('RestartRequested','RestartConsumed','HostStarted','HostBuildRequested','HostBuildReturned','HostStopRequested','HostExited','WorkerStarted','WorkerStopRequested','WorkerExited')
    $reasonNames = @('None','InitialBuild','FirstRequest','Recompile','BuildFailure','HostAlreadyExited','Cancellation','Timeout','ProtocolOrIoFailure','Dispose','GracefulClose','ForcedAfterTimeout','AlreadyExited')
    $start = 0; $lines = 0
    for ($index = 0; $index -lt $count; $index++) {
        if ($buffer[$index] -ne 10) { continue }
        if ($lines -eq 512) { $result.lineLimitReached = $true; $result.incomplete = $true; break }
        $lines++; $length = $index - $start
        try {
            if ($length -eq 0 -or $length -gt 1024) { throw 'Unknown bounded lifecycle line.' }
            $line = $utf8.GetString($buffer, $start, $length)
            $row = ConvertFrom-Json -InputObject $line -AsHashtable -NoEnumerate -Depth 8 -ErrorAction Stop
            if ($row -isnot [Collections.IDictionary] -or
                ($row.schemaVersion -isnot [int] -and $row.schemaVersion -isnot [long]) -or $row.schemaVersion -notin @(1,2)) { throw 'Unknown lifecycle schema.' }
            $keys = if ($row.schemaVersion -eq 1) { $legacyKeys } else { $legacyKeys + $errorKeys }
            if ($row.Count -ne $keys.Count) { throw 'Unknown lifecycle schema.' }
            foreach ($key in $row.Keys) { if ($key -cnotin $keys) { throw 'Unknown lifecycle field.' } }
            if ($row.event -isnot [string] -or $row.event -cnotin $eventNames -or
                $row.reason -isnot [string] -or $row.reason -cnotin $reasonNames) { throw 'Unknown lifecycle enum.' }
            foreach ($key in @('writerId','hostId')) {
                if ($row[$key] -isnot [string] -or $row[$key] -cnotmatch '^[0-9a-f]{32}$') { throw 'Unknown lifecycle identifier.' }
            }
            if ($null -ne $row.workerId -and ($row.workerId -isnot [string] -or $row.workerId -cnotmatch '^[0-9a-f]{32}$')) { throw 'Unknown worker identifier.' }
            foreach ($key in @('utcUnixMilliseconds','generation','restartReasons','droppedBefore')) {
                if (($row[$key] -isnot [int] -and $row[$key] -isnot [long]) -or $row[$key] -lt 0) { throw 'Unknown lifecycle count.' }
            }
            if ($row.utcUnixMilliseconds -gt 253402300799999L -or $row.restartReasons -gt 511 -or $row.droppedBefore -gt [int]::MaxValue -or
                ($null -ne $row.exitCode -and (($row.exitCode -isnot [int] -and $row.exitCode -isnot [long]) -or
                    $row.exitCode -lt [int]::MinValue -or $row.exitCode -gt [int]::MaxValue))) { throw 'Unknown lifecycle scalar.' }
            if ($row.schemaVersion -eq 2 -and ($null -ne $row.watcherErrorType -or $null -ne $row.watcherHResult -or $null -ne $row.watcherNativeErrorCode)) {
                if ($row.event -cne 'RestartRequested' -or ($row.restartReasons -band 16) -eq 0 -or
                    $row.watcherErrorType -isnot [string] -or $row.watcherErrorType -cnotin $errorTypes -or
                    ($row.watcherHResult -isnot [int] -and $row.watcherHResult -isnot [long]) -or
                    $row.watcherHResult -lt [int]::MinValue -or $row.watcherHResult -gt [int]::MaxValue) { throw 'Unknown watcher error.' }
                if (($row.watcherErrorType -ceq 'Win32Exception' -and $null -eq $row.watcherNativeErrorCode) -or
                    ($null -ne $row.watcherNativeErrorCode -and ($row.watcherErrorType -cne 'Win32Exception' -or
                    ($row.watcherNativeErrorCode -isnot [int] -and $row.watcherNativeErrorCode -isnot [long]) -or
                    $row.watcherNativeErrorCode -lt [int]::MinValue -or $row.watcherNativeErrorCode -gt [int]::MaxValue))) { throw 'Unknown watcher native code.' }
            }
            # Reconstruct the fixed scalar schema instead of exporting parsed JSON.
            $safe = [ordered]@{}; foreach ($key in $keys) { $safe[$key] = $row[$key] }
            $events.Add($safe)
            if ($row.droppedBefore -gt 0) { $result.incomplete = $true }
        } catch { $result.discardedLines++; $result.incomplete = $true }
        $start = $index + 1
    }
    if (!$result.lineLimitReached -and $start -lt $count) {
        # A killed writer can leave UTF-8 or JSON cut in the last unterminated line.
        $result.discardedLines++; $result.incomplete = $true
    }
    $result.events = @($events.ToArray())
    return $result
}
function Save-WatchDiagnostics([string] $StdoutText, [string] $StderrText) {
    $document = [ordered]@{
        schemaVersion = 1; outcome = $script:watchEvidence.outcome; failureCategory = $script:watchEvidence.failureCategory
        timeoutSeconds = $TimeoutSeconds; strictImportedReuse = 'Count2_AND_sameRenderer_sameHost_ownerBarrier'
        warmupBaselineGeneration = $script:watchEvidence.warmupBaselineGeneration; warmupCompletedGeneration = $script:watchEvidence.warmupCompletedGeneration
        importedEditBaselineGeneration = $script:watchEvidence.importedEditBaselineGeneration
        importedEditWitness = $script:watchEvidence.importedEditWitness
        importedEditBarrier = $script:watchEvidence.importedEditBarrier
        importedEditClassification = $script:watchEvidence.importedEditClassification
        importedEditRecoveries = @($script:watchEvidence.importedEditRecoveries.ToArray())
        recoveryWarmup = $script:watchEvidence.recoveryWarmup
        inputEditRetries = $script:watchEvidence.inputEditRetries
        lifecycle = Read-WatchLifecycleSidecar $lifecyclePath
        liveMachine = [ordered]@{ terminalLimit = 4096; ingressLineLimit = 256; lineLimitCharacters = 65536; droppedTerminals = $script:liveDroppedTerminals; pendingBuild = $script:livePendingBuild; shutdownSeen = $script:liveShutdownSeen; lastGeneration = $script:liveLastGeneration; events = @($script:liveTerminalEvents.ToArray()) }
        errorRecovery = @($script:watchEvidence.errorRecovery.ToArray())
        droppedPolls = $script:watchEvidence.droppedPolls; polls = @($script:watchEvidence.polls.ToArray())
        stdoutCaptured = $script:watchEvidence.stdoutCaptured; stderrCaptured = $script:watchEvidence.stderrCaptured; cleanupCompleted = $script:watchEvidence.cleanupCompleted; cleanupFailures = @($script:watchEvidence.cleanupFailures.ToArray()); cleanupBudgetMilliseconds = 10000
        machine = Summarize-MachineOutput $StdoutText
        # No raw stderr, error messages, paths, source, environment or command lines.
        stderr = [ordered]@{ characters = $StderrText.Length; present = $StderrText.Length -gt 0 }
    }
    $json = $document | ConvertTo-Json -Depth 12
    [IO.File]::WriteAllText((Join-Path $fixture 'watch-diagnostics.json'), $json)
    # Unique fixture filename; workflow uploads only this explicit sanitized file class.
    $destination = Join-Path $repo 'artifacts/test-diagnostics/mdx-watch'
    $null = [IO.Directory]::CreateDirectory($destination)
    $name = [IO.Path]::GetFileName($fixture) + '.json'
    $stream = [IO.FileStream]::new((Join-Path $destination $name), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $bytes = [Text.Encoding]::UTF8.GetBytes($json); $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
}
function Wait-For([scriptblock] $Condition, [string] $Description) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        if ($process.HasExited) { throw "Server stopped while waiting for $Description" }
        Receive-WatchMachineEvents
        $script:pollPage = $null; $script:pollState = $null; $passed = $false
        try { $passed = [bool](& $Condition); if ($passed) { return } } catch [Net.Http.HttpRequestException] { }
        finally { Add-WatchPoll $Description $timer.ElapsedMilliseconds $passed }
        Start-Sleep -Milliseconds 150
    }
    $script:watchEvidence.failureCategory = 'WAIT_TIMEOUT'
    throw "Timed out waiting for $Description"
}
function State {
    $value = Invoke-RestMethod "$origin/_lithosharp/diagnostics" -NoProxy -TimeoutSec 5
    $script:pollState = [ordered]@{
        generation = Known-Count $value.generation; success = Known-Bool $value.success
        hasError = ![string]::IsNullOrEmpty($value.error)
        cacheHitCount = Known-Count $value.buildReport.cacheHitCount
        cacheMissCount = Known-Count $value.buildReport.cacheMissCount
    }
    if ($value.schemaVersion -cne '1.0' -or $null -eq $script:pollState.generation -or $null -eq $script:pollState.success -or
        $script:pollState.success -eq $script:pollState.hasError -or $null -eq $script:pollState.cacheHitCount -or $null -eq $script:pollState.cacheMissCount) {
        throw 'Missing or inconsistent preview diagnostics.'
    }
    return $value
}
function Page {
    $response = Invoke-WebRequest "$origin/guide/index/" -NoProxy -TimeoutSec 5
    if ($response.Content -cnotmatch 'data-watch-renderer="([a-f0-9]{32})-([1-9][0-9]*)"') { throw 'Rendered page lacks its renderer identity.' }
    $script:pollPage = [ordered]@{
        rendererId = $Matches[1]; sequence = [long]$Matches[2]; statusCode = Known-Count ([int]$response.StatusCode)
        count1 = $response.Content -match 'Count (<!-- -->)?1'; count2 = $response.Content -match 'Count (<!-- -->)?2'
        warmupMarker = $response.Content -match 'Watch warmup marker'
    }
    return $response.Content
}
function Start-WatchFailureEvidence([string] $Phase) {
    if ($Phase -cnotin @('MDX diagnostic', 'C# diagnostic', 'long-use MDX diagnostic')) { throw 'Unknown failure phase.' }
    $observedState = State
    $generation = Known-Count $observedState.generation; $success = Known-Bool $observedState.success
    if ($null -eq $generation -or $success -ne $true) { throw 'A known successful baseline is required before an invalid edit.' }
    if ($script:watchEvidence.errorRecovery.Count -ge 3) { throw 'Unexpected additional failure phase.' }
    $evidence = [ordered]@{ phase = $Phase; baselineGeneration = $generation; failureGeneration = $null; recoveryGeneration = $null; recoveryBeforeGeneration = $null; recoveryAfterGeneration = $null; recoveryStateMatched = $null }
    $script:watchEvidence.errorRecovery.Add($evidence)
    return $evidence
}
function Test-WatchFailedGeneration($Evidence) {
    $observedState = State
    $generation = Known-Count $observedState.generation; $success = Known-Bool $observedState.success
    if ($null -eq $generation -or $success -ne $false -or $generation -le $Evidence.baselineGeneration) { return $false }
    $expected = if ($Evidence.phase -eq 'C# diagnostic') { 'LSC7002' } else { 'LSMDX001' }
    if (!$observedState.error.Contains($expected)) { throw "The failed generation did not report $expected." }
    Receive-WatchMachineEvents
    if ($script:livePendingBuild -or $script:liveLastGeneration -ne $generation) { return $false }
    $failed = $script:liveTerminalEvents[-1]
    if ($failed.event -cne 'rebuild-failed' -or $failed.exitCode -eq 0) { throw 'Missing failed rebuild terminal.' }
    if ($Evidence.phase -eq 'C# diagnostic' -and !($failed.watch.restartReasons -band 32)) { throw 'The C# edit did not request a restart.' }
    $Evidence.failureGeneration = $generation
    return $true
}
function Test-WatchRecoveryGeneration($Evidence, [string] $Marker) {
    $failedGeneration = Known-Count $Evidence.failureGeneration
    if ($null -eq $failedGeneration) { return $false }
    # These HTTP reads are sequential, not an atomic page/state snapshot.
    # Require stable successful State observations around this unique marker.
    $beforeState = State
    $generation = Known-Count $beforeState.generation; $success = Known-Bool $beforeState.success
    if ($null -eq $generation -or $success -ne $true -or $generation -le $failedGeneration) { return $false }
    $observedPage = Page; $afterState = State
    $afterGeneration = Known-Count $afterState.generation; $afterSuccess = Known-Bool $afterState.success
    if ($observedPage -notmatch $Marker -or $null -eq $afterGeneration -or $afterGeneration -ne $generation -or $afterSuccess -ne $true) { return $false }
    $Evidence.recoveryGeneration = $generation
    $Evidence.recoveryBeforeGeneration = $generation; $Evidence.recoveryAfterGeneration = $afterGeneration; $Evidence.recoveryStateMatched = $true
    return $true
}
function Get-Url([string] $Path) {
    return Invoke-WebRequest -Uri ($origin + $Path) -NoProxy -SkipHttpErrorCheck -TimeoutSec 5
}
function Sample-ServeResources([string] $Label) {
    $process.Refresh()
    $handles = -1
    try { $handles = $process.HandleCount } catch { $handles = -1 }
    $threads = -1
    try { $threads = $process.Threads.Count } catch { $threads = -1 }
    $dist = Join-Path $project 'dist'
    $distFiles = 0
    if (Test-Path -LiteralPath $dist) { $distFiles = @(Get-ChildItem -LiteralPath $dist -Recurse -File -Force -ErrorAction SilentlyContinue).Count }
    $treeWorkingSet = $null
    $treeProcessCount = $null
    $treeProcesses = @()
    if ($IsWindows) {
        $ids = [Collections.Generic.HashSet[int]]::new()
        $null = $ids.Add($process.Id)
        $all = @(Get-CimInstance Win32_Process | Select-Object ProcessId, ParentProcessId)
        do {
            $added = $false
            foreach ($child in $all) {
                if ($ids.Contains([int]$child.ParentProcessId) -and $ids.Add([int]$child.ProcessId)) { $added = $true }
            }
        } while ($added)
        $treeWorkingSet = 0L
        $treeProcessCount = 0
        foreach ($childId in $ids) {
            try {
                $child = [Diagnostics.Process]::GetProcessById($childId)
                $treeWorkingSet += $child.WorkingSet64
                $treeProcessCount++
                $treeProcesses += [pscustomobject]@{ id = $child.Id; name = $child.ProcessName }
                $child.Dispose()
            } catch [ArgumentException] { }
        }
    }
    return [pscustomobject]@{
        label = $Label
        time = [DateTimeOffset]::UtcNow.ToString('o')
        workingSetBytes = $process.WorkingSet64
        handleCount = $handles
        threadCount = $threads
        distFiles = $distFiles
        processTreeWorkingSetBytes = $treeWorkingSet
        processTreeCount = $treeProcessCount
        processTree = $treeProcesses
    }
}
try {
    # Private stdout drainer: raw text remains local as before; only a bounded
    # complete-line queue is exposed to the scalar witness parser on this thread.
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
namespace LithoSharp.WatchR7 {
    public sealed class LiveStdout {
        private readonly object gate = new object();
        private readonly Queue<string> pending = new Queue<string>();
        private bool invalid;
        public Task<string> Completion { get; }
        public bool Invalid { get { lock (gate) return invalid; } }
        public LiveStdout(StreamReader reader) { Completion = DrainAsync(reader); }
        public string[] TakePending() { lock (gate) { var rows = pending.ToArray(); pending.Clear(); return rows; } }
        private void Publish(string line) {
            lock (gate) {
                if (pending.Count == 256) { invalid = true; return; }
                pending.Enqueue(line);
            }
        }
        private async Task<string> DrainAsync(StreamReader reader) {
            var raw = new StringBuilder(); var line = new StringBuilder();
            var buffer = new char[4096]; bool oversized = false; int count;
            while ((count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0) {
                raw.Append(buffer, 0, count);
                for (int i = 0; i < count; i++) {
                    char c = buffer[i];
                    if (c == '\n') {
                        if (!oversized) Publish(line.ToString());
                        line.Clear(); oversized = false;
                    } else if (!oversized) {
                        if (line.Length == 65536) { lock (gate) invalid = true; oversized = true; line.Clear(); }
                        else line.Append(c);
                    }
                }
            }
            if (line.Length > 0 && !oversized) Publish(line.ToString());
            return raw.ToString();
        }
    }
}
'@
    $process = [Diagnostics.Process]::Start($start)
    $stdoutReader = [LithoSharp.WatchR7.LiveStdout]::new($process.StandardOutput)
    $stdout = $stdoutReader.Completion; $stderr = $process.StandardError.ReadToEndAsync()
    Wait-For { (Page) -match 'Count (<!-- -->)?1' } 'initial MDX build'
    $initialState = State
    if (!$initialState.success -or $script:pollPage.sequence -lt 1) { throw 'Initial renderer did not publish its page.' }
    $warmupBaseline = Known-Count $initialState.generation
    if ($null -eq $warmupBaseline) { throw 'Initial build generation is unavailable.' }
    $script:watchEvidence.warmupBaselineGeneration = $warmupBaseline
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($pagePath, $source + "`nWatch warmup marker.`n") }
    Wait-For {
        $observedPage = Page; $observedState = State
        $generation = Known-Count $observedState.generation; $success = Known-Bool $observedState.success
        $completed = $observedPage -match 'Watch warmup marker' -and $observedPage -match 'Count (<!-- -->)?1' -and $success -eq $true -and $null -ne $generation -and $generation -gt $warmupBaseline
        if ($completed) { $script:watchEvidence.warmupCompletedGeneration = $generation }
        return $completed
    } 'completed MDX warmup'
    $retryBarrier = $null
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        # Every probe owns a new edit and a boundary frozen before that edit.
        $barrier = if ($attempt -eq 0) { Get-WatchRendererBarrier $script:watchEvidence.warmupCompletedGeneration } else { $retryBarrier }
        $script:watchEvidence.importedEditBarrier = $barrier
        $script:watchEvidence.importedEditBaselineGeneration = $barrier.generation
        $script:watchEvidence.importedEditClassification = $null
        $editedComponent = $component.Replace('useState(1)', 'useState(2)')
        if ($attempt -gt 0) {
            $script:watchEvidence.importedEditMarker = 'component-reuse-after-recovery'
            $editedComponent = $editedComponent.Replace('</button>', " $($script:watchEvidence.importedEditMarker)</button>")
        }
        # Windows can report a directory LastWrite alongside a child edit.
        if ($IsWindows) { [IO.Directory]::SetLastWriteTimeUtc($content, [DateTime]::UtcNow.AddSeconds(1)) }
        $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($componentPath, $editedComponent) }
        Wait-For {
            (Test-WatchImportedGeneration) -or
                ($null -ne $script:watchEvidence.importedEditClassification -and $script:watchEvidence.importedEditClassification.status -ceq 'RECOVERY_OBSERVED_REUSE_UNPROVEN')
        } 'completed imported component rebuild'
        if ($script:watchEvidence.importedEditClassification.normalReuseProven) { break }
        $script:watchEvidence.importedEditRecoveries.Add([ordered]@{
            barrier = $barrier; classification = $script:watchEvidence.importedEditClassification
        })
        if ($attempt -gt 0) {
            $script:watchEvidence.failureCategory = 'IMPORTED_EDIT_WATCHER_RECOVERY_REUSE_UNPROVEN'
            $classification = $script:watchEvidence.importedEditClassification
            Write-ImportedEditFailureDiagnostic $classification $barrier $classification.terminalWindow $classification.observedGeneration
            throw 'Repeated watcher recovery prevented an ordinary component reuse witness.'
        }
        Write-Host 'Watcher recovery preserved the edit; warming the recovered host before the independent reuse probe.'
        $script:watchEvidence.importedEditMarker = 'recovery-renderer-warmup'
        $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit {
            [IO.File]::WriteAllText($pagePath, $source + "`n$($script:watchEvidence.importedEditMarker).`n")
        }
        # Keep the original barrier: every recovery and warmup terminal stays in this window.
        Wait-For { Test-WatchImportedGeneration -Warmup } 'recovered renderer warmup'
        $retryBarrier = Get-WatchRendererBarrier $script:watchEvidence.importedEditClassification.observedGeneration
        Wait-For {
            Receive-WatchMachineEvents
            if ($script:liveLastGeneration -lt $retryBarrier.generation) { return $false }
            $handoff = Get-WatchImportedHandoff $barrier ($script:liveTerminalEvents.ToArray()) $retryBarrier
            if ($handoff.status -cne 'WARMUP_COMPLETE') {
                $script:watchEvidence.failureCategory = 'IMPORTED_EDIT_RECOVERY_HANDOFF_FAILED'
                $script:watchEvidence.importedEditClassification = $handoff
                $window = @($script:liveTerminalEvents | Where-Object { $_.generation -gt $barrier.generation -and $_.generation -le $retryBarrier.generation })
                Write-ImportedEditFailureDiagnostic $handoff $barrier $window $retryBarrier.generation
                throw 'Recovery warmup or its handoff contains an invalid restart, witness gap or owner change.'
            }
            $script:watchEvidence.recoveryWarmup = [ordered]@{ barrier = $barrier; classification = $handoff; retryBarrier = $retryBarrier }
            return $true
        } 'complete recovered-host handoff'
    }
    if (!$script:watchEvidence.importedEditWitness.normalReuseProven) { throw 'A component edit replaced the renderer or its host.' }
    $mdxFailure = Start-WatchFailureEvidence 'MDX diagnostic'
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($pagePath, $source + "`n<Unclosed") }
    Wait-For { Test-WatchFailedGeneration $mdxFailure } 'MDX diagnostic'
    if ((Page) -notmatch 'Count (<!-- -->)?2') { throw 'Failed MDX replaced the published page.' }
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($pagePath, $source + "`nRecovered content.`n") }
    Wait-For { Test-WatchRecoveryGeneration $mdxFailure 'Recovered content' } 'MDX recovery'
    $originalRendererId = $script:pollPage.rendererId
    $csharpFailure = Start-WatchFailureEvidence 'C# diagnostic'
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($factoryPath, $factory + "`ninvalid C# syntax") }
    Wait-For { Test-WatchFailedGeneration $csharpFailure } 'C# diagnostic'
    if ((Page) -notmatch 'Recovered content') { throw 'Failed C# replaced the published page.' }
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($factoryPath, $factory.Replace('new SiteSettings()', 'new SiteSettings { Title="Factory recovered" }')) }
    Wait-For { Test-WatchRecoveryGeneration $csharpFailure 'Factory recovered' } 'factory restart'
    if ($script:pollPage.rendererId -ceq $originalRendererId) { throw 'The C# edit did not replace the renderer.' }
    Write-Host 'Factory restart recovered with a new renderer.'
    $resources = [Collections.Generic.List[object]]::new()
    $resources.Add((Sample-ServeResources 'baseline-after-restart'))

    Write-Host 'Checking watch add/delete/rename...'
    $extraPath = Join-Path $content 'extra.mdx'
    $extraSource = "---`ntitle: Extra`n---`n# Extra`n`nExtra body.`n"
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($extraPath, $extraSource) }
    Wait-For { (Get-Url '/guide/extra/').StatusCode -eq 200 -and (Get-Url '/guide/extra/').Content -match 'Extra body' } 'watch add'
    if (!(State).success) { throw 'Add broke the build.' }
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { Remove-Item -LiteralPath $extraPath }
    Wait-For { (Get-Url '/guide/extra/').StatusCode -eq 404 } 'watch delete'
    if (!(State).success) { throw 'Delete broke the build.' }
    if ((Page) -notmatch 'Factory recovered') { throw 'Delete replaced the surviving page.' }
    $renamedPath = Join-Path $content 'renamed.mdx'
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($extraPath, $extraSource) }
    Wait-For { (Get-Url '/guide/extra/').StatusCode -eq 200 } 'watch re-add'
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { Move-Item -LiteralPath $extraPath -Destination $renamedPath }
    Wait-For { (Get-Url '/guide/renamed/').StatusCode -eq 200 -and (Get-Url '/guide/extra/').StatusCode -eq 404 } 'watch rename'
    if (!(State).success) { throw 'Rename broke the build.' }
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { Remove-Item -LiteralPath $renamedPath }
    Wait-For { (Get-Url '/guide/renamed/').StatusCode -eq 404 -and (State).success } 'watch rename cleanup'
    $resources.Add((Sample-ServeResources 'after-add-delete-rename'))

    Write-Host "Checking $StressEdits continuous watch edits..."
    $baseSource = [IO.File]::ReadAllText($pagePath)
    $soak = [Diagnostics.Stopwatch]::StartNew()
    for ($edit = 1; $edit -le $StressEdits; $edit++) {
        Receive-WatchMachineEvents
        $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($pagePath, $baseSource + "`nRevision $edit.`n") }
        Receive-WatchMachineEvents
        if ($SoakMinutes -gt 0) {
            if ($edit % 25 -eq 0) {
                Wait-For { (Page) -match "Revision $edit\." -and (State).success } "edit $edit convergence"
            }
            $due = $SoakMinutes * 60 * $edit / $StressEdits
            while ($soak.Elapsed.TotalSeconds -lt $due) { Receive-WatchMachineEvents; Start-Sleep -Milliseconds 150; Receive-WatchMachineEvents }
        }
        if ($edit % 5 -eq 0) { $resources.Add((Sample-ServeResources "edit-$edit")) }
        Receive-WatchMachineEvents
        if ($edit % 25 -eq 0) { Write-Host "Watch edit $edit/$StressEdits; elapsed $([Math]::Round($soak.Elapsed.TotalSeconds)) seconds." }
    }
    Wait-For { (Page) -match "Revision $StressEdits" -and (State).success } 'continuous edits convergence'
    $resources.Add((Sample-ServeResources 'after-continuous-edits'))
    Write-Host "Completed $StressEdits edits over $([Math]::Round($soak.Elapsed.TotalSeconds, 1)) seconds (requested minimum: $SoakMinutes minutes)."

    Write-Host 'Checking stale coalescing converges to the latest edit...'
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($pagePath, $baseSource + "`nRevision stale-9999.`n") }
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($pagePath, $baseSource + "`nRevision final-10000.`n") }
    Wait-For { (Page) -match 'Revision final-10000' -and (State).success } 'stale coalescing'
    if ((Page) -match 'Revision stale-9999' -and (Page) -notmatch 'Revision final-10000') { throw 'A stale edit overwrote the latest result.' }
    $resources.Add((Sample-ServeResources 'after-stale-coalescing'))

    Write-Host 'Checking failed rebuild keeps the previous output after long use...'
    $longFailure = Start-WatchFailureEvidence 'long-use MDX diagnostic'
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($pagePath, $baseSource + "`n<Unclosed") }
    Wait-For { Test-WatchFailedGeneration $longFailure } 'long-use MDX diagnostic'
    if ((Page) -notmatch 'Revision final-10000') { throw 'Long-use failure replaced the published page.' }
    $script:watchEvidence.inputEditRetries += Invoke-WatchInputEdit { [IO.File]::WriteAllText($pagePath, $baseSource + "`nRevision final-10000.`nRecovered after soak.`n") }
    Wait-For { Test-WatchRecoveryGeneration $longFailure 'Recovered after soak' } 'long-use recovery'
    $resources.Add((Sample-ServeResources 'after-recovery'))

    if ((Test-Path -LiteralPath (Join-Path $project 'dist')) -or (Test-Path -LiteralPath (Join-Path $project '.lithosharp'))) {
        throw 'An in-memory preview wrote output or state to disk.'
    }
    $first = $resources[0]
    $last = $resources[$resources.Count - 1]
    $workingGrowth = $last.workingSetBytes - $first.workingSetBytes
    $handleGrowth = ($last.handleCount - $first.handleCount)
    Write-Host ("Watch resources: first workingSet={0}MB handles={1} threads={2} distFiles={3}; last workingSet={4}MB handles={5} threads={6} distFiles={7}; growth workingSet={8}MB handles={9}." -f `
        ([Math]::Round($first.workingSetBytes / 1MB, 1)), $first.handleCount, $first.threadCount, $first.distFiles, `
        ([Math]::Round($last.workingSetBytes / 1MB, 1)), $last.handleCount, $last.threadCount, $last.distFiles, `
        ([Math]::Round($workingGrowth / 1MB, 1)), $handleGrowth)
    if ($workingGrowth -gt 500MB) { throw "Unexplained working-set growth: $([Math]::Round($workingGrowth / 1MB, 1))MB." }
    if ($first.handleCount -ge 0 -and $last.handleCount -ge 0 -and $handleGrowth -gt 300) { throw "Unexplained handle growth: $handleGrowth." }
    [IO.File]::WriteAllText((Join-Path $fixture 'watch-resources.json'), ($resources | ConvertTo-Json -Depth 5))
    $steady = @($resources | Where-Object { $_.label -match '^edit-\d+$' })
    if ($IsWindows -and $steady.Count -gt 1 -and $steady[-1].processTreeCount -gt $steady[0].processTreeCount + 2) {
        throw 'Child process count grew during continuous edits; inspect watch-resources.json.'
    }
    Write-Host 'MDX watch passed: imported component reuse, MDX/C# errors, output preservation and recovery.'
    $script:watchEvidence.outcome = 'PASS'
} catch {
    $activeFailure = $_
    $script:watchEvidence.outcome = 'FAIL'
    if ($null -eq $script:watchEvidence.failureCategory) { $script:watchEvidence.failureCategory = 'EXCEPTION' }
    throw
} finally {
    $stdoutText = ''; $stderrText = ''
    $cleanupTimer = [Diagnostics.Stopwatch]::StartNew()
    if ($null -ne $process) {
        # Every owned stage gets an attempt; no secondary replaces the body ErrorRecord.
        try { if (!$process.HasExited) { $process.Kill($true) } }
        catch { Record-WatchCleanupFailure 'kill' $_ }
        try {
            $remaining = [int][Math]::Max(0, 10000 - $cleanupTimer.ElapsedMilliseconds)
            if (!$process.WaitForExit($remaining)) { throw 'Owned watch exit unavailable within cleanup window.' }
        } catch { Record-WatchCleanupFailure 'wait' $_ }
        try {
            $remaining = [int][Math]::Max(0, 10000 - $cleanupTimer.ElapsedMilliseconds)
            if ($null -eq $stdout -or !$stdout.Wait($remaining)) { throw 'Owned watch stdout unavailable within cleanup window.' }
            $stdoutText = $stdout.GetAwaiter().GetResult(); $script:watchEvidence.stdoutCaptured = $true
        } catch { Record-WatchCleanupFailure 'stdout-capture' $_ }
        try {
            $remaining = [int][Math]::Max(0, 10000 - $cleanupTimer.ElapsedMilliseconds)
            if ($null -eq $stderr -or !$stderr.Wait($remaining)) { throw 'Owned watch stderr unavailable within cleanup window.' }
            $stderrText = $stderr.GetAwaiter().GetResult(); $script:watchEvidence.stderrCaptured = $true
        } catch { Record-WatchCleanupFailure 'stderr-capture' $_ }
        try { if ($script:watchEvidence.stdoutCaptured) { [IO.File]::WriteAllText((Join-Path $fixture 'stdout.txt'), $stdoutText) } }
        catch { Record-WatchCleanupFailure 'stdout-save' $_ }
        try { if ($script:watchEvidence.stderrCaptured) { [IO.File]::WriteAllText((Join-Path $fixture 'stderr.txt'), $stderrText) } }
        catch { Record-WatchCleanupFailure 'stderr-save' $_ }
        try { Receive-WatchMachineEvents } catch { Record-WatchCleanupFailure 'live-machine-capture' $_ }
        try { $process.Dispose() } catch { Record-WatchCleanupFailure 'dispose' $_ }
    }
    $script:watchEvidence.cleanupCompleted = $null -eq $cleanupFailure
    try { Save-WatchDiagnostics $stdoutText $stderrText }
    catch {
        Record-WatchCleanupFailure 'diagnostic-save' $_
        # A fixed, bounded marker exposes missing evidence without serializing errors.
        try { Write-Warning 'MDX_WATCH_DIAGNOSTIC_SAVE_FAILED: sanitized evidence is unavailable.' -WarningAction Continue }
        catch { Record-WatchCleanupFailure 'diagnostic-save-marker' $_ }
    }
    if ($null -eq $activeFailure -and $null -ne $cleanupFailure) {
        $PSCmdlet.ThrowTerminatingError($cleanupFailure)
    }
}

& (Join-Path $PSScriptRoot 'Test-MdxWatchProcessLifetime.ps1') -ToolPath $toolPath
