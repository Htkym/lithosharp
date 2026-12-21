[CmdletBinding()]
param([string[]] $HistoricalArtifacts = @(), [string] $ResultPath)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'WatchImportedWindow.ps1')
. (Join-Path $PSScriptRoot 'WatchInput.ps1')
$checks = [Collections.Generic.List[object]]::new()
function Assert-Status($Value, [string] $Expected, [string] $Name) {
    if ($Value.status -cne $Expected) { throw "$Name expected $Expected, got $($Value.status): $($Value.reason)" }
    $checks.Add([ordered]@{ name = $Name; status = $Value.status; normalReuseProven = $Value.normalReuseProven })
}
$owner = 'a' * 32; $hostId = 'b' * 32; $nextHost = 'c' * 32
$barrier = [ordered]@{ schemaVersion = '1.0'; success = $true; generation = 2L; scope = 'admitted-inputs-only'
    watch = [ordered]@{ ownerId = $owner; hostId = $hostId; previousHostId = $hostId; inputRevision = 2L; restartReasons = 0 } }
$renderer = [ordered]@{ rendererId = 'e' * 32; sequence = 2 }
$rendered = [ordered]@{ rendererId = 'e' * 32; sequence = 3 }
function Terminal([long] $Generation, [int] $Reasons, [string] $Before, [string] $After) {
    return [ordered]@{ event = 'rebuild-succeeded'; generation = $Generation; success = $true; exitCode = 0
        watch = [ordered]@{ ownerId = $owner; previousHostId = $Before; hostId = $After; inputRevision = $Generation; restartReasons = $Reasons } }
}
function Check-Window([object[]] $Terminals, [string] $Expected, [string] $Name, $After = $rendered) {
    $result = Get-WatchImportedWindow $barrier $Terminals $Terminals[-1].generation $true $true $renderer $After
    Assert-Status $result $Expected $Name
    if ($result.normalReuseProven -ne ($Expected -ceq 'REUSE_PROVEN')) { throw "Invalid renderer proof for $Name." }
}
$normal = @(Terminal 3 0 $hostId $hostId; Terminal 4 0 $hostId $hostId)
Check-Window $normal 'REUSE_PROVEN' 'new render on the same instance and owner'
Check-Window $normal 'INVALID' 'unchanged render sequence' $renderer
Check-Window $normal 'INVALID' 'missing renderer evidence' $null
Check-Window $normal 'INVALID' 'replacement renderer on unchanged host' @{ rendererId = 'f' * 32; sequence = 3 }
Check-Window $normal 'INVALID' 'invalid renderer sequence' @{ rendererId = $renderer.rendererId; sequence = '3' }
Check-Window @($normal[1]) 'INVALID' 'missing intermediate terminal cannot erase a restart'
Check-Window @($normal[0]; $normal[0]; $normal[1]) 'INVALID' 'duplicate terminal invalidates the window'
Check-Window @((Terminal 3 0 $hostId $nextHost)) 'INVALID' 'unexplained host replacement'
Check-Window @((Terminal 3 16 $hostId $hostId)) 'INVALID' 'watcher error must replace the host'
Check-Window @((Terminal 3 32 $hostId $nextHost)) 'INVALID' 'a C# restart cannot be excused as watcher recovery'
Check-Window @((Terminal 3 0 $nextHost $nextHost)) 'INVALID' 'mismatched previous host'
$unchanged = Terminal 3 0 $hostId $hostId; $unchanged.watch.inputRevision = 2L
Check-Window @($unchanged) 'PENDING' 'unchanged input revision cannot supply an edit witness'
$regression = Terminal 4 0 $hostId $hostId; $regression.watch.inputRevision = 2L
Check-Window @($normal[0]; $regression) 'INVALID' 'input revision regression'
$foreign = Terminal 3 0 $hostId $hostId; $foreign.watch.ownerId = '1' * 32
Check-Window @($foreign) 'INVALID' 'owner changed'
$failed = Terminal 3 0 $hostId $hostId; $failed.event = 'rebuild-failed'; $failed.success = $false; $failed.exitCode = 1
Check-Window @($failed; $normal[1]) 'INVALID' 'successful final output cannot erase an intermediate failure'
$recovery = @(Terminal 3 16 $hostId $nextHost; Terminal 4 0 $nextHost $nextHost)
Check-Window $recovery 'RECOVERY_OBSERVED_REUSE_UNPROVEN' 'legitimate watcher recovery cannot prove ordinary reuse'
Assert-Status (Get-WatchImportedWindow $barrier $recovery 4 $false $true) 'PENDING' 'recovery requires current output content'
Assert-Status (Get-WatchImportedWindow $barrier $recovery 4 $true $false) 'PENDING' 'recovery requires matching publication generation'
$warmup = @($normal[0]; Terminal 4 16 $hostId $nextHost; Terminal 5 0 $nextHost $nextHost)
$warmed = Get-WatchImportedWindow $barrier $warmup 5 $true $true -Warmup
Assert-Status $warmed 'WARMUP_COMPLETE' 'a replacement host explicitly warms without proving reuse'
if ($warmed.normalReuseProven) { throw 'Recovery warmup must never prove ordinary reuse.' }
$freshBarrier = [ordered]@{ schemaVersion = '1.0'; success = $true; generation = 5L; scope = 'admitted-inputs-only'; watch = $warmup[-1].watch }
$retry = Terminal 6 0 $nextHost $nextHost
Assert-Status (Get-WatchImportedWindow $freshBarrier @($retry) 6 $true $true $renderer $rendered) 'REUSE_PROVEN' 'a post-warmup edit independently proves reuse'
$thirdHost = 'd' * 32
Check-Window @($recovery; Terminal 5 16 $nextHost $thirdHost) 'INVALID' 'two recoveries in one window cannot be counted as one'
$advanced = @($warmup; $retry)
$advancedBarrier = [ordered]@{ schemaVersion = '1.0'; success = $true; generation = 6L; scope = 'admitted-inputs-only'; watch = $advanced[-1].watch }
Assert-Status (Get-WatchImportedHandoff $barrier $advanced $advancedBarrier) 'WARMUP_COMPLETE' 'handoff validates intervening terminals through the acknowledged retry barrier'
$secondRecovery = @($warmup; Terminal 6 16 $nextHost $thirdHost)
$secondBarrier = [ordered]@{ schemaVersion = '1.0'; success = $true; generation = 6L; scope = 'admitted-inputs-only'; watch = $secondRecovery[-1].watch }
Assert-Status (Get-WatchImportedHandoff $barrier $secondRecovery $secondBarrier) 'INVALID' 'a second recovery before the retry barrier returns cannot disappear'
Assert-Status (Get-WatchImportedHandoff $barrier $advanced $secondBarrier) 'INVALID' 'the owner barrier must agree with the last validated terminal'
Assert-Status (Get-WatchImportedWindow $null $normal 4 $true $true $renderer $rendered) 'INVALID' 'missing pre-edit barrier'
foreach ($path in $HistoricalArtifacts) {
    $d = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    # Both historical windows contain a real restart and a final cache hit, but no reliable owner barrier.
    Assert-Status (Get-WatchImportedWindow $null @($d.liveMachine.events) $d.liveMachine.lastGeneration $true $true) 'INVALID' ('historical sidecar cannot manufacture a green owner witness: ' + [IO.Path]::GetFileName($path))
}
if ($IsWindows) {
    Add-Type @'
using System.IO;
using System.Threading.Tasks;
public static class WatchInputReadLock {
    public static async Task ReleaseAsync(FileStream stream) {
        await Task.Delay(1000);
        stream.Dispose();
    }
}
'@
    $directory = Join-Path $PSScriptRoot ("..\.tmp\watch-input-" + [Guid]::NewGuid().ToString('N'))
    $null = [IO.Directory]::CreateDirectory($directory)
    $inputPath = Join-Path $directory 'input.mdx'
    [IO.File]::WriteAllText($inputPath, 'before')
    $stream = [IO.File]::Open($inputPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    $release = [WatchInputReadLock]::ReleaseAsync($stream)
    try {
        $retries = Invoke-WatchInputEdit { [IO.File]::WriteAllText($inputPath, 'after') }
        if ($retries -lt 1 -or [IO.File]::ReadAllText($inputPath) -cne 'after') { throw 'An input edit must survive a real transient Windows read lock.' }
        $checks.Add([ordered]@{ name = 'input edits wait for a real Windows reader without weakening its file sharing'; status = 'PASS'; normalReuseProven = $false })
    } finally {
        $stream.Dispose()
        $null = $release.GetAwaiter().GetResult()
        [IO.Directory]::Delete($directory, $true)
    }
}
$result = [ordered]@{ passed = $true; assertions = $checks.Count; historicalArtifacts = $HistoricalArtifacts.Count; checks = @($checks.ToArray()); liveWatchReproductions = 0; CI = 0 }
if ($ResultPath) { [IO.File]::WriteAllText([IO.Path]::GetFullPath($ResultPath), ($result | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false)) }
$result | ConvertTo-Json -Depth 8
