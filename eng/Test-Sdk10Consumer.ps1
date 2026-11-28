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
$hive = Join-Path $work 'hive'
$packages = Join-Path $work 'packages'
$site = Join-Path $work 'site'
$version = '5.0.0'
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
  </packageSources>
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

    Invoke-CheckedDotnet new install (Join-Path $feed "LithoSharp.ProjectTemplates.$version.nupkg") --debug:custom-hive $hive
    Invoke-CheckedDotnet new lithosharp-docs -n Sdk10Site -o $site --no-update-check --debug:custom-hive $hive
    $project = Join-Path $site 'Sdk10Site.csproj'
    $xml = [xml](Get-Content -LiteralPath $project -Raw)
    if ($xml.Project.PropertyGroup.TargetFramework -cne 'net10.0' -or $xml.SelectSingleNode('/Project/PropertyGroup/LithoSharpVersion').InnerText -cne $version -or $xml.SelectNodes('//ProjectReference').Count) {
        throw "Expected a package-only net10.0 template with the $version default."
    }

    Invoke-CheckedDotnet restore $project --configfile $config --packages $packages
    $assetsPath = Join-Path $site 'obj/project.assets.json'
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable
    foreach ($id in @('LithoSharp', 'LithoSharp.Generators', 'LithoSharp.Analyzers')) {
        if (!$assets.targets['net10.0'].Contains("$id/$version")) { throw "Expected $id $version in the net10.0 restore." }
    }
    & (Join-Path $PSScriptRoot 'markdown/Test-FixedRuntimeAssets.ps1') -AssetsPath $assetsPath

    $generator = Join-Path $packages "lithosharp.generators/$version/analyzers/dotnet/cs/LithoSharp.Generators.dll"
    & (Join-Path $PSScriptRoot 'Test-GeneratorHostCompatibility.ps1') -GeneratorPath $generator -SdkVersion $SdkVersion
    if ($LASTEXITCODE -ne 0) { throw "The packed generator is incompatible with SDK $SdkVersion." }
    $generated = Join-Path $work 'generated'
    Invoke-CheckedDotnet build $project --configuration Release --no-restore --disable-build-servers '-p:EmitCompilerGeneratedFiles=true' "-p:CompilerGeneratedFilesOutputPath=$generated" '-warnaserror:CS8032,CS9057,CS8784,CS8785'
    $generatedGuides = Get-ChildItem -LiteralPath (Join-Path $generated 'LithoSharp.Generators') -Recurse -File -Filter 'Guides.*.g.cs'
    if (!$generatedGuides) { throw 'The packed generator did not emit Guides sources for the template.' }

    Push-Location $site
    try { Invoke-CheckedDotnet (Join-Path $site 'bin/Release/net10.0/Sdk10Site.dll') }
    finally { Pop-Location }
    if (!(Test-Path -LiteralPath (Join-Path $site 'dist/guide/getting-started/index.html') -PathType Leaf)) {
        throw 'The generated guide page is missing.'
    }
    Write-Host "Built and generated the packed $version documentation template using only SDK $SdkVersion."
} finally {
    Pop-Location
    foreach ($key in $previousEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($key, $previousEnvironment[$key])
    }
}
