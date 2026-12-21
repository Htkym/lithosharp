param(
    [string]$LithoSharpVersion = '6.0.0',
    [string[]]$PackageFeed = @(),
    [string]$Output = (Join-Path $PSScriptRoot 'dist'),
    [string]$WorkDirectory,
    [string]$BaseUrl = 'https://example.invalid/',
    [string]$PublishedPackageDirectory
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (!$WorkDirectory) {
    $WorkDirectory = Join-Path ([IO.Path]::GetTempPath()) ('ls-web-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
}
$work = [IO.Path]::GetFullPath($WorkDirectory)
$outputPath = [IO.Path]::GetFullPath($Output)
$root = [IO.Path]::GetFullPath($PSScriptRoot)
$null = New-Item -ItemType Directory -Force -Path $work
$packages = Join-Path $work 'p'
$sources = @('https://api.nuget.org/v3/index.json')
if ($PublishedPackageDirectory -and $PackageFeed.Count) { throw 'Published Pages builds cannot use candidate feeds.' }
foreach ($feed in $PackageFeed) {
    if ($feed -match '^https://') { $sources += $feed }
    else { $sources += (Resolve-Path -LiteralPath $feed).Path }
}
$config = Join-Path $work 'NuGet.Config'
$sourceXml = for ($index = 0; $index -lt $sources.Count; $index++) {
    '<add key="source' + $index + '" value="' + [Security.SecurityElement]::Escape($sources[$index]) + '" />'
}
$mappings = if ($PackageFeed.Count) {
    '<packageSource key="source0"><package pattern="*" /></packageSource>'
    foreach ($index in 1..$PackageFeed.Count) {
        '<packageSource key="source' + $index + '"><package pattern="LithoSharp*" /><package pattern="Syntamark" /></packageSource>'
    }
}
[IO.File]::WriteAllText($config, '<configuration><packageSources><clear />' + ($sourceXml -join '') +
    '</packageSources><packageSourceMapping><clear />' + ($mappings -join '') + '</packageSourceMapping></configuration>')

$longestInput = Get-ChildItem -LiteralPath $root -Recurse -File |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj|dist)[\\/]' } |
    Sort-Object { $_.FullName.Length } -Descending | Select-Object -First 1
$expandedPaths = @($longestInput.FullName, (Join-Path $packages "lithosharp/$LithoSharpVersion/analyzers/dotnet/cs/LithoSharp.Generators.dll"),
    (Join-Path $outputPath 'examples/ja/typed-content/index.html'))
foreach ($feed in $sources | Where-Object { $_ -notmatch '^https://' }) {
    foreach ($package in Get-ChildItem -LiteralPath $feed -Filter '*.nupkg' -File) {
        $archive = [IO.Compression.ZipFile]::OpenRead($package.FullName)
        try {
            $spec = $archive.Entries | Where-Object { $_.FullName.EndsWith('.nuspec', [StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
            if (!$spec) { throw "Missing package specification: $($package.FullName)" }
            $reader = [IO.StreamReader]::new($spec.Open())
            try { [xml]$metadata = $reader.ReadToEnd() } finally { $reader.Dispose() }
            $packageRoot = $metadata.package.metadata.id.ToLowerInvariant() + '/' + $metadata.package.metadata.version.ToLowerInvariant()
            foreach ($entry in $archive.Entries) {
                $expandedPaths += Join-Path $packages ($packageRoot + '/' + $entry.FullName)
            }
        } finally { $archive.Dispose() }
    }
}
$maxPath = $expandedPaths | Sort-Object Length -Descending | Select-Object -First 1
if ($maxPath.Length -gt 240) { throw "Choose shorter source, work and output directories. Longest planned path: $maxPath" }
Write-Host "Longest planned path: $($maxPath.Length) characters. Work: $work"

function Invoke-Checked([scriptblock]$Action) {
    & $Action
    if ($LASTEXITCODE -ne 0) { throw "Command failed with exit code $LASTEXITCODE." }
}
Invoke-Checked { node (Join-Path $root 'validate-coverage.mjs') }
Invoke-Checked { node (Join-Path $root 'update-documentation-inventory.mjs') }
$project = Join-Path $root 'LithoSharp.Website.csproj'
$checks = Join-Path $root 'checks/LithoSharp.Website.Checks.csproj'
Push-Location $root
$environment = @{
    LITHOSHARP_SITE_PACKAGE_VERSION = $LithoSharpVersion
    LITHOSHARP_WEBSITE_URL = $BaseUrl
    LITHOSHARP_WEBSITE_MATERIAL = (Join-Path $work 'api')
    LITHOSHARP_SITE_LOCK_DIRECTORY = (Join-Path $work 'locks')
    NUGET_PACKAGES = $packages
}
$previous = @{}
try {
    foreach ($key in $environment.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key, $environment[$key])
    }
    $null = New-Item -ItemType Directory -Force -Path $env:LITHOSHARP_SITE_LOCK_DIRECTORY
    Invoke-Checked { dotnet restore $project --force-evaluate --configfile $config }
    Invoke-Checked { dotnet restore $checks --force-evaluate --configfile $config }
    Invoke-Checked { dotnet restore $project --locked-mode --configfile $config }
    Invoke-Checked { dotnet restore $checks --locked-mode --configfile $config }
    if ($PublishedPackageDirectory) {
        & (Join-Path $root '../eng/Test-PagesPackageConsumption.ps1') -SiteRoot $root -PackageCache $packages -PublishedPackageDirectory $PublishedPackageDirectory -Version $LithoSharpVersion
    }
    $tools = Join-Path $work ('t-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    Invoke-Checked { dotnet tool install LithoSharp.Tool --version $LithoSharpVersion --tool-path $tools --configfile $config }
    $cli = Join-Path $tools $(if ($IsWindows) { 'lithosharp.exe' } else { 'lithosharp' })
    if ($PublishedPackageDirectory) {
        $name = "lithosharp.tool.$LithoSharpVersion.nupkg"
        $installed = Join-Path $tools ".store/lithosharp.tool/$LithoSharpVersion/lithosharp.tool/$LithoSharpVersion/$name"
        $published = Join-Path $PublishedPackageDirectory $name
        if ((Get-FileHash -LiteralPath $installed).Hash -cne (Get-FileHash -LiteralPath $published).Hash) {
            throw 'Installed CLI differs from the verified official package.'
        }
    }
    Invoke-Checked { dotnet test --project $checks --configuration Release --no-restore }
    Invoke-Checked { & $cli build $project -c Release --no-restore -o $outputPath --state-dir (Join-Path $work 'state') --emit-deploy-manifest (Join-Path $work 'deploy.json') }
    Invoke-Checked { node (Join-Path $root 'validate-api-localization.mjs') --material (Join-Path $work 'api/english-units.json') }
    Invoke-Checked { node (Join-Path $root 'validate-generated-site.mjs') --inputs $work --output $outputPath --base-url $BaseUrl }
    Invoke-Checked { node (Join-Path $root 'validate-navigation.mjs') $outputPath $BaseUrl }
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
    Pop-Location
}
Write-Host "Website and compiled examples checked: $outputPath"
