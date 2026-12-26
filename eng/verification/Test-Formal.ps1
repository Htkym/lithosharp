[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$version = '0.20.0'
$arch = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture
$target = if ($IsWindows) { 'x86_64-pc-windows-msvc.zip' }
    elseif ($IsLinux -and $arch -eq 'Arm64') { 'aarch64-unknown-linux-musl.tar.gz' }
    elseif ($IsLinux -and $arch -eq 'X64') { 'x86_64-unknown-linux-musl.tar.gz' }
    elseif ($IsMacOS -and $arch -eq 'Arm64') { 'aarch64-apple-darwin.tar.gz' }
    elseif ($IsMacOS -and $arch -eq 'X64') { 'x86_64-apple-darwin.tar.gz' }
    else { throw "No Spock release for this platform ($arch)." }
$archiveHash, $binaryHash = switch ($target) {
    'x86_64-pc-windows-msvc.zip' {
        '50fbcdb867ef691fa8dfe3b62bb2f96d3e36e2517d047434e4133f1ea3f8b186'
        '05aa9fc370ecd8cdb44b934fcd65827898db07a8ceb9eeae2e5fc62bf161a7c3'
    }
    'x86_64-unknown-linux-musl.tar.gz' {
        '1a340d6e62b2861c67018a0dba00c7e1afe1aaca6a65d5e81927e3b14e1d0151'
        '06bc2d77381c932ceeeefe9f130960c49c5c12b1a0349fe01dc715875dccddb1'
    }
    'aarch64-unknown-linux-musl.tar.gz' {
        '910fc671e42103ea1623d83df58a1ee0df08b1677aef2236a6e3f6d60daf9fc0'
        'bb16a20a78b6c342d2abe032375d053167fe61b2ab09c4b7626fa419cce9f74b'
    }
    'x86_64-apple-darwin.tar.gz' {
        '3a9839ef5301e7b1cee0e3086492eef687cde2a7380cf34c754323db06cae3bd'
        'fbb73a7bd1b2e3e854d25218a5867fff6b5a3c8994ffefceaff25408a537f068'
    }
    'aarch64-apple-darwin.tar.gz' {
        '3de22befdc92687bcd90a7bc61b884babae7e89f07fba2b0e5b7a50f7125d84b'
        '43fe9684d4debe3a20da5b56c9b4f67e1a4e10347ef259d7a94820e211a78796'
    }
}

function Assert-Hash([string] $Path, [string] $Expected) {
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($actual -ne $Expected) { throw "SHA-256 mismatch for '$Path'. Expected $Expected, found $actual." }
}

$name = if ($IsWindows) { 'spock.exe' } else { 'spock' }
$cache = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot "../../.tmp/formal-tools/spock-$version/$target/$name"))
$spock = $env:SPOCK
if (!$spock) {
    $spock = @((Join-Path $HOME ".agents/tools/spock/$name"), $cache) |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
        Select-Object -First 1
}
if (!$spock) {
    $scratch = [IO.Directory]::CreateTempSubdirectory('lithosharp-spock-')
    try {
        $archive = Join-Path $scratch.FullName "spock-$target"
        Invoke-WebRequest -Uri "https://github.com/leostera/spock/releases/download/v$version/spock-$target" -OutFile $archive
        Assert-Hash $archive $archiveHash
        if ($IsWindows) {
            Expand-Archive -LiteralPath $archive -DestinationPath $scratch.FullName
        } else {
            tar -xzf $archive -C $scratch.FullName spock
            if ($LASTEXITCODE) { throw "Could not extract Spock (tar exited with $LASTEXITCODE)." }
        }
        $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $cache))
        try {
            [IO.File]::Move((Join-Path $scratch.FullName $name), $cache)
        } catch [IO.IOException] {
            if (!(Test-Path -LiteralPath $cache -PathType Leaf)) { throw }
        }
    } finally {
        $scratch.Delete($true)
    }
    $spock = $cache
}
$spock = (Resolve-Path -LiteralPath $spock).ProviderPath
Assert-Hash $spock $binaryHash

$spec = Join-Path $PSScriptRoot 'WatchLossFence.spock'
$results = @(& $spock check --exact --no-config --no-cache --json $spec | ForEach-Object { $_ | ConvertFrom-Json })
foreach ($run in $results) {
    Write-Host "$($run.model) expected $($run.expected), observed $($run.outcome.kind) $($run.outcome.name), $($run.distinct) distinct states, depth $($run.depth)"
    if (!$run.passed -or $run.unchecked.Count) {
        $run | ConvertTo-Json -Depth 64
        throw "Incomplete or unexpected Spock result for $($run.model)."
    }
}
if ($LASTEXITCODE -ne 0 -or $results.Count -ne 2 -or $results.Where({ $_.model -eq 'fixed' -and $_.outcome.kind -eq 'ok' }).Count -ne 1 -or
    $results.Where({ $_.model -eq 'bug_cached_witness' -and $_.outcome.name -eq 'State::witness_matches_batch' }).Count -ne 1) {
    throw "Expected a clean watch model and a stale cache witness counterexample (Spock exit $LASTEXITCODE)."
}
