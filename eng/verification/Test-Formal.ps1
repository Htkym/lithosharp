[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$java = $null
if ($env:JAVA_HOME) {
    $javaName = if ($IsWindows) { 'java.exe' } else { 'java' }
    $candidate = Join-Path $env:JAVA_HOME "bin/$javaName"
    if (Test-Path -LiteralPath $candidate -PathType Leaf) {
        $java = (Resolve-Path -LiteralPath $candidate).ProviderPath
    }
}
if (!$java) {
    $java = Get-Command java -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty Source
}
if (!$java -and $IsWindows) {
    $candidate = 'C:\Program Files\Android\openjdk\jdk-21.0.8\bin\java.exe'
    if (Test-Path -LiteralPath $candidate -PathType Leaf) { $java = $candidate }
}
if (!$java) { throw 'Java is required. Set JAVA_HOME or add java to PATH.' }

function Assert-TlcHash([string] $Path) {
    $expected = '936a262061c914694dfd669a543be24573c45d5aa0ff20a8b96b23d01e050e88'
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($actual -ne $expected) { throw "SHA-256 mismatch for '$Path'. Expected $expected, found $actual." }
}

$cache = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../.tmp/formal-tools/tlc-1.7.4/tla2tools.jar'))
$jar = @($env:TLA2TOOLS, (Join-Path $HOME '.agents/tools/tlc-1.7.4/tla2tools.jar'), $cache) |
    Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } |
    Select-Object -First 1
if (!$jar) {
    $cacheDirectory = Split-Path -Parent $cache
    $null = New-Item -ItemType Directory -Path $cacheDirectory -Force
    $download = Join-Path $cacheDirectory ("tla2tools-" + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        Invoke-WebRequest -Uri 'https://github.com/tlaplus/tlaplus/releases/download/v1.7.4/tla2tools.jar' -OutFile $download
        Assert-TlcHash $download
        try {
            [IO.File]::Move($download, $cache)
        } catch [IO.IOException] {
            if (!(Test-Path -LiteralPath $cache -PathType Leaf)) { throw }
        }
    } finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
    }
    $jar = $cache
}
$jar = (Resolve-Path -LiteralPath $jar).ProviderPath
Assert-TlcHash $jar

$scratch = [IO.Directory]::CreateTempSubdirectory('lithosharp-tlc-')
try {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'WatchLossFence.tla'), (Join-Path $PSScriptRoot 'WatchLossFence.cfg') -Destination $scratch.FullName
    Push-Location -LiteralPath $scratch.FullName
    try {
        & $java '-XX:+UseParallelGC' -cp $jar tlc2.TLC -metadir (Join-Path $scratch.FullName 'states') -config WatchLossFence.cfg WatchLossFence.tla
        if ($LASTEXITCODE -ne 0) { throw "TLC exited with code $LASTEXITCODE." }
    } finally {
        Pop-Location
    }
} finally {
    $scratch.Delete($true)
}
