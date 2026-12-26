[CmdletBinding()]
param(
    [string] $PackageDirectory,
    [string] $PackageVersion,
    [switch] $UpdateReadmes
)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$matrix = Get-Content -LiteralPath (Join-Path $repo 'eng/version-matrix.json') -Raw | ConvertFrom-Json
if ($matrix.schemaVersion -ne 1) { throw 'Unsupported version matrix schema.' }
$directories = @($repo, "$repo/site", "$repo/extensions/lithosharp-vscode") +
    @(Get-ChildItem "$repo/src", "$repo/samples" -Directory | ForEach-Object FullName)
$rules = [ordered]@{
    '(?:LithoSharp(?:\.[A-Za-z]+)?(?: --version)? |`LithoSharp` |Core/Tool |-LithoSharpVersion |Include="LithoSharp(?:\.[A-Za-z]+)?" Version="|After version |NuGet で )' = $matrix.lithosharpTarget
    '(?:extension |拡張機能 )' = $matrix.vscodeExtensionTarget
    'Syntamark ' = $matrix.syntamarkTarget
}
$stale = foreach ($directory in $directories) {
    foreach ($readme in (Get-ChildItem -LiteralPath $directory -Filter 'README*.md' -File)) {
        $original = [IO.File]::ReadAllText($readme.FullName)
        $text = $original
        foreach ($rule in $rules.GetEnumerator()) {
            $pattern = '(' + $rule.Key + ')\d+\.\d+\.\d+(?:-[\w.-]+)?'
            $text = [regex]::Replace($text, $pattern, ('${1}' + $rule.Value))
        }
        if ($text -ceq $original) { continue }
        if ($UpdateReadmes) { [IO.File]::WriteAllText($readme.FullName, $text) }
        else { $readme.FullName }
    }
}
if ($stale) { throw "Run eng/Test-VersionMatrix.ps1 -UpdateReadmes to synchronize: $($stale -join ', ')" }
if ([string]::IsNullOrWhiteSpace($matrix.coreApiCompatibilityBaseline)) { throw 'Core API compatibility baseline is required.' }
foreach ($workflow in @('build.yml', 'publish-nuget.yml')) {
    $text = Get-Content -LiteralPath (Join-Path $repo ".github/workflows/$workflow") -Raw
    $currentBaseline = [regex]::Matches($text, '(?m)^\s*LITHOSHARP_CURRENT_STABLE_VERSION:\s*''([^''\r\n]+)''\s*$')
    if ($currentBaseline.Count -ne 1 -or $currentBaseline[0].Groups[1].Value -cne $matrix.currentStableConsumerBaseline) {
        throw "Current-stable consumer baseline differs from the matrix: $workflow"
    }
    $previousMajor = [regex]::Matches($text, '(?m)^\s*LITHOSHARP_PREVIOUS_MAJOR_VERSION:\s*''([^''\r\n]+)''\s*$')
    if ($previousMajor.Count -ne 1 -or $previousMajor[0].Groups[1].Value -cne $matrix.previousMajorConsumerBaseline) {
        throw "Previous-major consumer baseline differs from the matrix: $workflow"
    }
    $declarations = [regex]::Matches($text, '(?m)^\s*[''"]?LITHOSHARP_PREVIOUS_STABLE_VERSION[''"]?\s*:')
    $baseline = [regex]::Matches($text, '(?m)^\s*LITHOSHARP_PREVIOUS_STABLE_VERSION:\s*''([^''\r\n]+)''\s*$')
    if ($declarations.Count -ne 1 -or $baseline.Count -ne 1 -or $baseline[0].Groups[1].Value -cne $matrix.coreApiCompatibilityBaseline) {
        throw "Previous-stable consumer baseline differs from the matrix: $workflow"
    }
}
$packages = @(Get-Content -LiteralPath (Join-Path $repo 'eng/release-packages.json') -Raw | ConvertFrom-Json)
$expected = @('LithoSharp', 'LithoSharp.Tool', 'LithoSharp.Mdx', 'LithoSharp.Testing')
if (Compare-Object $expected $packages.id -CaseSensitive) { throw 'The release manifest must contain exactly the four product packages.' }
foreach ($package in $packages) {
    $relative = $package.project
    $project = [xml](Get-Content -LiteralPath (Join-Path $repo $relative) -Raw)
    if ($project.SelectSingleNode('/Project/PropertyGroup/PackageId').InnerText -cne $package.id -or
        $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText -cne $matrix.lithosharpTarget) {
        throw "Package version differs from the development matrix: $relative"
    }
}
$server = [xml](Get-Content -LiteralPath (Join-Path $repo 'src/LithoSharp.LanguageServer/LithoSharp.LanguageServer.csproj') -Raw)
if ($server.SelectSingleNode('/Project/PropertyGroup/Version').InnerText -cne $matrix.languageServerTarget) { throw 'Language server version differs from the matrix.' }
$extension = Get-Content -LiteralPath (Join-Path $repo 'extensions/lithosharp-vscode/package.json') -Raw | ConvertFrom-Json
$lock = Get-Content -LiteralPath (Join-Path $repo 'extensions/lithosharp-vscode/package-lock.json') -Raw | ConvertFrom-Json -AsHashtable
if ($extension.version -cne $matrix.vscodeExtensionTarget -or $lock['version'] -cne $extension.version -or $lock['packages']['']['version'] -cne $extension.version) {
    throw 'Extension package metadata differs from the matrix.'
}
$component = Get-Content -LiteralPath (Join-Path $repo 'eng/markdown/component.json') -Raw | ConvertFrom-Json
$props = [xml](Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw)
if ($component.componentVersion -cne $matrix.syntamarkTarget -or $props.Project.PropertyGroup.SyntamarkComponentVersion -cne $component.componentVersion) {
    throw 'Selected Syntamark package differs from the matrix.'
}
foreach ($relative in @('site/Directory.Build.props', 'site/LithoSharp.Website.csproj')) {
    $xml = [xml](Get-Content -LiteralPath (Join-Path $repo $relative) -Raw)
    $versions = @($xml.SelectNodes('/Project/PropertyGroup/LithoSharpVersion') | ForEach-Object { $_.InnerText } |
        Where-Object { $_ -notmatch '^\$\(' })
    if ($versions.Count -ne 1 -or $versions[0] -cne $matrix.lithosharpTarget) {
        throw "Official site default version differs from the matrix: $relative"
    }
}
if ($PackageDirectory) {
    if (!$PackageVersion) { $PackageVersion = $matrix.lithosharpTarget }
    foreach ($id in @('LithoSharp', 'LithoSharp.Mdx', 'LithoSharp.Testing')) {
        $path = Join-Path $PackageDirectory "$id.$PackageVersion.nupkg"
        $archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $path).Path)
        try {
            foreach ($framework in @('net10.0', 'net11.0')) {
                $entry = "lib/$framework/$id.dll"
                if (!$archive.GetEntry($entry)) { throw "$path is missing $entry." }
            }
        } finally { $archive.Dispose() }
    }
    Write-Host "Verified both library target frameworks in all three $PackageVersion library packages."
}
Write-Host 'Development version matrix passed. This does not establish formal publication.'
