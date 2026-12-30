[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $PackageDirectory,
    [ValidateSet('LithoSharp', 'LithoSharp.Tool', 'LithoSharp.Testing', 'LithoSharp.Mdx', 'Syntamark')]
    [string] $PackageId = 'LithoSharp',
    [string] $ExpectedVersion
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$markdownComponent = Get-Content -LiteralPath (Join-Path $repo 'eng/markdown/component.json') -Raw | ConvertFrom-Json
$isMarkdownComponent = $PackageId -eq 'Syntamark'

$matchingPackages = @(Get-ChildItem -LiteralPath $PackageDirectory -Filter '*.nupkg' |
    Where-Object { $_.Name -match ('^' + [regex]::Escape($PackageId) + '\.\d') -and $_.Name -notlike '*.symbols.nupkg' -and
        (!$ExpectedVersion -or $_.Name -ceq "$PackageId.$ExpectedVersion.nupkg") })
if ($matchingPackages.Count -ne 1) { throw "Expected exactly one $PackageId package in $PackageDirectory." }
$package = $matchingPackages[0]
$symbols = $null
if ($PackageId -eq 'LithoSharp') {
    $symbolName = [IO.Path]::GetFileNameWithoutExtension($package.Name) + '.snupkg'
    $matchingSymbols = @(Get-ChildItem -LiteralPath $PackageDirectory -Filter '*.snupkg' -File |
        Where-Object { $_.Name -match '^LithoSharp\.\d' })
    if ($matchingSymbols.Count -ne 1 -or $matchingSymbols[0].Name -cne $symbolName) {
        throw "Expected exactly the matching Core symbols package: $symbolName."
    }
    $symbols = $matchingSymbols[0]
}

function Get-ZipEntries([string] $path) {
    $archive = [System.IO.Compression.ZipFile]::OpenRead($path)
    try {
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $files = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $directories = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName
            $canonical = if ($name.EndsWith('/')) { $name.Substring(0, $name.Length - 1) } else { $name }
            $segments = $canonical.Split('/')
            if ([string]::IsNullOrWhiteSpace($canonical) -or $name -match '[:\\\p{Cc}<>"|?*]' -or
                $name.StartsWith('/') -or @($segments | Where-Object {
                    $_ -in @('', '.', '..') -or $_ -match '[. ]$' -or
                    $_ -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)'
                }).Count -gt 0) {
                throw "Unsafe archive path '$name' in $path."
            }
            $canonical = $canonical.Normalize([Text.NormalizationForm]::FormC)
            if (!$names.Add($canonical)) {
                throw "Duplicate archive path '$name' in $path."
            }
            $segments = $canonical.Split('/')
            for ($index = 1; $index -lt $segments.Length; $index++) {
                $parent = $segments[0..($index - 1)] -join '/'
                if ($files.Contains($parent)) { throw "Conflicting archive path '$name' in $path." }
                $null = $directories.Add($parent)
            }
            if ($name.EndsWith('/')) {
                if ($files.Contains($canonical)) { throw "Conflicting archive path '$name' in $path." }
                $null = $directories.Add($canonical)
            }
            else {
                if ($directories.Contains($canonical)) { throw "Conflicting archive path '$name' in $path." }
                $null = $files.Add($canonical)
            }
            if ($name -match '(^|/)(\.local|\.git|\.tmp|\.artifacts|\.agents|\.codex|\.aws|\.vs|\.vscode-test|benchmarks|tests?|TestResults|node_modules|obj|\.cache|cache)(/|$)' -or
                $name -match '(^|/)(\.(env|npmrc|netrc)(\.[^/]*)?|id_(rsa|ed25519)(\.pub)?|credentials(?:\.[^/]*)?|secrets?(?:\.[^/]*)?)(/|$)' -or
                $name -match '\.(pem|pfx|p12|key|log|binlog|trx)$') {
                throw "Package contains private, restored, development-only or credential entry '$name' in $path."
            }
        }
        return @($archive.Entries | ForEach-Object FullName)
    }
    finally {
        $archive.Dispose()
    }
}

