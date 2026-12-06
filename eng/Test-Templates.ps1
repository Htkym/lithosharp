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
[xml] $templatePackage = Get-Content -LiteralPath (Join-Path $repo 'templates/LithoSharp.ProjectTemplates/LithoSharp.ProjectTemplates.csproj') -Raw
$templateVersionProperties = @($templatePackage.SelectNodes('/Project/PropertyGroup/Version'))
if ($templateVersionProperties.Count -ne 1 -or [string]::IsNullOrWhiteSpace($templateVersionProperties[0].InnerText)) {
    throw 'The template package must declare exactly one base Version.'
}
$templateBaseVersion = $templateVersionProperties[0].InnerText
if (!$PSBoundParameters.ContainsKey('CandidateVersion')) { $CandidateVersion = $templateBaseVersion }
$markdownPair = Get-Content -LiteralPath (Join-Path $repo 'eng/markdown/component-pair.json') -Raw | ConvertFrom-Json
$packages = [IO.Path]::GetFullPath($PackageDirectory)
foreach ($id in @('LithoSharp', 'LithoSharp.Mdx', 'LithoSharp.Tool', 'LithoSharp.ProjectTemplates')) {
    $package = Join-Path $packages "$id.$CandidateVersion.nupkg"
    if (!(Test-Path -LiteralPath $package -PathType Leaf)) { throw "Candidate package not found: $package" }
}

function Assert-CandidatePackages([string] $ProjectDirectory, [string[]] $Required) {
    $assetsPath = Join-Path $ProjectDirectory 'obj/project.assets.json'
    if (!(Test-Path -LiteralPath $assetsPath -PathType Leaf)) { throw "Resolved package assets not found: $assetsPath" }
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable
    $resolved = @{}
    foreach ($name in $assets.libraries.Keys) {
        $parts = $name.Split('/')
        if ($parts[0] -notmatch '^(?:LithoSharp(?:\.|$)|Syntamark$)' -or $parts[0] -eq 'LithoSharp.FixtureExtension') { continue }
        $expectedVersion = if ($parts[0] -ceq 'Syntamark') { $markdownPair.componentVersion } else { $CandidateVersion }
        if ($assets.libraries[$name].type -ne 'package' -or $parts[1] -cne $expectedVersion) {
            throw "Expected candidate $expectedVersion, but resolved $name in $ProjectDirectory."
        }
        $resolved[$parts[0]] = $parts[1]
    }
    foreach ($id in $Required) {
        if (!$resolved.ContainsKey($id)) { throw "Required candidate package $id was not resolved in $ProjectDirectory." }
    }
    & (Join-Path $repo 'eng/markdown/Test-FixedRuntimeAssets.ps1') -AssetsPath $assetsPath
    Write-Host ("Resolved candidate packages: {0}" -f (($resolved.Keys | Sort-Object | ForEach-Object { "$_/$($resolved[$_])" }) -join ', '))
}

