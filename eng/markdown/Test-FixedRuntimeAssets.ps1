[CmdletBinding()]
param([Parameter(Mandatory)] [string] $AssetsPath)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$pair = Get-Content -LiteralPath (Join-Path $repo 'eng/markdown/component-pair.json') -Raw | ConvertFrom-Json -AsHashtable
$assets = Get-Content -LiteralPath $AssetsPath -Raw | ConvertFrom-Json -AsHashtable
$keys = @($assets.libraries.Keys | Where-Object { $_ -match '^Syntamark/' })
$expected = "Syntamark/$($pair.componentVersion)"
if ($keys.Count -ne 1 -or $keys[0] -cne $expected -or $assets.libraries[$expected].type -ne 'package') {
    throw "Expected the fixed runtime package $expected, without a ProjectReference substitute."
}
$assemblyHashes = $pair.artifacts.runtime.assemblySha256
if ($assemblyHashes -is [string]) { $assemblyHashes = @{ 'net10.0' = $assemblyHashes } }
$selectedDlls = @{}
foreach ($target in $assets.targets.GetEnumerator()) {
    $package = $target.Value[$expected]
    if (!$package) { continue }
    $compile = @($package.compile.Keys)
    $runtime = @($package.runtime.Keys)
    if ($compile.Count -ne 1 -or $runtime.Count -ne 1 -or $compile[0] -cne $runtime[0] -or
        $runtime[0] -cnotmatch '^lib/([^/]+)/Syntamark\.dll$') {
        throw "$($target.Key) did not resolve matching compile and runtime DLLs for $expected."
    }
    $assetFramework = $Matches[1]
    $targetFramework = $target.Key.Split('/')[0]
    if (!$assemblyHashes[$assetFramework] -or
        ($assemblyHashes[$targetFramework] -and $assetFramework -cne $targetFramework)) {
        throw "$($target.Key) resolved an unexpected DLL for $($expected): $($runtime[0])."
    }
    $selectedDlls[$runtime[0]] = $assemblyHashes[$assetFramework]
}
if (!$selectedDlls.Count) { throw "No target resolved a runtime DLL for $expected." }
$found = $false
foreach ($folder in $assets.packageFolders.Keys) {
    $directory = Join-Path $folder "syntamark/$($pair.componentVersion)"
    $archive = Join-Path $directory $pair.artifacts.runtime.fileName.ToLowerInvariant()
    if (!(Test-Path -LiteralPath $archive)) { continue }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -cne $pair.artifacts.runtime.sha256) {
        throw 'Restored runtime nupkg bytes differ from the fixed pair.'
    }
    foreach ($dll in $selectedDlls.GetEnumerator()) {
        $path = Join-Path $directory $dll.Key
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $dll.Value) {
            throw "Restored runtime DLL bytes differ from the fixed pair: $($dll.Key)."
        }
    }
    $found = $true
}
if (!$found) { throw 'The fixed runtime archive was not found in the actual restore folders.' }
Write-Host "Verified restored fixed runtime: $expected"
