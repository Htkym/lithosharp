[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PackageDirectory,
    [ValidateNotNullOrEmpty()] [string] $CandidateVersion,
    [ValidateNotNullOrEmpty()] [string] $WorkDirectory,
    [ValidateNotNullOrEmpty()] [string] $DependencyPackageDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if ($PSBoundParameters.ContainsKey('WorkDirectory')) {
    $WorkDirectory = [IO.Path]::GetFullPath($WorkDirectory, $repo)
    $relative = [IO.Path]::GetRelativePath($repo, $WorkDirectory)
    if ([IO.Path]::GetDirectoryName($WorkDirectory) -eq $null -or $relative -eq '.' -or
        [IO.Path]::IsPathRooted($relative) -or $relative -eq '..' -or $relative.StartsWith('..' + [IO.Path]::DirectorySeparatorChar) -or
        (Test-Path -LiteralPath $WorkDirectory)) {
        throw 'WorkDirectory must be a new dedicated directory inside the repository.'
    }
    for ($parent = [IO.DirectoryInfo]::new([IO.Path]::GetDirectoryName($WorkDirectory)); $null -ne $parent; $parent = $parent.Parent) {
        if ($parent.Exists -and ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw 'WorkDirectory must not traverse a link or reparse point.'
        }
    }
}
if ($PSBoundParameters.ContainsKey('DependencyPackageDirectory')) {
    $DependencyPackageDirectory = [IO.Path]::GetFullPath($DependencyPackageDirectory, $repo)
    if (!(Test-Path -LiteralPath $DependencyPackageDirectory -PathType Container)) {
        throw 'DependencyPackageDirectory must contain the previously audited dependency archives.'
    }
}
& node --test (Join-Path $PSScriptRoot 'Test-PackageServeProcessOwnership.mjs')
if ($LASTEXITCODE -ne 0) { throw 'Package serve process ownership checks failed.' }
if (!$CandidateVersion) {
    $CandidateVersion = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'version-matrix.json') -Raw | ConvertFrom-Json).lithosharpTarget
}

