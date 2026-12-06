[CmdletBinding()]
param()
# Select the staged pair, props, matrix, parser stamp and lock files before running acceptance.
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$manifest = Join-Path $PSScriptRoot 'component-pair.json'
$pair = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
$runId = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$evidence = Join-Path $repo "artifacts/markdown-pair-consumers/$runId"
$packageCache = Join-Path ([IO.Path]::GetTempPath()) "fp-$runId"
$null = New-Item -ItemType Directory -Path $evidence, $packageCache
$result = [ordered]@{ state = 'RUNNING'; componentVersion = $pair.componentVersion; parserVersion = $pair.parserVersion; startedAt = [DateTimeOffset]::UtcNow.ToString('O') }
$resultPath = Join-Path $evidence 'consumers.json'
[IO.File]::WriteAllText($resultPath, ($result | ConvertTo-Json))
$previousPackages = $env:NUGET_PACKAGES
$env:NUGET_PACKAGES = $packageCache
Push-Location $repo
try {
    & (Join-Path $repo 'eng/Test-VersionMatrix.ps1')
    $identity = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'MarkdownYamlIdentity.cs') -Raw
    if (!$identity.Contains('ParserVersion = "' + $pair.parserVersion + '"')) { throw 'The expected parser stamp differs from the selected pair.' }
    & node (Join-Path $PSScriptRoot 'Verify-FixedPair.mjs') verify-fixed (Join-Path $PSScriptRoot 'feed')
    if ($LASTEXITCODE -ne 0) { throw 'Fixed pair publication/byte verification failed.' }
    foreach ($id in @('Syntamark', 'Syntamark.Source')) {
        & (Join-Path $repo 'eng/Validate-Package.ps1') -PackageDirectory (Join-Path $PSScriptRoot 'feed') -PackageId $id -ExpectedVersion $pair.componentVersion
    }
    & dotnet build src/LithoSharp.Generators/LithoSharp.Generators.csproj -c Release -p:RestoreLockedMode=true --no-incremental --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Selected Source did not build in the actual Generator.' }
    $generator = Join-Path $repo 'src/LithoSharp.Generators/bin/Release/netstandard2.0/LithoSharp.Generators.dll'
    # This existing canary is outside the solution and compares the actual Generator with the restored runtime.
    foreach ($framework in @('net10.0', 'net11.0')) {
        $frameworkEvidence = Join-Path $evidence $framework
        $null = New-Item -ItemType Directory -Path $frameworkEvidence
        $artifactResult = Join-Path $frameworkEvidence 'artifacts.json'
        & dotnet run --project tests/LithoSharp.Markdown.Artifacts -c Release --framework $framework "-p:SyntamarkArtifactVersion=$($pair.componentVersion)" -p:RestorePackagesWithLockFile=false -- $manifest $generator $artifactResult
        if ($LASTEXITCODE -ne 0) { throw "Selected runtime/Source metadata, facts or expected-stamp guards differ for $framework." }
        $loaded = Get-Content -LiteralPath $artifactResult -Raw | ConvertFrom-Json
        $assemblyHashes = $pair.artifacts.runtime.assemblySha256
        $expectedHash = if ($assemblyHashes -is [string]) { $assemblyHashes } else { $assemblyHashes.$framework }
        if (!$expectedHash -or $loaded.runtimeAssemblySha256 -cne $expectedHash) {
            throw "$framework consumer loaded a runtime DLL different from the corresponding fixed asset."
        }
        & dotnet run --project tests/LithoSharp.Markdown.Portability -c Release --framework $framework -p:RestoreLockedMode=true 2>&1 |
            ForEach-Object { $_.ToString() } | Tee-Object -Variable portabilityOutput | Write-Host
        $portabilityExitCode = $LASTEXITCODE
        @{ framework = $framework; exitCode = $portabilityExitCode; output = @($portabilityOutput) } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $frameworkEvidence 'portability.json')
        if ($portabilityExitCode -ne 0) { throw "Selected runtime/portable/Generator consumers differ for $framework." }
    }
    & (Join-Path $PSScriptRoot 'Test-FixedRuntimeAssets.ps1') -AssetsPath (Join-Path $repo 'src/LithoSharp/obj/project.assets.json')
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
Write-Host "Actual fixed-pair consumers passed for $($pair.componentVersion). Packaged compiler/template acceptance remains a separate release check."
