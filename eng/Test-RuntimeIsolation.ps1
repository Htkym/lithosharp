[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('runtime-10-only', 'runtime-11-only', 'mixed')] [string] $RuntimeSet,
    [Parameter(Mandatory)] [string] $PackagePath,
    [Parameter(Mandatory)] [string] $VsixPath,
    [Parameter(Mandatory)] [ValidatePattern('^[a-fA-F0-9]{64}$')] [string] $VsixSha256,
    [Parameter(Mandatory)] [string] $Output
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$PackagePath = (Resolve-Path -LiteralPath $PackagePath).Path
$VsixPath = (Resolve-Path -LiteralPath $VsixPath).Path
if ((Get-FileHash -LiteralPath $VsixPath).Hash -ine $VsixSha256) { throw 'VSIX SHA256 does not match the producer receipt.' }
$Output = [IO.Path]::GetFullPath($Output)
$runtimeRoot = Join-Path $Output 'dotnet'
$archiveRoot = Join-Path $Output 'vsix'
$null = New-Item -ItemType Directory -Path $Output, $runtimeRoot
[IO.Compression.ZipFile]::ExtractToDirectory($VsixPath, $archiveRoot)

$dotnet = Get-Item -LiteralPath (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
if ($dotnet.LinkType) { $dotnet = $dotnet.ResolveLinkTarget($true) }
$sdkRoot = $dotnet.DirectoryName
$isolatedDotnet = Join-Path $runtimeRoot $dotnet.Name
Copy-Item -LiteralPath $dotnet.FullName -Destination $isolatedDotnet
if (!$IsWindows) {
    & chmod +x $isolatedDotnet
    if ($LASTEXITCODE -ne 0) { throw 'Could not make the isolated dotnet host executable.' }
}
$majors = switch ($RuntimeSet) {
    'runtime-10-only' { 10 }
    'runtime-11-only' { 11 }
    'mixed' { 10; 11 }
}
$expectedRuntimes = @()
foreach ($framework in @('Microsoft.NETCore.App', 'Microsoft.AspNetCore.App')) {
    $sharedSource = Join-Path $sdkRoot "shared/$framework"
    $sharedDestination = Join-Path $runtimeRoot "shared/$framework"
    $null = New-Item -ItemType Directory -Path $sharedDestination
    foreach ($major in $majors) {
        $runtime = Get-ChildItem -LiteralPath $sharedSource -Directory |
            Where-Object Name -match "^$major\.0\.\d+$" |
            Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
        if (!$runtime) { throw "$framework $major is absent from '$sdkRoot'." }
        Copy-Item -LiteralPath $runtime.FullName -Destination $sharedDestination -Recurse
        $expectedRuntimes += "$framework $($runtime.Name) [$sharedDestination]"
    }
}
$fxrMajor = @($majors)[-1]
$fxr = Get-ChildItem -LiteralPath (Join-Path $sdkRoot 'host/fxr') -Directory |
    Where-Object Name -match "^$fxrMajor\.0\.\d+$" |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$fxr) { throw "hostfxr $fxrMajor is absent from '$sdkRoot'." }
$fxrDestination = Join-Path $runtimeRoot 'host/fxr'
$null = New-Item -ItemType Directory -Path $fxrDestination
Copy-Item -LiteralPath $fxr.FullName -Destination $fxrDestination -Recurse

$sdks = @(& $isolatedDotnet --list-sdks)
if ($LASTEXITCODE -ne 0 -or $sdks.Count) { throw 'Expected an isolated host with no SDKs.' }
$runtimes = @(& $isolatedDotnet --list-runtimes)
if ($LASTEXITCODE -ne 0 -or (Compare-Object $expectedRuntimes $runtimes -CaseSensitive)) {
    throw "Unexpected runtime inventory in '$runtimeRoot': $($runtimes -join ', ')"
}
$serverMajor = if ($RuntimeSet -eq 'runtime-10-only') { 10 } else { 11 }
$toolFramework = if ($RuntimeSet -eq 'runtime-10-only') { 'net10.0' } else { 'net11.0' }
[ordered]@{
    runtimeSet = $RuntimeSet
    dotnet = $isolatedDotnet
    hostFxr = $fxr.Name
    sdks = $sdks
    runtimes = $runtimes
    serverRuntimeMajor = $serverMajor
    toolFramework = $toolFramework
    vsixSha256 = $VsixSha256.ToLowerInvariant()
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $Output 'runtime-inventory.json')

if (Test-Path -LiteralPath (Join-Path $archiveRoot 'extension/resources/language-server')) { throw 'Unexpected server payload in the thin client.' }
& (Join-Path $PSScriptRoot 'Test-Tool.ps1') -PackagePath $PackagePath -Framework $toolFramework `
    -RuntimeRoot $runtimeRoot -Output (Join-Path $Output 'tool')

$tool = @(Get-ChildItem -LiteralPath (Join-Path $Output 'tool/tool') -Recurse -Force -Filter LithoSharp.Tool.dll -File |
    Where-Object { $_.FullName.Replace('\', '/').EndsWith("/tools/$toolFramework/any/LithoSharp.Tool.dll", [StringComparison]::Ordinal) })
if ($tool.Count -ne 1) { throw 'Expected one installed CLI for the language server smoke.' }
& (Join-Path $PSScriptRoot 'Test-LspDistribution.ps1') -SkipPublish -DotnetPath $isolatedDotnet -ExpectedRuntimeMajor $serverMajor `
    -PublishDirectory $tool[0].DirectoryName -Output (Join-Path $Output 'lsp')