function Get-PublishedFiles([string] $Site, [string] $Manifest) {
    $dist = Join-Path $Site 'dist'
    $snapshot = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($file in Get-ChildItem -LiteralPath $dist -Force -Recurse -File) {
        $name = [IO.Path]::GetRelativePath($dist, $file.FullName).Replace('\', '/')
        if ($name -match '(^|/)\.lithosharp' -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Non-public file in output: $name"
        }
        $snapshot.Add($name, (Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant())
    }
    if (!$snapshot.ContainsKey('index.html') -or !$snapshot.ContainsKey('welcome.html') -or !$snapshot.ContainsKey('search-index.json')) {
        throw "Incomplete guide at $dist."
    }
    if ($Manifest) {
        $entries = @(Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json)
        if (Compare-Object @($snapshot.Keys) $entries.path -CaseSensitive) { throw "Deploy manifest differs from $dist." }
        foreach ($item in $entries) {
            $bytes = (Get-Item -LiteralPath (Join-Path $dist $item.path)).Length
            if ($item.size -ne $bytes -or $item.sha256 -cne $snapshot[$item.path] -or !$item.contentType) {
                throw "Bad deployment metadata for $($item.path)."
            }
        }
    }
    return ($snapshot | ConvertTo-Json -Compress)
}

$packages = [IO.Path]::GetFullPath($PackageDirectory)
$fixture = if ($PSBoundParameters.ContainsKey('WorkDirectory')) { $WorkDirectory } else { Join-Path $repo ('.tmp/template-package-test-' + [Guid]::NewGuid().ToString('N')) }
$null = New-Item -ItemType Directory -Path $fixture
$sourcePackages = $packages
$packages = Join-Path $fixture 'feed'
$null = New-Item -ItemType Directory -Path $packages
foreach ($id in @('LithoSharp', 'LithoSharp.Tool', 'LithoSharp.Mdx', 'LithoSharp.Testing')) {
    $candidateFile = Join-Path $sourcePackages "$id.$CandidateVersion.nupkg"
    if (Test-Path -LiteralPath $candidateFile -PathType Leaf) {
        Copy-Item -LiteralPath $candidateFile -Destination $packages
    }
}
if ($PSBoundParameters.ContainsKey('DependencyPackageDirectory')) {
    foreach ($archive in (Get-ChildItem -LiteralPath $DependencyPackageDirectory -File -Filter '*.nupkg')) {
        if ($archive.Name -match '^(?:LithoSharp(?:\.|$)|Syntamark(?:\.|$))') { continue }
        $destination = Join-Path $packages $archive.Name
        if (Test-Path -LiteralPath $destination) {
            if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -cne
                (Get-FileHash -LiteralPath $archive.FullName -Algorithm SHA256).Hash) {
                throw 'Refusing to overwrite different dependency archive bytes in the private feed.'
            }
        } else { Copy-Item -LiteralPath $archive.FullName -Destination $destination }
    }
}
& (Join-Path $repo 'eng/markdown/Copy-FixedRuntime.ps1') -PackageDirectory $packages
$oldPackages = $env:NUGET_PACKAGES
$oldHome = $env:DOTNET_CLI_HOME
$oldTimestamp = $env:SOURCE_DATE_EPOCH
$oldCertificate = $env:DOTNET_GENERATE_ASPNET_CERTIFICATE
$oldLithoSharpVersion = $env:LithoSharpVersion
try {
    $env:NUGET_PACKAGES = Join-Path $fixture 'packages'
    $env:DOTNET_CLI_HOME = Join-Path $fixture 'cli-home'
    $env:SOURCE_DATE_EPOCH = '1767225600'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:LithoSharpVersion = $CandidateVersion
    $toolDirectory = Join-Path $fixture 'tool'
    $config = Join-Path $fixture 'NuGet.Config'
    $escapedPackages = [Security.SecurityElement]::Escape($packages)
    $offlineDependencies = $PSBoundParameters.ContainsKey('DependencyPackageDirectory')
    $remoteSource = if ($offlineDependencies) { '' } else { '<add key="nuget" value="https://api.nuget.org/v3/index.json"/>' }
    $localPatterns = if ($offlineDependencies) { '<package pattern="*"/>' } else { '<package pattern="LithoSharp*"/><package pattern="Syntamark"/>' }
    $remoteMapping = if ($offlineDependencies) { '' } else { '<packageSource key="nuget"><package pattern="*"/></packageSource>' }
    [IO.File]::WriteAllText($config, @"
<configuration>
  <packageSources><clear/><add key="local" value="$escapedPackages"/>$remoteSource</packageSources>
  <packageSourceMapping><clear/><packageSource key="local">$localPatterns</packageSource>$remoteMapping</packageSourceMapping>
</configuration>
"@)
    dotnet tool install LithoSharp.Tool --version $CandidateVersion --tool-path $toolDirectory --configfile $config
    if ($LASTEXITCODE -ne 0) { throw 'Tool package installation failed.' }
    $tool = Join-Path $toolDirectory $(if ($IsWindows) { 'lithosharp.exe' } else { 'lithosharp' })
    $site = Join-Path $fixture 'docs'
    & $tool init $site
    if ($LASTEXITCODE -or (Test-Path (Join-Path $site '*.csproj'))) { throw 'Expected a declarative guide.' }
    $source = Join-Path $site 'content/welcome.md'
    $original = [IO.File]::ReadAllText($source)
    [IO.File]::AppendAllText($source, [Environment]::NewLine + 'Author edit')
    $failure = & $tool init $site 2>&1
    if (!$LASTEXITCODE -or [IO.File]::ReadAllText($source) -notmatch 'Author edit') { throw "init did not preserve the existing guide: $failure" }
    & $tool build $site --dry-run
    if ($LASTEXITCODE -or (Test-Path -LiteralPath (Join-Path $site 'dist'))) { throw 'Dry-run published a site.' }
    $manifest = Join-Path $fixture 'deploy.json'
    & $tool build $site --emit-deploy-manifest $manifest
    if ($LASTEXITCODE) { throw 'Guide build failed.' }
    $snapshot = Get-PublishedFiles $site $manifest
    $warm = & $tool build $site --format json | ConvertFrom-Json
    if ($LASTEXITCODE -or !$warm.cached -or (Get-PublishedFiles $site) -cne $snapshot) { throw 'Warm build changed the guide.' }
    [IO.File]::AppendAllText($source, [Environment]::NewLine + '[broken](#missing-anchor)')
    $failure = & $tool build $site --format json 2>&1 | Out-String
    if (!$LASTEXITCODE -or $failure -notmatch 'missing-anchor' -or (Get-PublishedFiles $site) -cne $snapshot) {
        throw "Invalid input must leave published files intact: $failure"
    }
    [IO.File]::WriteAllText($source, $original)
    & $tool build $site
    if ($LASTEXITCODE) { throw 'Build did not recover.' }
    & $tool verify-dist -o (Join-Path $site 'dist') --base-url https://example.com/
    if ($LASTEXITCODE) { throw 'Published site inspection failed.' }
    & node (Join-Path $repo 'eng/Test-PackageTemplateServe.mjs') $tool $site $CandidateVersion (Join-Path $fixture 'serve-docs')
    if ($LASTEXITCODE) { throw 'Declarative preview did not pass.' }

    $baseline = $null
    foreach ($framework in @('net10.0', 'net11.0')) {
        $project = Join-Path $fixture $framework
        & (Join-Path $PSScriptRoot 'New-PackageConsumer.ps1') -Directory $project -Framework $framework -Version $CandidateVersion
        & $tool build $project -c Release
        if ($LASTEXITCODE) { throw "Factory build failed for $framework." }
        $published = Get-PublishedFiles $project
        if ($baseline -and $published -cne $baseline) { throw 'Factory outputs differ between target frameworks.' }
        $baseline = $published
        if ([IO.File]::ReadAllText((Join-Path $project 'dist/factory.txt')) -cne 'C# factory') { throw 'The custom factory was not loaded.' }
        Push-Location $project
        try {
            dotnet (Join-Path $project "bin/Release/$framework/Consumer.dll")
            if ($LASTEXITCODE -or (Get-PublishedFiles $project) -cne $published) { throw "CLI and library disagree for $framework." }
        } finally { Pop-Location }
        & node (Join-Path $repo 'eng/Test-PackageTemplateServe.mjs') $tool $project $CandidateVersion (Join-Path $fixture "serve-$framework")
        if ($LASTEXITCODE) { throw "Factory preview did not pass for $framework." }
    }

    $mdx = Join-Path $fixture 'mdx'
    & $tool init $mdx
    if ($LASTEXITCODE) { throw 'MDX guide initialization failed.' }
    $worker = @(Get-ChildItem -LiteralPath $toolDirectory -File -Force -Recurse -Filter 'render.mjs' |
        Where-Object { $_.FullName.Replace('\', '/').EndsWith('/tools/net11.0/any/worker/render.mjs', [StringComparison]::Ordinal) })
    if ($worker.Count -ne 1) { throw 'Expected one packaged .NET 11 MDX worker.' }
    & $tool restore-mdx $worker[0].DirectoryName
    if ($LASTEXITCODE) { throw 'Explicit worker restore failed.' }
    $component = New-Item -ItemType Directory -Path (Join-Path $fixture 'component')
    '{"name":"fixture-counter","version":"1.0.0","type":"module","main":"index.jsx"}' | Set-Content (Join-Path $component 'package.json')
    'export default function Counter({value}) {return <button>External package {value}</button>}' | Set-Content (Join-Path $component 'index.jsx')
    Push-Location $component
    try {
        npm pack --ignore-scripts --pack-destination $mdx
        if ($LASTEXITCODE) { throw 'React package creation failed.' }
    } finally { Pop-Location }
    Push-Location $mdx
    try {
        npm install ./fixture-counter-1.0.0.tgz --ignore-scripts --no-audit --no-fund
        if ($LASTEXITCODE) { throw 'Explicit React package restore failed.' }
    } finally { Pop-Location }
    @'
import Counter from 'fixture-counter'

Example
-------

<Counter value={7} />
'@ | Set-Content -LiteralPath (Join-Path $mdx 'content/example.mdx')
    & $tool build $mdx
    if ($LASTEXITCODE) { throw 'MDX guide build failed.' }
    $html = [IO.File]::ReadAllText((Join-Path $mdx 'dist/example.html'))
    if ($html -notmatch 'External package (<!-- -->)?7' -or $html -notmatch '<script type="module" src="/_mdx/') {
        throw 'External React component or hydration entry missing from the MDX guide.'
    }
    & node (Join-Path $repo 'eng/Test-PackageTemplateServe.mjs') $tool $mdx $CandidateVersion (Join-Path $fixture 'serve-mdx')
    if ($LASTEXITCODE) { throw 'MDX preview did not pass.' }
}
finally {
    $env:NUGET_PACKAGES = $oldPackages
    $env:DOTNET_CLI_HOME = $oldHome
    $env:SOURCE_DATE_EPOCH = $oldTimestamp
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = $oldCertificate
    $env:LithoSharpVersion = $oldLithoSharpVersion
}
