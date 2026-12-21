[CmdletBinding()]
param(
    [ValidateSet('Discover', 'Adapter', 'Consumer', 'Graph')][string] $Mode = 'Adapter',
    [Parameter(Mandatory)][string] $ToolDirectory,
    [Parameter(Mandatory)][string] $WorkDirectory,
    [string] $Configuration = 'Release',
    [string] $DotNet = 'dotnet',
    [string] $VerificationScript,
    [ValidateSet('net10.0', 'net11.0')][string] $Framework = 'net10.0',
    [string] $CliPath,
    [string] $CorePackage,
    [string] $CoreSha256
)
$ErrorActionPreference = 'Stop'
$dotNetPath = (Get-Command $DotNet -ErrorAction Stop).Source
$toolRoot = (Resolve-Path -LiteralPath $ToolDirectory).Path
$tool = Join-Path $toolRoot 'LithoSharp.Tool.dll'
$hostCore = Join-Path $PSScriptRoot "bin/$Configuration/$Framework/LithoSharp.dll"
foreach ($file in @($tool, $hostCore, (Join-Path $toolRoot 'LithoSharp.dll'))) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required built input is missing: $file" }
}
if ((Get-FileHash -LiteralPath $hostCore).Hash -ne (Get-FileHash -LiteralPath (Join-Path $toolRoot 'LithoSharp.dll')).Hash) {
    throw 'Build this host with CompilerDiagnosticToolDirectory pointing at the same Tool directory.'
}
$work = [IO.Path]::GetFullPath($WorkDirectory)
$consumer = Join-Path $work 'consumer'
if ($Mode -eq 'Consumer') {
    if (Test-Path -LiteralPath $consumer) { throw 'Consumer mode requires a fresh work directory; it never repeats an existing consumer compile.' }
    if (!$CorePackage -or $CoreSha256 -notmatch '^[0-9a-fA-F]{64}$') {
        throw 'Consumer mode requires the combined Core package and its reviewed SHA256.'
    }
    $CorePackage = (Resolve-Path -LiteralPath $CorePackage).Path
    if ((Get-FileHash -LiteralPath $CorePackage).Hash -ne $CoreSha256) { throw 'Core package hash differs.' }
    $zip = [IO.Compression.ZipFile]::OpenRead($CorePackage)
    try {
        $specs = @($zip.Entries | Where-Object { $_.FullName -like '*.nuspec' })
        if ($specs.Count -ne 1) { throw 'Expected one package manifest.' }
        $reader = [IO.StreamReader]::new($specs[0].Open())
        try { [xml] $spec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        if ($spec.package.metadata.id -cne 'LithoSharp') { throw 'Package identity differs.' }
        $version = [string] $spec.package.metadata.version
        foreach ($part in "lib/$Framework/LithoSharp.dll", 'analyzers/dotnet/cs/LithoSharp.Analyzers.dll') {
            if (!$zip.GetEntry($part)) { throw "Missing Core package entry $part." }
        }
    }
    finally { $zip.Dispose() }
    $site = Join-Path $consumer 'site'
    $feed = Join-Path $consumer 'feed'
    New-Item -ItemType Directory -Path $site, $feed -Force | Out-Null
    Copy-Item -LiteralPath $CorePackage -Destination (Join-Path $feed "LithoSharp.$version.nupkg")
    $project = [xml] '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework/><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><EnableNETAnalyzers>false</EnableNETAnalyzers><NuGetAudit>false</NuGetAudit><UseSharedCompilation>false</UseSharedCompilation><RestorePackagesPath>../packages</RestorePackagesPath></PropertyGroup><ItemGroup><PackageReference Include="LithoSharp" Version=""/></ItemGroup></Project>'
    $project.Project.PropertyGroup.TargetFramework = $Framework
    $project.Project.ItemGroup.PackageReference.Version = "[$version]"
    $project.Save((Join-Path $site 'Consumer.csproj'))
    $repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
    Copy-Item -LiteralPath (Join-Path $repo 'global.json') -Destination $consumer
    $config = [xml](Get-Content -LiteralPath (Join-Path $repo 'NuGet.Config') -Raw)
    ($config.configuration.packageSources.add | Where-Object key -eq 'markdown-fixed').value = Join-Path $repo 'eng/markdown/feed'
    $candidate = $config.CreateElement('add')
    $candidate.SetAttribute('key', 'accepted-package')
    $candidate.SetAttribute('value', $feed)
    $null = $config.configuration.packageSources.AppendChild($candidate)
    $mapping = $config.CreateElement('packageSource')
    $mapping.SetAttribute('key', 'accepted-package')
    $mapping.InnerXml = '<package pattern="LithoSharp"/>'
    $null = $config.configuration.packageSourceMapping.AppendChild($mapping)
    $config.Save((Join-Path $consumer 'NuGet.Config'))
}
$evidence = Join-Path $work 'evidence'
$temp = Join-Path $work 'tmp'
New-Item -ItemType Directory -Path $evidence, $temp -Force | Out-Null
$environment = @{
    COMPILER_DIAGNOSTIC_TOOL = $tool
    COMPILER_DIAGNOSTIC_CLI = if ($CliPath) { (Resolve-Path -LiteralPath $CliPath).Path } else { $null }
    COMPILER_DIAGNOSTIC_DOTNET = $dotNetPath
    COMPILER_DIAGNOSTIC_EVIDENCE = $evidence
    COMPILER_DIAGNOSTIC_CONSUMER = $consumer
    PATH = (Split-Path -Parent $dotNetPath) + [IO.Path]::PathSeparator + $env:PATH
    TEMP = $temp
    TMP = $temp
    DOTNET_CLI_USE_MSBUILD_SERVER = '0'
    MSBUILDDISABLENODEREUSE = '1'
}
$saved = @{}
try {
    foreach ($name in $environment.Keys) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }
    $adapter = 'CompilerSarifAdapterPreservesUsableLocationsAndSuppression'
    $actual = 'ActualCompileFailureKeepsRelatedPositionsThroughPreflightFormats'
    $selection = switch ($Mode) {
        'Adapter' { $adapter }
        'Consumer' { $actual }
        'Graph' { 'ReferencedMultiTargetCompilersKeepSeparateSnapshotsAndUserHooks' }
        'Discover' { '*' }
    }
    $arguments = @('--project', (Join-Path $PSScriptRoot 'LithoSharp.Tool.Tests.csproj'), '--no-build', '--no-restore', '-c', $Configuration,
        '--framework', $Framework, '--treenode-filter', "/*/LithoSharp.Tests/CompilerDiagnosticPreflightTests/$selection")
    if ($Mode -eq 'Discover') {
        & $dotNetPath test @arguments --list-tests
    } else {
        $arguments += @('--report-trx', '--results-directory', (Join-Path $work 'trx'), '--fail-fast')
        if ($VerificationScript) { & $VerificationScript -Action test -Arguments $arguments }
        else { & $dotNetPath test @arguments }
    }
    $result = $LASTEXITCODE
    if (!$result -and $Mode -eq 'Consumer') {
        $restored = Get-ChildItem -LiteralPath (Join-Path $consumer 'packages/lithosharp') -Filter '*.nupkg' -File -Recurse
        if (@($restored).Count -ne 1 -or (Get-FileHash -LiteralPath $restored.FullName).Hash -ne $CoreSha256) {
            throw 'The diagnostic fixture did not restore the reviewed Core package.'
        }
    }
} finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
exit $result