function Get-SiteOutputSnapshot([string] $OutputDirectory, [switch] $ExpectBuildCache) {
    $manifestName = '.lithosharp-output-manifest.json'
    $manifestPath = Join-Path $OutputDirectory $manifestName
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    $artifacts = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    if ($ExpectBuildCache) {
        $digest = $manifest['buildCache']
        if ($digest -cnotmatch '^[0-9a-f]{64}$') { throw "Missing or invalid build cache digest in $manifestPath." }
        $cacheRoot = Join-Path (Split-Path $OutputDirectory -Parent) '.lithosharp'
        $records = @(Get-ChildItem -LiteralPath $cacheRoot -Directory -Force | ForEach-Object {
            $recordPath = Join-Path $_.FullName "builds/$digest.json"
            if (Test-Path -LiteralPath $recordPath -PathType Leaf) { $recordPath }
        })
        if ($records.Count -ne 1 -or (Get-FileHash -LiteralPath $records[0]).Hash.ToLowerInvariant() -cne $digest) {
            throw "Build cache record $digest is missing, ambiguous or corrupt in $cacheRoot."
        }
        $record = Get-Content -LiteralPath $records[0] -Raw | ConvertFrom-Json -AsHashtable
        if ($record -isnot [Collections.IDictionary] -or $record['Version'] -isnot [long] -or
            $record['Version'] -ne 1 -or $record['Nodes'] -isnot [Array] -or $record['Nodes'].Length -eq 0) {
            throw "Invalid build cache record: $($records[0])."
        }
        $nodeIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $manifest['buildCache'] = @($record['Nodes'] | ForEach-Object {
            if ($_ -isnot [Collections.IDictionary] -or $_['NodeId'] -isnot [string] -or
                [string]::IsNullOrWhiteSpace($_['NodeId']) -or !$nodeIds.Add($_['NodeId']) -or
                $_['NodeKey'] -isnot [string] -or $_['NodeKey'] -cnotmatch '\A[0-9a-f]{64}\z' -or
                $_['Inputs'] -isnot [Array] -or $_['Dependencies'] -isnot [Array] -or $_['Artifacts'] -isnot [Array]) {
                throw "Invalid or duplicate node in build cache: $($records[0])."
            }
            foreach ($cacheInput in $_['Inputs']) {
                if ($cacheInput -isnot [Collections.IDictionary] -or $cacheInput['Kind'] -isnot [long] -or
                    $cacheInput['Kind'] -notin (0..3) -or $cacheInput['Key'] -isnot [string] -or
                    [string]::IsNullOrWhiteSpace($cacheInput['Key']) -or !$cacheInput.Contains('Value') -or
                    ($null -ne $cacheInput['Value'] -and $cacheInput['Value'] -isnot [string] -and
                        $cacheInput['Value'] -isnot [DateTime])) {
                    throw "Invalid input for build cache node $($_['NodeId']): $($records[0])."
                }
            }
            foreach ($artifact in $_['Artifacts']) {
                if (!$artifacts.TryAdd($artifact['RelativePath'], $artifact)) {
                    throw "Duplicate artifact in build cache: $($artifact['RelativePath'])."
                }
            }
            [ordered]@{ NodeId = $_['NodeId']; Dependencies = $_['Dependencies']; Artifacts = $_['Artifacts'] }
        })
    } elseif ($manifest.Contains('buildCache')) {
        throw "Unexpected build cache digest in $manifestPath."
    }
    $files = [Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal)
    Get-ChildItem -LiteralPath $OutputDirectory -File -Recurse -Force | ForEach-Object {
        $path = [IO.Path]::GetRelativePath($OutputDirectory, $_.FullName).Replace('\', '/')
        if ($path -cne $manifestName) { $files.Add($path, $_) }
    }
    $ownedPaths = @($manifest['files'] | Sort-Object -CaseSensitive)
    $actualPaths = @($files.Keys | Sort-Object -CaseSensitive)
    if (($actualPaths -join "`n") -cne ($ownedPaths -join "`n") -or ($ExpectBuildCache -and $artifacts.Count -ne $files.Count)) {
        throw "Artifact paths in the manifest or build cache do not match $OutputDirectory."
    }
    $entries = foreach ($path in $actualPaths) {
        $file = $files[$path]
        $hash = (Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant()
        if ($ExpectBuildCache -and (!$artifacts.ContainsKey($path) -or $artifacts[$path]['Sha256'] -cne $hash -or
            $artifacts[$path]['Length'] -ne $file.Length)) {
            throw "Build cache artifact does not match $($file.FullName)."
        }
        "$($path):$hash"
    }
    @($manifest | ConvertTo-Json -Depth 6 -Compress) + $entries -join "`n"
}

$fixture = if ($PSBoundParameters.ContainsKey('WorkDirectory')) { $WorkDirectory } else { Join-Path $repo ('.tmp/template-package-test-' + [Guid]::NewGuid().ToString('N')) }
$null = New-Item -ItemType Directory -Path $fixture
# Keep caller's validated shipping feed immutable. FixtureExtension belongs
# only to this unique test feed and never to release package artifacts.
$sourcePackages = $packages
$packages = Join-Path $fixture 'feed'
$null = New-Item -ItemType Directory -Path $packages
foreach ($id in @('LithoSharp', 'LithoSharp.Generators', 'LithoSharp.Analyzers', 'LithoSharp.Images', 'LithoSharp.Tool', 'LithoSharp.ProjectTemplates', 'LithoSharp.Testing', 'LithoSharp.Mdx')) {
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
    # Keep both the template hive and package cache separate from the user's installations.
    $env:NUGET_PACKAGES = Join-Path $fixture 'packages'
    $env:DOTNET_CLI_HOME = Join-Path $fixture 'cli-home'
    $env:SOURCE_DATE_EPOCH = '1767225600'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    # MSBuild imports this scoped property in both direct builds and CLI child builds.
    $env:LithoSharpVersion = $CandidateVersion
    $hive = Join-Path $fixture 'template-hive'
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
    dotnet new install (Join-Path $packages "LithoSharp.ProjectTemplates.$CandidateVersion.nupkg") --debug:custom-hive $hive
    if ($LASTEXITCODE -ne 0) { throw 'Template package installation failed.' }
    $tool = Join-Path $toolDirectory $(if ($IsWindows) { 'lithosharp.exe' } else { 'lithosharp' })
    $frameworks = @('net10.0', 'net11.0')
    foreach ($kind in @('docs', 'blog', 'empty', 'mdx')) {
        $defaultSnapshot = $null
        if ($kind -eq 'mdx') {
            $extension = Join-Path $fixture 'extension'
            $null = New-Item -ItemType Directory -Path $extension
            $extensionXml = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>' + ($frameworks -join ';') + '</TargetFrameworks><ImplicitUsings>enable</ImplicitUsings><PackageId>LithoSharp.FixtureExtension</PackageId><Version>1.0.0</Version></PropertyGroup><ItemGroup><PackageReference Include="LithoSharp" Version="' + [Security.SecurityElement]::Escape($CandidateVersion) + '" /></ItemGroup></Project>'
            [IO.File]::WriteAllText((Join-Path $extension 'Extension.csproj'), $extensionXml)
            [IO.File]::WriteAllText((Join-Path $extension 'ExternalContent.cs'), @'
using LithoSharp;
using LithoSharp.Build;
public sealed class ExternalContent : ISiteBuildExtension {
 public Task<SiteBuildContribution> PrepareAsync(SiteBuildContext context, CancellationToken cancellationToken = default) =>
  Task.FromResult(new SiteBuildContribution { Assets = [new SiteGeneratedAsset("fixture:external", "external-extension.txt", System.Text.Encoding.UTF8.GetBytes("external C# package"))] });
}
'@)
            dotnet pack $extension -c Release -o $packages
            if ($LASTEXITCODE -ne 0) { throw 'External C# extension packaging failed.' }
        }
        foreach ($framework in $frameworks) {
            $isDefault = $framework -eq 'net10.0'
            $caseName = $kind
            $project = Join-Path $fixture $kind
            $frameworkArguments = @()
            if (!$isDefault) {
                $caseName = "$kind-$framework"
                $project = Join-Path $fixture "$framework/$kind"
                $frameworkArguments = @('--framework', $framework)
            }
            & $tool new $kind "Test$kind" -o $project @frameworkArguments --no-update-check --debug:custom-hive $hive
            if ($LASTEXITCODE -ne 0) { throw "New $kind for $framework failed." }
            $siteProject = Join-Path $project "Test$kind.csproj"
            $siteXml = [xml][IO.File]::ReadAllText($siteProject)
            $actualFramework = $siteXml.Project.PropertyGroup.TargetFramework
            if ($actualFramework -cne $framework) {
                throw "$kind template generated '$actualFramework'. Expected '$framework'."
            }
            $versionProperty = $siteXml.SelectSingleNode('/Project/PropertyGroup/LithoSharpVersion')
            if ($null -eq $versionProperty -or $versionProperty.InnerText -cne $templateBaseVersion -or $versionProperty.Condition -cne "'`$(LithoSharpVersion)' == ''") {
                throw "$kind template does not declare the overridable package base version $templateBaseVersion."
            }
            $required = @('LithoSharp')
            if ($kind -eq 'mdx') { $required += 'LithoSharp.Mdx' }
            if ($kind -eq 'docs') { $required += 'LithoSharp.Generators', 'LithoSharp.Analyzers' }
            foreach ($reference in $siteXml.SelectNodes('/Project/ItemGroup/PackageReference')) {
                if ($reference.Include -match '^LithoSharp(?:\.|$)' -and $reference.Version -cne '$(LithoSharpVersion)') {
                    throw "$kind template does not use its LithoSharpVersion property for $($reference.Include)."
                }
            }
            if ($kind -eq 'mdx') {
                $fixtureSettings = '<ItemGroup><PackageReference Include="LithoSharp.FixtureExtension" Version="1.0.0" /></ItemGroup>'
                [IO.File]::WriteAllText($siteProject, ([IO.File]::ReadAllText($siteProject)).Replace('</Project>', "$fixtureSettings</Project>"))
                $factory = Join-Path $project 'MdxSiteFactory.cs'
                [IO.File]::WriteAllText($factory, ([IO.File]::ReadAllText($factory)).Replace('Extensions = [docs]', 'Extensions = [docs, new ExternalContent()]'))
                $component = Join-Path $fixture "component-$framework"
                $null = New-Item -ItemType Directory -Path $component
                [IO.File]::WriteAllText((Join-Path $component 'package.json'), '{"name":"fixture-counter","version":"1.0.0","type":"module","main":"index.jsx"}')
                [IO.File]::WriteAllText((Join-Path $component 'index.jsx'), "import {useState} from 'react';export function ExternalCounter(){const [n,set]=useState(7);return <button onClick={()=>set(n+1)}>External package {n}</button>}")
                Push-Location $component
                try { npm pack --ignore-scripts --pack-destination $project; if ($LASTEXITCODE -ne 0) { throw 'React package creation failed.' } }
                finally { Pop-Location }
                Push-Location $project
                try { npm install ./fixture-counter-1.0.0.tgz --ignore-scripts --no-audit --no-fund; if ($LASTEXITCODE -ne 0) { throw 'Explicit React package restore failed.' } }
                finally { Pop-Location }
                [IO.File]::AppendAllText((Join-Path $project 'content/index.mdx'), "`nimport {ExternalCounter} from 'fixture-counter';`n`n<ExternalCounter />`n")
                dotnet build $project -c Release
                if ($LASTEXITCODE -ne 0) { throw 'MDX template compilation failed.' }
                & $tool restore-mdx (Join-Path $project "bin/Release/$framework/worker")
                if ($LASTEXITCODE -ne 0) { throw 'Explicit worker restore failed.' }
            }
            & $tool build $project -c Release
            if ($LASTEXITCODE -ne 0) { throw "Build $kind for $framework failed." }
            Assert-CandidatePackages $project $required
            $output = Join-Path $project 'dist'
            if (!(Test-Path -LiteralPath (Join-Path $output 'index.html'))) { throw "$kind produced no home page." }
            if ($kind -eq 'mdx') {
                if ([IO.File]::ReadAllText((Join-Path $output 'external-extension.txt')) -ne 'external C# package') { throw 'External C# extension was not loaded.' }
                $body = [IO.File]::ReadAllText((Join-Path $output 'guide/index/index.html'))
                if ($body -notmatch 'External package (<!-- -->)?7') { throw 'External React package was not rendered.' }
                if ($body -cnotmatch '<script type="module" src="/(_mdx/pages/[^"/]+\.js)"' -or
                    !(Test-Path -LiteralPath (Join-Path $output $Matches[1]) -PathType Leaf)) {
                    throw "MDX output for $framework did not reference an emitted page bundle."
                }
            }
            if ($kind -eq 'empty') {
                $html = Get-Content -LiteralPath (Join-Path $output 'index.html') -Raw
                if ($html -notmatch '<main><h1' -or $html -match '&lt;main&gt;') { throw 'Empty template did not render its C# layout.' }
            }
            $snapshot = Get-SiteOutputSnapshot $output -ExpectBuildCache:($kind -ne 'empty')
            if ($isDefault) { $defaultSnapshot = $snapshot }
            elseif ($snapshot -cne $defaultSnapshot) { throw "$kind output differs across target frameworks." }
            Push-Location $project
            try {
                dotnet run -c Release --no-build
                if ($LASTEXITCODE -ne 0) { throw "Direct library execution of $kind failed." }
            }
            finally { Pop-Location }
            $direct = Get-SiteOutputSnapshot $output -ExpectBuildCache:($kind -ne 'empty')
            if ($snapshot -cne $direct) { throw "$kind CLI and direct output differ." }
            if ($kind -eq 'docs') {
                foreach ($id in @('LithoSharp.Generators', 'LithoSharp.Analyzers')) {
                    $reference = $siteXml.SelectSingleNode("/Project/ItemGroup/PackageReference[@Include='$id']")
                    if ($null -eq $reference -or $reference.PrivateAssets -cne 'all') { throw "Docs must privately reference $id." }
                }
                foreach ($folder in @('alpha', 'beta', '_private', 'alpha/_private')) {
                    $null = New-Item -ItemType Directory -Path (Join-Path $project "content/$folder") -Force
                }
                foreach ($folder in @('alpha', 'beta')) {
                    [IO.File]::WriteAllText((Join-Path $project "content/$folder/same.md"), "---`ntitle: $folder nested page`n---`n`n## Shared heading`n`nNested content.`n")
                }
                foreach ($name in @('_hidden.md', '_private/invalid.md', 'alpha/_private/invalid.md')) {
                    [IO.File]::WriteAllText((Join-Path $project "content/$name"), 'This private input deliberately has no front matter.')
                }
                & $tool build $project -c Release
                if ($LASTEXITCODE -ne 0) { throw 'Typed Docs nested input or exclusion parity failed.' }
                foreach ($folder in @('alpha', 'beta')) {
                    $page = Join-Path $output "guide/$folder/same/index.html"
                    if (!(Test-Path -LiteralPath $page) -or [IO.File]::ReadAllText($page) -notmatch 'docs-sidebar') { throw "Typed Docs did not render $folder/same.md." }
                }
                Move-Item -LiteralPath (Join-Path $project 'content/alpha/same.md') -Destination (Join-Path $project 'content/alpha/renamed.md')
                Move-Item -LiteralPath (Join-Path $project 'content/beta/same.md') -Destination (Join-Path $project 'content/beta/_same.md')
                & $tool build $project -c Release
                if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $output 'guide/alpha/renamed/index.html')) -or
                    (Test-Path -LiteralPath (Join-Path $output 'guide/alpha/same/index.html')) -or
                    (Test-Path -LiteralPath (Join-Path $output 'guide/beta/same/index.html'))) { throw 'Typed Docs rename/exclusion did not update compiler and runtime input sets.' }
                $index = Join-Path $project 'content/index.md'
                $original = [IO.File]::ReadAllText($index)
                $published = [IO.File]::ReadAllText((Join-Path $output 'guide/index/index.html'))
                try {
                    [IO.File]::AppendAllText($index, "`n[Broken anchor](#missing-template-anchor)`n")
                    $failure = (& $tool build $project -c Release --format json 2>&1 | Out-String)
                    if ($LASTEXITCODE -eq 0 -or $failure -notmatch 'LSQ002') { throw 'Typed Docs CLI did not preserve the quality diagnostic and failure exit.' }
                    Push-Location $project
                    try { $failure = (dotnet run -c Release --no-build 2>&1 | Out-String); $directExit = $LASTEXITCODE }
                    finally { Pop-Location }
                    if ($directExit -eq 0 -or $failure -notmatch 'LSQ002') { throw 'Typed Docs Program did not preserve the quality diagnostic and failure exit.' }
                    if ([IO.File]::ReadAllText((Join-Path $output 'guide/index/index.html')) -cne $published) { throw 'Failed typed Docs quality validation modified published output.' }
                }
                finally { [IO.File]::WriteAllText($index, $original) }
                & $tool build $project -c Release
                if ($LASTEXITCODE -ne 0) { throw 'Typed Docs did not recover after restoring valid content.' }
            }
            & $tool check $project -c Release --format json
            if ($LASTEXITCODE -ne 0) { throw "Quality check of $kind failed." }
            $serveEvidence = Join-Path $fixture "serve-$caseName"
            & node (Join-Path $repo 'eng/Test-PackageTemplateServe.mjs') $tool $project $CandidateVersion $serveEvidence
            if ($LASTEXITCODE -ne 0) { throw "Package-only serve of $kind for $framework failed." }
        }
    }
    Write-Host "Packaged tool and all four templates passed for net10.0 and net11.0. Fixture: $fixture"
}
finally {
    $env:NUGET_PACKAGES = $oldPackages
    $env:DOTNET_CLI_HOME = $oldHome
    $env:SOURCE_DATE_EPOCH = $oldTimestamp
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = $oldCertificate
    $env:LithoSharpVersion = $oldLithoSharpVersion
}
