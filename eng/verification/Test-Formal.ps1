[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$version = '0.21.0'
$arch = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture
$target = if ($IsWindows) { 'x86_64-pc-windows-msvc.zip' }
    elseif ($IsLinux -and $arch -eq 'Arm64') { 'aarch64-unknown-linux-musl.tar.gz' }
    elseif ($IsLinux -and $arch -eq 'X64') { 'x86_64-unknown-linux-musl.tar.gz' }
    elseif ($IsMacOS -and $arch -eq 'Arm64') { 'aarch64-apple-darwin.tar.gz' }
    elseif ($IsMacOS -and $arch -eq 'X64') { 'x86_64-apple-darwin.tar.gz' }
    else { throw "No Spock release for this platform ($arch)." }
$archiveHash, $binaryHash = switch ($target) {
    'x86_64-pc-windows-msvc.zip' {
        'e918b1e93cc130094ca02c7791f516dabd2d070cbb32885941e2bd474639c901'
        'b815681d3657a20a821b57c3f7e942f92411cb49c88e79d705825ac91e19b3ed'
    }
    'x86_64-unknown-linux-musl.tar.gz' {
        '735e19ce51277a69734e5b82c624c7e7667764cb0902d307bb719e52c4b69516'
        '9a9f407fe1debe87283792157a75b4f1303cb07229cdb9b3522f9c7da3d7565e'
    }
    'aarch64-unknown-linux-musl.tar.gz' {
        '9f6770ac8f2036f5dc2661367d3854e2817a52d3cd92fa06dc5b78f63682258b'
        'ec0144b529917f64875a4a0ec9e1a4a56fe490cf6160307b74339dfcd02c7f10'
    }
    'x86_64-apple-darwin.tar.gz' {
        '4d3fe5e9eec839285c0c57e610c1bb0efb0e5dd973f69eb8d973327c8040d6fa'
        '152235122d14e49027315edd6bc7251853d006e68902f7ab79b0e2893731459a'
    }
    'aarch64-apple-darwin.tar.gz' {
        '7e681abe6ace4219b645717b4a99a971605283668b990ee5cb0e4eec1791a8cf'
        'bbe3ca87daa778252c56ded17ce9ad728102930c6a59a229964962c1034b5985'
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
