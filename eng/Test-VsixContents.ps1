[CmdletBinding()]
param(
    [string] $ExtensionDirectory,
    [string] $Output,
    [string] $VsceCli,
    [switch] $SkipPack
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression

$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (!$ExtensionDirectory) { $ExtensionDirectory = Join-Path $repo 'extensions/lithosharp-vscode' }
$ExtensionDirectory = [IO.Path]::GetFullPath($ExtensionDirectory)
if (!$Output) { $Output = Join-Path $repo '.tmp/vsix-check' }
$Output = [IO.Path]::GetFullPath($Output)

$package = Get-Content -LiteralPath (Join-Path $ExtensionDirectory 'package.json') -Raw | ConvertFrom-Json
$expectedVersion = [string]$package.version
$expectedPublisher = [string]$package.publisher
if ($expectedPublisher -cne 'htkym') { throw 'Expected Marketplace publisher htkym.' }
if (!$SkipPack) {
    # Resolve through PATH: bare names fail under constrained hosts. Prefer
    # .cmd shims on Windows: .ps1 shims cannot start without a shell.
    function Get-NativeTool([string] $Name) {
        foreach ($candidate in @(Get-Command "$Name.cmd" -ErrorAction SilentlyContinue) + @(Get-Command $Name -ErrorAction SilentlyContinue)) {
            if ($candidate -and $candidate.Source -notlike '*.ps1') {
                return $candidate.Source
            }
        }
        throw "Required tool '$Name' is not on PATH."
    }
    $nodePath = Get-NativeTool 'node'
    foreach ($step in @(
        @{ exe = $nodePath; args = @('node_modules/typescript/bin/tsc', '-p', './') },
        @{ exe = $nodePath; args = @('eng/stage-worker.mjs') }
    )) {
        $info = [Diagnostics.ProcessStartInfo]::new($step.exe)
        $info.WorkingDirectory = $ExtensionDirectory
        foreach ($argument in $step.args) { $info.ArgumentList.Add($argument) }
        $process = [Diagnostics.Process]::Start($info)
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "VSIX preparation failed: $($step.exe) $($step.args -join ' ')." }
        $process.Dispose()
    }
    $vsix = Join-Path $Output "lithosharp-$expectedVersion.vsix"
    $null = New-Item -ItemType Directory -Force -Path $Output
    if (Test-Path -LiteralPath $vsix) { Remove-Item -LiteralPath $vsix -Force }
    if ($VsceCli) {
        $packExe = $nodePath
        $packArguments = @([IO.Path]::GetFullPath($VsceCli))
    } else {
        $npxPath = Get-NativeTool 'npx'
        $packExe = $npxPath
        $packArguments = @('--yes', '@vscode/vsce@4.1.1')
        if ([IO.Path]::GetExtension($npxPath) -eq '.cmd') {
            # Run npm's JavaScript entry directly, avoiding cmd argument parsing.
            $npxCli = Join-Path (Split-Path -Parent $npxPath) 'node_modules/npm/bin/npx-cli.js'
            if (!(Test-Path -LiteralPath $npxCli -PathType Leaf)) { throw "npm CLI is missing beside '$npxPath'; fix PATH or supply -VsceCli." }
            $packExe = $nodePath
            $packArguments = @($npxCli) + $packArguments
        }
    }
    $pack = [Diagnostics.ProcessStartInfo]::new($packExe)
    $pack.WorkingDirectory = $ExtensionDirectory
    if ($IsWindows) {
        # VSCE invokes npm through cmd.exe, which cannot retain an oversized PATH.
        $toolDirectories = @((Split-Path -Parent $nodePath), (Join-Path $env:SystemRoot 'System32'), $env:SystemRoot)
        foreach ($name in @('npm.cmd', 'dotnet', 'git', 'pwsh')) {
            $resolved = Get-Command $name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($resolved) { $toolDirectories += Split-Path -Parent $resolved.Source }
        }
        foreach ($name in @($pack.Environment.Keys)) {
            if ($name.Equals('PATH', [StringComparison]::OrdinalIgnoreCase)) { $null = $pack.Environment.Remove($name) }
        }
        $pack.Environment['PATH'] = ($toolDirectories | Select-Object -Unique) -join [IO.Path]::PathSeparator
    }
    if (!$VsceCli) {
        # npm exec locks its cache while preparing the pinned CLI. Give only
        # this child a fresh cache, away from every packaged/uploaded tree.
        function Get-ResolvedDirectoryPath([string] $DirectoryPath, [int] $LinkDepth = 0) {
            if ($LinkDepth -gt 64) { throw 'Too many directory aliases while locating the isolated npm cache.' }
            $fullPath = [IO.Path]::GetFullPath($DirectoryPath)
            $resolved = [IO.Path]::GetPathRoot($fullPath)
            $relative = [IO.Path]::GetRelativePath($resolved, $fullPath)
            if ($relative -eq '.') { return $resolved }
            $parts = $relative.Split([char[]]@([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar), [StringSplitOptions]::RemoveEmptyEntries)
            foreach ($part in $parts) {
                $directory = [IO.DirectoryInfo]::new((Join-Path $resolved $part))
                if (!$directory.Exists) { throw "npm cache containment directory does not exist: $directory" }
                if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                    $target = $directory.ResolveLinkTarget($true)
                    if (!$target) { throw "Cannot resolve npm cache containment directory: $directory" }
                    $resolved = Get-ResolvedDirectoryPath $target.FullName ($LinkDepth + 1)
                } else { $resolved = $directory.FullName }
            }
            return $resolved
        }
        $npmTemp = Get-ResolvedDirectoryPath ([IO.Path]::GetTempPath())
        $npmCache = Join-Path $npmTemp ('lithosharp-vsce-npm-' + [guid]::NewGuid().ToString('N'))
        # Conservatively reject differently cased aliases even on Unix volumes.
        $comparison = [StringComparison]::OrdinalIgnoreCase
        foreach ($tree in @($repo, $ExtensionDirectory, $Output)) {
            $tree = [IO.Path]::TrimEndingDirectorySeparator((Get-ResolvedDirectoryPath $tree))
            $treePrefix = if ([IO.Path]::EndsInDirectorySeparator($tree)) { $tree } else { $tree + [IO.Path]::DirectorySeparatorChar }
            if ($npmCache.Equals($tree, $comparison) -or $npmCache.StartsWith($treePrefix, $comparison)) {
                throw 'The temporary npm cache must be outside the repository, extension and VSIX output directories.'
            }
        }
        $null = New-Item -ItemType Directory -Path $npmCache
        # Unix environments can contain several differently cased keys.
        foreach ($cacheVariable in @($pack.Environment.Keys)) {
            if ($cacheVariable.Equals('npm_config_cache', [StringComparison]::OrdinalIgnoreCase)) {
                $null = $pack.Environment.Remove($cacheVariable)
            }
        }
        $pack.Environment['npm_config_cache'] = $npmCache
        Write-Host "Retained isolated VSCE npm cache: $npmCache"
    }
    foreach ($argument in ($packArguments + @('package', '--no-dependencies', '--no-update-package-json', '--out', $vsix))) { $pack.ArgumentList.Add($argument) }
    $packing = [Diagnostics.Process]::Start($pack)
    $packing.WaitForExit()
    if ($packing.ExitCode -ne 0) { throw "vsce packaging failed with exit $($packing.ExitCode)." }
    $packing.Dispose()
}
else {
    $packages = @(Get-ChildItem -LiteralPath $Output -Filter '*.vsix' -File)
    if ($packages.Count -ne 1) { throw "Expected exactly one VSIX in $Output with -SkipPack; found $($packages.Count)." }
    $vsix = $packages[0].FullName
}

