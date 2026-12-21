[CmdletBinding()]
param([Parameter(Mandatory)] [string] $PackageDirectory)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$component = Get-Content -LiteralPath (Join-Path $repo 'eng/markdown/component.json') -Raw | ConvertFrom-Json
$feed = Join-Path $PSScriptRoot 'feed'
& (Join-Path $repo 'eng/Validate-Package.ps1') -PackageDirectory $feed -PackageId Syntamark -ExpectedVersion $component.componentVersion
$null = New-Item -ItemType Directory -Force -Path $PackageDirectory
$source = Join-Path $feed $component.fileName
$destination = Join-Path (Resolve-Path -LiteralPath $PackageDirectory).Path $component.fileName
if (!(Test-Path -LiteralPath $destination)) { [IO.File]::Copy($source, $destination) }
if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant() -cne $component.sha256) {
    throw 'Copied runtime differs from the pinned Syntamark package.'
}
