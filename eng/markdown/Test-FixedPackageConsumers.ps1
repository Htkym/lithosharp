[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$component = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'component.json') -Raw | ConvertFrom-Json
$feed = Join-Path $PSScriptRoot 'feed'
$project = Join-Path $repo 'tests/LithoSharp.Markdown.Portability'
$runId = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$evidence = Join-Path $repo "artifacts/markdown-package-consumers/$runId"
$packageCache = Join-Path ([IO.Path]::GetTempPath()) "sm-$runId"
$null = New-Item -ItemType Directory -Path $evidence, $packageCache
$result = [ordered]@{
    state = 'RUNNING'
    componentVersion = $component.componentVersion
    sha256 = $component.sha256
    startedAt = [DateTimeOffset]::UtcNow.ToString('O')
}
$resultPath = Join-Path $evidence 'consumers.json'
[IO.File]::WriteAllText($resultPath, ($result | ConvertTo-Json))
$previousPackages = $env:NUGET_PACKAGES
$env:NUGET_PACKAGES = $packageCache
Push-Location $repo
try {
    & (Join-Path $repo 'eng/Test-VersionMatrix.ps1')
    & (Join-Path $repo 'eng/Validate-Package.ps1') -PackageDirectory $feed -PackageId Syntamark -ExpectedVersion $component.componentVersion
    & dotnet restore $project --locked-mode --force
    if ($LASTEXITCODE -ne 0) { throw 'Locked restore of the Syntamark consumers failed.' }
    $metadata = Join-Path $packageCache "syntamark/$($component.componentVersion)/.nupkg.metadata"
    $source = (Get-Content -LiteralPath $metadata -Raw | ConvertFrom-Json).source
    if ([IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($source)) -cne $feed) {
        throw "Syntamark was restored from an unexpected source: $source"
    }
    foreach ($name in @('LithoSharp', 'LithoSharp.Generators', 'LithoSharp.Analyzers')) {
        & (Join-Path $PSScriptRoot 'Test-FixedRuntimeAssets.ps1') -AssetsPath (Join-Path $repo "src/$name/obj/project.assets.json")
    }
    & dotnet build $project -c Release --no-incremental --no-restore --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Rebuilding the Syntamark consumers failed.' }
    foreach ($framework in @('net10.0', 'net11.0')) {
        & dotnet run --project $project -c Release --framework $framework --no-build 2>&1 |
            ForEach-Object { $_.ToString() } | Tee-Object -Variable output | Write-Host
        $code = $LASTEXITCODE
        $receipt = [ordered]@{ framework = $framework; exitCode = $code; output = @($output) }
        if ($code -eq 0) {
            $bin = Join-Path $project "bin/Release/$framework"
            $receipt.runtime = (Get-FileHash -LiteralPath (Join-Path $bin 'Syntamark.dll')).Hash.ToLowerInvariant()
            $receipt.portable = (Get-FileHash -LiteralPath (Join-Path $bin 'Portable/Syntamark.dll')).Hash.ToLowerInvariant()
        }
        $receipt | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidence "$framework.json")
        if ($code -ne 0) { throw "Syntamark consumer failed for $framework." }
        if ($receipt.runtime -cne $component.assemblySha256.$framework -or
            $receipt.portable -cne $component.assemblySha256.'netstandard2.0') {
            throw "Syntamark consumer used different runtime or portable binaries for $framework."
        }
    }
    $result.state = 'PASS'
} catch {
    $result.state = 'FAIL'
    $result['error'] = $_.Exception.Message
    throw
} finally {
    Pop-Location
    $env:NUGET_PACKAGES = $previousPackages
    $result['completedAt'] = [DateTimeOffset]::UtcNow.ToString('O')
    [IO.File]::WriteAllText($resultPath, ($result | ConvertTo-Json))
}
Write-Host "Runtime and compiler consumers passed for Syntamark $($component.componentVersion)."
