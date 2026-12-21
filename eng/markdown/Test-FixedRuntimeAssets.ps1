[CmdletBinding()]
param([Parameter(Mandatory)] [string] $AssetsPath)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$component = Get-Content -LiteralPath (Join-Path $repo 'eng/markdown/component.json') -Raw | ConvertFrom-Json -AsHashtable
$assets = Get-Content -LiteralPath $AssetsPath -Raw | ConvertFrom-Json -AsHashtable
$keys = @($assets.libraries.Keys | Where-Object { $_ -match '^Syntamark[./]' })
$expected = "Syntamark/$($component.componentVersion)"
if ($keys.Count -ne 1 -or $keys[0] -cne $expected -or $assets.libraries[$expected].type -ne 'package') {
    throw "Expected the fixed runtime package $expected, without a ProjectReference substitute."
}
$assemblyHashes = $component.assemblySha256
$selectedDlls = @{}
foreach ($target in $assets.targets.GetEnumerator()) {
    $package = $target.Value[$expected]
    if (!$package) { throw "$($target.Key) did not resolve $expected." }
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
    $directory = Join-Path $folder "syntamark/$($component.componentVersion)"
    $archive = Join-Path $directory $component.fileName.ToLowerInvariant()
    if (!(Test-Path -LiteralPath $archive)) { continue }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -cne $component.sha256) {
        throw 'Restored runtime nupkg bytes differ from the pinned Syntamark package.'
    }
    foreach ($dll in $selectedDlls.GetEnumerator()) {
        $path = Join-Path $directory $dll.Key
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $dll.Value) {
            throw "Restored runtime DLL bytes differ from the pinned Syntamark package: $($dll.Key)."
        }
    }
    $found = $true
}
if (!$found) { throw 'The fixed runtime archive was not found in the actual restore folders.' }
Write-Host "Verified restored fixed runtime: $expected"