& (Join-Path $PSScriptRoot 'Test-DependencyZero.ps1') -Paths $vsix -Output (Join-Path $Output 'dependency-zero.json')

$archive = [System.IO.Compression.ZipFile]::OpenRead($vsix)
try {
    $entries = @($archive.Entries | ForEach-Object FullName | Sort-Object)
}
finally { $archive.Dispose() }

function Fail([string] $Message) { throw "VSIX content check failed: $Message" }

# Version alignment: the file name and manifest must carry package.json's version.
if ([IO.Path]::GetFileNameWithoutExtension($vsix) -notmatch [regex]::Escape($expectedVersion)) {
    Fail "VSIX file name does not carry version $expectedVersion."
}

$forbidden = @(
    '(^|/)node_modules(/|$)', '(^|/)\.git(/|$)', '(^|/)\.vscode-test(/|$)',
    '(^|/)\.local(/|$)', '(^|/)tests?(/|$)', '(^|/)eng(/|$)',
    '\.env$', '\.pem$', '\.pfx$', '\.key$', '(^|/)credentials', '(^|/)secrets',
    '(^|/)language-server/', '\.(dll|so(?:\.[0-9]+)*|dylib|exe)$', '\.node$', '(^|/)\.vs($|/)',
    '(^|/)(bin|obj|\.cache|cache|\.tmp|\.artifacts|\.aws|\.agents|\.codex)(/|$)',
    '(^|/)\.language-server-(stage|backup)-', '\.(pdb|log|binlog|trx)$',
    '(^|/)\.(npmrc|netrc|env)(\..*)?$', '(^|/)id_(rsa|ed25519)(\.pub)?$'
)
foreach ($pattern in $forbidden) {
    $hit = @($entries | Where-Object { $_ -match $pattern })
    if ($hit.Count -gt 0) { Fail "forbidden entry '$($hit[0])' matches '$pattern'." }
}

