[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PackageDirectory,
    [Parameter(Mandatory)] [ValidatePattern('^10\.0\.\d+$')] [string] $SdkVersion,
    [Parameter(Mandatory)] [string] $Output
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$feed = (Resolve-Path -LiteralPath $PackageDirectory).Path
$work = [IO.Path]::GetFullPath($Output)
$null = New-Item -ItemType Directory -Path $work
$packages = Join-Path $work 'packages'
$site = Join-Path $work 'site'
$version = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'version-matrix.json') -Raw | ConvertFrom-Json).lithosharpTarget
$componentFeed = Join-Path $work 'markdown-fixed'
& (Join-Path $PSScriptRoot 'markdown/Copy-FixedRuntime.ps1') -PackageDirectory $componentFeed
$config = Join-Path $work 'NuGet.Config'
$candidateSource = [Security.SecurityElement]::Escape($feed)
$componentSource = [Security.SecurityElement]::Escape($componentFeed)
[IO.File]::WriteAllText($config, @"
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="$candidateSource" />
    <add key="markdown-fixed" value="$componentSource" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="candidate"><package pattern="LithoSharp" /><package pattern="LithoSharp.Tool" /></packageSource>
    <packageSource key="markdown-fixed"><package pattern="Syntamark" /></packageSource>
    <packageSource key="nuget.org"><package pattern="AngleSharp" /></packageSource>
  </packageSourceMapping>
</configuration>
"@)

$settings = @{ sdk = @{ version = $SdkVersion; rollForward = 'disable'; allowPrerelease = $false } }
$settings | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $work 'global.json')

function Invoke-CheckedDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed with exit code $LASTEXITCODE." }
}

$isolatedEnvironment = @{
    DOTNET_CLI_HOME = (Join-Path $work 'cli-home')
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_NOLOGO = '1'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    NUGET_PACKAGES = $packages
    LithoSharpVersion = $null
}
$previousEnvironment = @{}
foreach ($key in $isolatedEnvironment.Keys) {
    $previousEnvironment[$key] = [Environment]::GetEnvironmentVariable($key)
    [Environment]::SetEnvironmentVariable($key, $isolatedEnvironment[$key])
}

Push-Location $work
try {
    $sdks = @(Invoke-CheckedDotnet --list-sdks)
    $sdks | Write-Host
    if ($sdks.Count -ne 1 -or $sdks[0] -notmatch ('^' + [regex]::Escape($SdkVersion) + ' \[')) {
        throw "Expected only SDK $SdkVersion."
    }
    $runtimes = @(Invoke-CheckedDotnet --list-runtimes)
    $runtimes | Write-Host
    if (!$runtimes -or @($runtimes | Where-Object { $_ -notmatch '^\S+ 10\.0\.' }).Count) {
        throw 'Expected only .NET 10 runtimes.'
    }
    if ((Invoke-CheckedDotnet --version) -cne $SdkVersion) { throw "Expected active SDK $SdkVersion." }

    & (Join-Path $PSScriptRoot 'New-PackageConsumer.ps1') -Directory $site -Framework net10.0 -Version $version
    $project = Join-Path $site 'Consumer.csproj'
    Invoke-CheckedDotnet restore $project --configfile $config --packages $packages
    $assetsPath = Join-Path $site 'obj/project.assets.json'
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable
    if (!$assets.targets['net10.0'].Contains("LithoSharp/$version")) { throw "Expected LithoSharp $version." }
    & (Join-Path $PSScriptRoot 'markdown/Test-FixedRuntimeAssets.ps1') -AssetsPath $assetsPath

    $generator = Join-Path $packages "lithosharp/$version/analyzers/dotnet/cs/LithoSharp.Generators.dll"
    & (Join-Path $PSScriptRoot 'Test-GeneratorHostCompatibility.ps1') -GeneratorPath $generator -SdkVersion $SdkVersion
    if ($LASTEXITCODE -ne 0) { throw "The packed generator is incompatible with SDK $SdkVersion." }
    $generated = Join-Path $work 'generated'
    Invoke-CheckedDotnet build $project --configuration Release --no-restore --disable-build-servers '-p:EmitCompilerGeneratedFiles=true' "-p:CompilerGeneratedFilesOutputPath=$generated" '-warnaserror:CS8032,CS9057,CS8784,CS8785'
    $generatedGuides = Get-ChildItem -LiteralPath (Join-Path $generated 'LithoSharp.Generators') -Recurse -File -Filter 'Guides.*.g.cs'
    if (!$generatedGuides) { throw 'The packed generator did not emit Guides sources for the consumer.' }

    Push-Location $site
    try { Invoke-CheckedDotnet (Join-Path $site 'bin/Release/net10.0/Consumer.dll') }
    finally { Pop-Location }
    if (!(Test-Path -LiteralPath (Join-Path $site 'dist/welcome.html') -PathType Leaf)) {
        throw 'The generated guide page is missing.'
    }
    $tool = Join-Path $work 'tool'
    Invoke-CheckedDotnet tool install LithoSharp.Tool --version $version --tool-path $tool --configfile $config
    $entryPoints = @(Get-ChildItem -LiteralPath $tool -Force -Recurse -File -Filter 'LithoSharp.Tool.dll' |
        Where-Object { ($_.DirectoryName -replace '\\', '/') -clike '*/tools/net10.0/any' })
    if ($entryPoints.Count -ne 1) { throw 'Expected a single installed net10.0 tool.' }
    $toolRoot = $entryPoints[0].DirectoryName
    $response = @{ baseDir = $site; projects = @() } | ConvertTo-Json -Compress |
        & dotnet (Join-Path $toolRoot 'compiler/LithoSharp.Compiler.dll')
    if ($LASTEXITCODE -ne 0 -or ($response | ConvertFrom-Json).errors.Count -ne 0) {
        throw 'The installed compiler did not process the SDK 10 request.'
    }

    $image = Join-Path $work 'card.png'
    $font = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../tests/LithoSharp.Cards.Tests/CardFixture.ttf')).Path
    @{ font = $font; format = 'png'; cards = @(@{ title = '日'; site = '口'; path = $image }) } |
        ConvertTo-Json -Compress | & dotnet (Join-Path $toolRoot 'cards/LithoSharp.Cards.dll')
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $image -PathType Leaf) -or !(Get-Item -LiteralPath $image).Length) {
        throw 'The installed card renderer did not produce a PNG.'
    }
    Write-Host "Built the packed $version documentation site and ran both tool companions using only SDK $SdkVersion."
} finally {
    Pop-Location
    foreach ($key in $previousEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($key, $previousEnvironment[$key])
    }
}