function Read-Nuspec([string] $Path, [string] $Id) {
    $archive = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $entries = @($archive.Entries | Where-Object { $_.FullName -like '*.nuspec' })
        if ($entries.Count -ne 1 -or $entries[0].FullName -cne "$Id.nuspec") {
            throw "Expected exactly one root nuspec named $Id.nuspec in $Path."
        }
        $reader = [IO.StreamReader]::new($entries[0].Open())
        try { return [xml]$reader.ReadToEnd() }
        finally { $reader.Dispose() }
    }
    finally { $archive.Dispose() }
}

function Assert-EntryHash([IO.Compression.ZipArchive] $Archive, [string] $Path, [string] $ExpectedHash) {
    $entry = $Archive.GetEntry($Path)
    if ($null -eq $entry) { throw "Package is missing $Path." }
    $stream = $entry.Open()
    try { $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
    finally { $stream.Dispose() }
    if ($actual -ne $ExpectedHash) { throw "Package file differs from upstream source: $Path" }
}

$packageEntries = Get-ZipEntries $package.FullName
$symbolsEntries = if ($symbols) { Get-ZipEntries $symbols.FullName } else { @() }
& (Join-Path $PSScriptRoot 'Test-DependencyZero.ps1') -Paths $package.FullName
$requiredMetadata = if ($isMarkdownComponent) { @('README.md', 'LICENSE', 'icon.png', '.signature.p7s') } else { @('README.md', 'icon.png') }
foreach ($required in $requiredMetadata) {
    if ($packageEntries -notcontains $required) { throw "Package is missing required entry: $required" }
}
$frameworks = @('net10.0', 'net11.0')
if ($PackageId -in @('LithoSharp', 'LithoSharp.Tool')) {
    $isTool = $PackageId -eq 'LithoSharp.Tool'
    $bundledFrameworks = if ($isTool) { $frameworks } else { 'netstandard2.0' }
    $notices = @('Syntamark.LICENSE.txt', 'Unicode.LICENSE.txt', 'WHATWG.LICENSE.txt', 'AngleSharp.LICENSE.txt', 'THIRD-PARTY-NOTICES.md')
    $archive = [IO.Compression.ZipFile]::OpenRead($package.FullName)
    try {
        foreach ($tfm in $bundledFrameworks) {
            $prefix = if ($isTool) { "tools/$tfm/any/" } else { '' }
            $assembly = if ($isTool) { $prefix + 'Syntamark.dll' } else { 'analyzers/dotnet/cs/Syntamark.dll' }
            Assert-EntryHash $archive $assembly $markdownComponent.assemblySha256.$tfm
            if ($isTool) {
                foreach ($name in @('LithoSharp.Tool', 'compiler/LithoSharp.Compiler', 'cards/LithoSharp.Cards')) {
                    $path = "$prefix$name.runtimeconfig.json"
                    $entry = $archive.GetEntry($path)
                    if (!$entry) { throw "Tool package is missing $path." }
                    $reader = [IO.StreamReader]::new($entry.Open())
                    try { $runtime = $reader.ReadToEnd() | ConvertFrom-Json }
                    finally { $reader.Dispose() }
                    if ($runtime.runtimeOptions.tfm -cne $tfm) { throw "Expected $path to target $tfm." }
                }
            }
            foreach ($name in $notices) {
                $source = if ($name -eq 'THIRD-PARTY-NOTICES.md') { Join-Path $repo $name } else { Join-Path $repo "licenses/$name" }
                Assert-EntryHash $archive ($prefix + 'licenses/' + $name) (Get-FileHash -LiteralPath $source).Hash
            }
        }
    } finally { $archive.Dispose() }
}
$nuspec = Read-Nuspec $package.FullName $PackageId
$metadata = $nuspec.package.metadata
if ($metadata.id -cne $PackageId -or ($ExpectedVersion -and $metadata.version -cne $ExpectedVersion)) {
    throw "Unexpected package identity: $($metadata.id) $($metadata.version)."
}
if ($package.Name -cne "$PackageId.$($metadata.version).nupkg") {
    throw 'Package filename does not match its nuspec identity.'
}
if ($symbols) {
    $symbolsMetadata = (Read-Nuspec $symbols.FullName $PackageId).package.metadata
    if ($symbolsMetadata.id -cne $metadata.id -or $symbolsMetadata.version -cne $metadata.version -or
        $symbolsMetadata.repository.type -cne $metadata.repository.type -or
        $symbolsMetadata.repository.url -cne $metadata.repository.url -or
        $symbolsMetadata.repository.commit -cne $metadata.repository.commit) {
        throw 'Core symbols nuspec identity or repository provenance differs from its package.'
    }
    & (Join-Path $PSScriptRoot 'Test-DependencyZero.ps1') -Paths $symbols.FullName
}
$validLicense = if ($isMarkdownComponent) {
    $metadata.license.type -eq 'file' -and $metadata.license.'#text' -eq 'LICENSE' -and
        $metadata.version -ceq $markdownComponent.componentVersion
} else { $metadata.license.type -eq 'expression' -and $metadata.license.'#text' -eq 'MIT' -and $metadata.icon -eq 'icon.png' }
$validRepository = if ($isMarkdownComponent) {
    $metadata.repository.type -ceq 'git' -and
        $metadata.repository.url -ceq 'https://github.com/Htkym/syntamark' -and
        $metadata.repository.url -ceq $markdownComponent.sourceRepository -and
        $metadata.repository.commit -ceq $markdownComponent.sourceCommit
} else { $metadata.repository.type -eq 'git' -and $metadata.repository.url -eq 'https://github.com/Htkym/lithosharp' }
if (!$validLicense -or $metadata.readme -ne 'README.md' -or !$validRepository) {
    throw 'Package license, icon, README or repository metadata is incorrect.'
}
$nuspecDependencies = @()
if ($null -ne $metadata.PSObject.Properties['dependencies']) {
    $nuspecDependencies = @($metadata.SelectNodes('./*[local-name()="dependencies"]//*[local-name()="dependency"]'))
}
if ($nuspecDependencies.Count -gt 0 -and $nuspecDependencies.id -contains 'Markdig') {
    throw 'Package metadata must not reference Markdig.'
}
if ($isMarkdownComponent) {
    & node (Join-Path $repo 'eng/markdown/Verify-FixedPackage.mjs') verify-fixed-package $package.FullName
    if ($LASTEXITCODE -ne 0) { throw 'Pinned Syntamark package verification failed.' }
    if ($nuspecDependencies.Count -ne 0) { throw 'Syntamark must have no package dependencies.' }
    Write-Host "Validated fixed Markdown component: $($package.Name)"
    return
}
foreach ($dependency in $nuspecDependencies) {
    if ($dependency.id -eq 'Syntamark') {
        if ($dependency.version -cne "[$($markdownComponent.componentVersion)]") { throw "The Syntamark dependency must use the exact pinned version: $($dependency.version)." }
        continue
    }
    if ($dependency.id -like 'LithoSharp*' -and $dependency.version -notin @($metadata.version, "[$($metadata.version), )")) {
        throw "Package dependency version is not aligned: $($dependency.id) $($dependency.version)."
    }
}
$workerFiles = @('worker.mjs', 'render.mjs', 'guide.mjs', 'compiler.mjs', 'public-markdown.mjs', 'package.json',
    'package-lock.json', 'runtime/components.mjs', 'runtime/context.mjs', 'runtime/islands.mjs',
    'runtime/island-browser.mjs', 'runtime/browser.mjs', 'runtime/live-code.mjs', 'runtime/style.css')
if ($PackageId -eq 'LithoSharp.Tool') {
    if ($metadata.packageTypes.packageType.name -cne 'DotnetTool' -or $nuspecDependencies.Count) {
        throw 'Expected a self-contained DotnetTool package with no external package dependencies.'
    }
    foreach ($tfm in $frameworks) {
        $prefix = "tools/$tfm/any/"
        $files = @('DotnetToolSettings.xml', 'LithoSharp.Tool.dll', 'LithoSharp.Tool.deps.json', 'LithoSharp.Tool.runtimeconfig.json',
            'LithoSharp.dll', 'LithoSharp.Mdx.dll', 'Syntamark.dll', 'AngleSharp.dll',
            'licenses/Syntamark.LICENSE.txt', 'licenses/AngleSharp.LICENSE.txt', 'licenses/THIRD-PARTY-NOTICES.md',
            'licenses/Roslyn.LICENSE.txt', 'licenses/Roslyn.ThirdPartyNotices.rtf',
            'compiler/LithoSharp.Compiler.dll', 'compiler/LithoSharp.Compiler.runtimeconfig.json', 'compiler/LithoSharp.Compiler.deps.json',
            'compiler/Microsoft.CodeAnalysis.dll', 'compiler/Microsoft.CodeAnalysis.CSharp.dll',
            'cards/LithoSharp.Cards.dll', 'cards/LithoSharp.Cards.runtimeconfig.json', 'cards/LithoSharp.Cards.deps.json',
            'cards/SharpAstro.Raster.dll', 'cards/ImgSmush.dll', 'cards/SharpAstro.Fonts.LICENSE.txt',
            'cards/SharpAstro.Codecs.UNLICENSE.txt', 'cards/ImgSmush.LICENSE.txt')
        foreach ($file in $files + @($workerFiles | ForEach-Object { "worker/$_" })) {
            if ($packageEntries -cnotcontains "$prefix$file") { throw "Tool package is missing $prefix$file." }
        }
    }
    if ($packageEntries -match '/any/(LithoSharp\.(Compiler|Cards)\.|managed/|(?:cards|compiler)/(?:cards|compiler|worker)/)') {
        throw 'The tool package must isolate each companion and must not contain nested tools.'
    }
    Write-Host "Validated CLI, MDX worker and companions: $($package.Name)"
    return
}

$expectedDlls = @()
foreach ($tfm in $frameworks) {
    $library = "lib/$tfm/$PackageId"
    $expectedDlls += "$library.dll"
    foreach ($file in @("$library.dll", "$library.xml")) {
        if ($packageEntries -cnotcontains $file) { throw "Library package is missing $file." }
    }
    if ($PackageId -eq 'LithoSharp' -and $symbolsEntries -cnotcontains "$library.pdb") {
        throw "Core symbols are missing $library.pdb."
    }
}
if ($PackageId -eq 'LithoSharp') {
    foreach ($required in @('buildTransitive/LithoSharp.props', 'static-value-contract.json',
        'analyzers/dotnet/cs/LithoSharp.Analyzers.xml', 'analyzers/dotnet/cs/LithoSharp.Generators.xml')) {
        if ($packageEntries -cnotcontains $required) { throw "Core package is missing $required." }
    }
    $expectedDlls += 'analyzers/dotnet/cs/Syntamark.dll'
    $expectedDlls += @('Analyzers', 'Generators', 'CodeFixes') | ForEach-Object { "analyzers/dotnet/cs/LithoSharp.$_.dll" }
    foreach ($framework in $frameworks) {
        $dependencies = @($nuspecDependencies | Where-Object { $_.ParentNode.targetFramework -ceq $framework })
        if ($dependencies.Count -ne 2 -or $dependencies.id -cnotcontains 'Syntamark' -or
            @($dependencies | Where-Object { $_.id -ceq 'AngleSharp' -and $_.version -ceq '[1.11.2]' }).Count -ne 1) {
            throw "Core must reference the pinned Syntamark and AngleSharp runtimes on $framework."
        }
    }
}
elseif ($PackageId -eq 'LithoSharp.Mdx') {
    foreach ($file in $workerFiles) {
        if ($packageEntries -cnotcontains "contentFiles/any/any/worker/$file") { throw "MDX package is missing worker/$file." }
    }
}
$actualDlls = @($packageEntries | Where-Object { $_ -like '*.dll' })
if (Compare-Object $expectedDlls $actualDlls -CaseSensitive) {
    throw "Unexpected library or analyzer assembly layout for $PackageId. Found: $($actualDlls -join ', ')."
}
Write-Host "Validated package contents: $($package.Name)"