# Required runtime: compiled shell, manifest, docs and the worker source that
# the restore command installs from (lockfile included, node_modules excluded).
foreach ($required in @(
    'extension/package.json', 'extension/out/src/extension.js', 'extension/LICENSE.txt',
    'extension/out/src/languageServer.js', 'extension/out/src/lspClient.js',
    'extension/resources/worker/worker.mjs', 'extension/resources/worker/compiler.mjs',
    'extension/resources/worker/guide.mjs', 'extension/resources/worker/render.mjs',
    'extension/resources/worker/public-markdown.mjs',
    'extension/resources/worker/package.json', 'extension/resources/worker/package-lock.json',
    'extension/resources/worker/worker.json', 'extension/resources/worker/runtime/components.mjs'
)) {
    if ($entries -notcontains $required) { Fail "missing required entry '$required'." }
}

# Reject traversal/ambiguous archive entries before extracting executable payload.
foreach ($entryName in $entries) {
    if ($entryName -match '[:\\]' -or $entryName.StartsWith('/') -or '..' -in $entryName.Split('/')) {
        Fail "unsafe archive path '$entryName'."
    }
}
if (@($entries | Group-Object | Where-Object Count -gt 1).Count -ne 0) { Fail 'archive contains duplicate paths.' }

$expectedPayload = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$payloadRoots = [ordered]@{
    'extension/out/src/' = (Join-Path $ExtensionDirectory 'out/src')
    'extension/resources/worker/' = (Join-Path $ExtensionDirectory 'resources/worker')
}
foreach ($root in $payloadRoots.GetEnumerator()) {
    foreach ($source in Get-ChildItem -LiteralPath $root.Value -Recurse -File) {
        if ($source.Extension -in @('.pdb', '.xml')) { continue }
        $relative = [IO.Path]::GetRelativePath($root.Value, $source.FullName).Replace('\', '/')
        $expectedPayload.Add($root.Key + $relative, $source.FullName)
    }
}
$expectedPayload.Add('extension/LICENSE.txt', (Join-Path $ExtensionDirectory 'LICENSE'))
$zip = [System.IO.Compression.ZipFile]::OpenRead($vsix)
try {
    foreach ($entry in $zip.Entries) {
        $isWorker = $entry.FullName.StartsWith('extension/resources/worker/', [StringComparison]::Ordinal)
        $isClient = $entry.FullName.StartsWith('extension/out/src/', [StringComparison]::Ordinal)
        if (!$isClient -and !$isWorker -and $entry.FullName -cne 'extension/LICENSE.txt') { continue }
        if (!$expectedPayload.ContainsKey($entry.FullName)) { Fail "unexpected extension payload '$($entry.FullName)'." }
        $stream = $entry.Open()
        try { $actualHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        $expectedHash = (Get-FileHash -LiteralPath $expectedPayload[$entry.FullName] -Algorithm SHA256).Hash
        if ($actualHash -cne $expectedHash) { Fail "packaged payload '$($entry.FullName)' differs from current staging." }
    }
}
finally { $zip.Dispose() }
foreach ($entryName in $expectedPayload.Keys) {
    if ($entries -notcontains $entryName) { Fail "missing staged payload '$entryName'." }
}

# The validated artifact already carries the final Marketplace identity.
$zip = [System.IO.Compression.ZipFile]::OpenRead($vsix)
try {
    $entry = $zip.Entries | Where-Object { $_.FullName -eq 'extension/package.json' } | Select-Object -First 1
    $reader = [System.IO.StreamReader]::new($entry.Open())
    try { $packaged = $reader.ReadToEnd() | ConvertFrom-Json }
    finally { $reader.Dispose() }
}
finally { $zip.Dispose() }
if ([string]$packaged.version -cne $expectedVersion) { Fail "packaged version '$($packaged.version)' mismatches '$expectedVersion'." }
if ([string]$packaged.publisher -cne $expectedPublisher) { Fail 'packaged publisher differs from the source manifest.' }
if ($packaged.main -cne './out/src/extension.js') { Fail "packaged main '$($packaged.main)' is not the compiled entry point." }

$report = [ordered]@{
    schemaVersion = '1.0'
    vsix = [IO.Path]::GetFileName($vsix)
    version = $expectedVersion
    publisher = $expectedPublisher
    entryCount = $entries.Count
    bytes = (Get-Item -LiteralPath $vsix).Length
    sha256 = (Get-FileHash -LiteralPath $vsix -Algorithm SHA256).Hash.ToLowerInvariant()
    languageServerCommand = "lithosharp lsp"
    entries = @($entries)
}
$reportPath = Join-Path $Output 'vsix-contents.json'
[IO.File]::WriteAllText($reportPath, (($report | ConvertTo-Json -Depth 6)))
Write-Host ("VSIX contents passed: {0} entries, {1} bytes, sha256={2}." -f $entries.Count, $report.bytes, $report.sha256)
