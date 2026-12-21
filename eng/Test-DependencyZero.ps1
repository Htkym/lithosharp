<#
.SYNOPSIS
Checks external HTML parser isolation and rejects removed YAML and image dependencies.
.EXAMPLE
./eng/Test-DependencyZero.ps1 -RepositoryGraph -Paths artifacts/packages, extensions/lithosharp-vscode/resources/language-server -Output .tmp/dependency-zero.json
#>
[CmdletBinding()]
param(
    [string[]] $Paths = @(),
    [switch] $RepositoryGraph,
    [string] $Output
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.Reflection.Metadata
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$selected = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$files = [Collections.Generic.List[object]]::new()
$inspections = [Collections.Generic.List[object]]::new()
$findings = [Collections.Generic.List[object]]::new()

function Test-CompilerPayload([string] $Path) {
    return $Path -match '(?:^|[!\\/])(?:analyzers|LithoSharp\.(?:Analyzers|Generators|CodeFixes))(?:[!\\/]|\.dll$|\.csproj$|$)'
}
function Forbidden([string] $Name, [string] $Path) {
    if ($Name -eq 'AngleSharp') { return Test-CompilerPayload $Path }
    return $Name -match '^(AngleSharp\..+|(?:YamlDotNet|SkiaSharp)(?:\..+)?)$'
}
function ForbiddenFile([string] $Path) {
    $leaf = [IO.Path]::GetFileName($Path.Split('!')[-1])
    if ($leaf -in 'AngleSharp.dll', 'AngleSharp.LICENSE.txt') { return Test-CompilerPayload $Path }
    return $leaf -match '^(?:(?:AngleSharp|YamlDotNet)(?:\..+)?\.(?:dll|LICENSE\.txt)|(?:lib)?SkiaSharp(?:\..+)?\.(?:dll|so(?:\.[0-9]+)*|dylib|txt))$'
}
function FileFinding([string] $Path, [string] $Name) {
    $reason = if ($Name -match '^AngleSharp(?:\.|$)') { 'bundled-angle-sharp-file' } else { 'bundled-removed-dependency' }
    Finding $Path $reason $Name
}
function Finding([string] $Path, [string] $Reason, [string] $Identity) {
    $findings.Add([ordered]@{ path = $Path; reason = $Reason; identity = $Identity })
}
function Supported([string] $Path) {
    return $Path -match '\.(csproj|props|targets|dll|nupkg|snupkg|vsix)$' -or
        (ForbiddenFile $Path) -or
        [IO.Path]::GetFileName($Path) -in @('packages.lock.json', 'project.assets.json') -or $Path.EndsWith('.deps.json', [StringComparison]::OrdinalIgnoreCase)
}
function Select-Tree([string] $Root, [bool] $GraphOnly) {
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($Root)
    while ($pending.Count -gt 0) {
        $directory = $pending.Pop()
        foreach ($item in Get-ChildItem -LiteralPath $directory -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Shipping input must not traverse a link: $($item.FullName)" }
            if ($item.PSIsContainer) {
                if ($GraphOnly -and $item.Name -in @('bin', 'obj', 'node_modules', '.git')) { continue }
                $pending.Push($item.FullName)
            } elseif ($GraphOnly) {
                if ($item.Extension -in @('.csproj', '.props', '.targets') -or $item.Name -eq 'packages.lock.json') {
                    $null = $selected.Add($item.FullName)
                    if ($item.Extension -eq '.csproj') {
                        $assets = Join-Path $directory 'obj/project.assets.json'
                        if (Test-Path -LiteralPath $assets -PathType Leaf) { $null = $selected.Add($assets) }
                    }
                }
            } elseif (Supported $item.FullName) { $null = $selected.Add($item.FullName) }
        }
    }
}
function Inspect-Xml([string] $Text, [string] $Path, [bool] $Nuspec) {
    [xml] $xml = $Text
    $core = if ($Nuspec) {
        $xml.SelectSingleNode('/*[local-name()="package"]/*[local-name()="metadata"]/*[local-name()="id"]')?.InnerText -eq 'LithoSharp'
    } else { !$Path.Contains('!') -and [IO.Path]::GetFileName($Path) -eq 'LithoSharp.csproj' }
    foreach ($element in $xml.SelectNodes('//*')) {
        if ($Nuspec -and $element.LocalName -eq 'dependency') {
            $identity = $element.GetAttribute('id')
            if ((Forbidden $identity $Path) -or ($identity -eq 'AngleSharp' -and !$core)) { Finding $Path 'nuspec-dependency' $identity }
        } elseif (!$Nuspec -and $element.LocalName -in @('PackageReference', 'PackageVersion', 'Reference')) {
            foreach ($attribute in @('Include', 'Update')) {
                foreach ($identity in $element.GetAttribute($attribute).Split(';')) {
                    $name = ($identity.Split(',')[0]).Trim()
                    if ((Forbidden $name $Path) -or ($name -eq 'AngleSharp' -and !$core)) { Finding $Path 'project-reference' $name }
                }
            }
        }
    }
}
function Inspect-JsonNode($Node, [string] $Path) {
    if ($Node -is [Collections.IDictionary]) {
        foreach ($key in $Node.Keys) {
            $identity = ([string]$key).Split('/')[0]
            if (Forbidden $identity $Path) { Finding $Path 'dependency-graph' ([string]$key) }
            Inspect-JsonNode $Node[$key] $Path
        }
    } elseif ($Node -is [Collections.IEnumerable] -and $Node -isnot [string]) {
        foreach ($value in $Node) { Inspect-JsonNode $value $Path }
    }
}
function Inspect-Assembly([IO.Stream] $Stream, [string] $Path) {
    $reader = [Reflection.PortableExecutable.PEReader]::new($Stream, [Reflection.PortableExecutable.PEStreamOptions]::LeaveOpen)
    try {
        if ($Path -match '!tools/[^/]+/any/(?:compiler/)?Microsoft\.CodeAnalysis(?:\.CSharp)?\.dll$') {
            $headers = $reader.PEHeaders
            if (!$reader.HasMetadata -or $headers.CoffHeader.Machine -ne 'I386' -or
                !$headers.CorHeader.Flags.HasFlag([Reflection.PortableExecutable.CorFlags]::ILOnly) -or
                $headers.CorHeader.Flags.HasFlag([Reflection.PortableExecutable.CorFlags]::Requires32Bit)) {
                Finding $Path 'nonportable-roslyn' $headers.CoffHeader.Machine
            }
        }
        if (!$reader.HasMetadata) { return @{ kind = 'native'; assemblyDefinition = $null; assemblyReferences = @() } }
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($reader)
        $definitionName = $null
        $references = [Collections.Generic.List[string]]::new()
        if ($metadata.IsAssembly) {
            $definition = $metadata.GetAssemblyDefinition()
            $name = $metadata.GetString($definition.Name)
            $definitionName = $name
            if ((Forbidden $name $Path) -or ($name -eq 'AngleSharp' -and [IO.Path]::GetFileName($Path.Split('!')[-1]) -ne 'AngleSharp.dll')) {
                Finding $Path 'assembly-definition' $name
            }
        }
        foreach ($handle in $metadata.AssemblyReferences) {
            $reference = $metadata.GetAssemblyReference($handle)
            $name = $metadata.GetString($reference.Name)
            $references.Add($name)
            if ((Forbidden $name $Path) -or ($name -eq 'AngleSharp' -and $definitionName -ne 'LithoSharp')) {
                Finding $Path 'assembly-reference' $name
            }
        }
        return @{ kind = 'managed'; assemblyDefinition = $definitionName; assemblyReferences = @($references) }
    } finally { $reader.Dispose() }
}
function Inspect-Archive([string] $Path, [string] $Sha256) {
    $archive = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName
            $entryPath = "$Path!$name"
            if (ForbiddenFile $entryPath) {
                if ($name -ceq 'licenses/YamlDotNet.LICENSE.txt' -and
                    $Sha256 -ceq (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'markdown/component.json') -Raw | ConvertFrom-Json).sha256) { continue }
                FileFinding $entryPath ([IO.Path]::GetFileName($name))
            }
            $projectXml = $name -match '\.(csproj|props|targets)$'
            $graphJson = [IO.Path]::GetFileName($name) -in @('packages.lock.json', 'project.assets.json') -or $name.EndsWith('.deps.json', [StringComparison]::OrdinalIgnoreCase)
            if ($name -notmatch '\.(dll|nuspec)$' -and !$projectXml -and !$graphJson) { continue }
            $source = $entry.Open()
            $memory = [IO.MemoryStream]::new()
            try {
                $source.CopyTo($memory)
                $memory.Position = 0
                $sha = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($memory)).ToLowerInvariant()
                $memory.Position = 0
                $kind = 'dependency-manifest'
                $assembly = $null
                if ($name -match '\.dll$') { $assembly = Inspect-Assembly $memory $entryPath; $kind = $assembly.kind }
                else {
                    $textReader = [IO.StreamReader]::new($memory, [Text.Encoding]::UTF8, $true, 1024, $true)
                    try { $text = $textReader.ReadToEnd() } finally { $textReader.Dispose() }
                    if ($name -match '\.nuspec$' -or $projectXml) { Inspect-Xml $text $entryPath (!$projectXml) }
                    else { Inspect-JsonNode (ConvertFrom-Json -InputObject $text -AsHashtable) $entryPath }
                }
                $inspection = [ordered]@{ path = $entryPath; bytes = $entry.Length; sha256 = $sha; kind = $kind }
                if ($assembly) { $inspection.assemblyDefinition = $assembly.assemblyDefinition; $inspection.assemblyReferences = $assembly.assemblyReferences }
                $inspections.Add($inspection)
            } finally { $source.Dispose(); $memory.Dispose() }
        }
    } finally { $archive.Dispose() }
}

try {
    foreach ($inputPath in $Paths) {
        $item = Get-Item -LiteralPath $inputPath -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Shipping input is a link: $inputPath" }
        if ($item.PSIsContainer) { Select-Tree $item.FullName $false }
        elseif (Supported $item.FullName) { $null = $selected.Add($item.FullName) }
        else { throw "Unsupported shipping input: $inputPath" }
    }
    if ($RepositoryGraph) {
        foreach ($root in @('src', 'samples', 'templates', 'tests', 'benchmarks')) {
            $directory = Join-Path $repo $root
            if (Test-Path -LiteralPath $directory -PathType Container) { Select-Tree $directory $true }
        }
        foreach ($name in @('Directory.Build.props', 'Directory.Packages.props')) {
            $path = Join-Path $repo $name
            if (Test-Path -LiteralPath $path -PathType Leaf) { $null = $selected.Add($path) }
        }
    }
    if ($selected.Count -eq 0) { throw 'No shipping inputs selected.' }
    foreach ($path in @($selected | Sort-Object)) {
        $item = Get-Item -LiteralPath $path
        $sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        $files.Add([ordered]@{ path = $path; bytes = $item.Length; sha256 = $sha256 })
        try {
            if (ForbiddenFile $path) {
                FileFinding $path ([IO.Path]::GetFileName($path))
            }
            if ($path -match '\.txt$' -or $path -match '\.(so(?:\.[0-9]+)*|dylib)$') {
                continue
            } elseif ($path -match '\.(nupkg|snupkg|vsix)$') { Inspect-Archive $path $sha256 }
            elseif ($path -match '\.dll$') {
                if (Forbidden ([IO.Path]::GetFileNameWithoutExtension($path)) $path) { FileFinding $path ([IO.Path]::GetFileName($path)) }
                $stream = [IO.File]::OpenRead($path)
                try { $assembly = Inspect-Assembly $stream $path } finally { $stream.Dispose() }
                $inspections.Add([ordered]@{ path = $path; kind = $assembly.kind; assemblyDefinition = $assembly.assemblyDefinition; assemblyReferences = $assembly.assemblyReferences })
            } elseif ($path -match '\.(csproj|props|targets)$') { Inspect-Xml (Get-Content -LiteralPath $path -Raw) $path $false }
            else { Inspect-JsonNode (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable) $path }
        } catch { Finding $path 'unreadable-shipping-input' $_.Exception.Message }
    }
} catch { Finding '' 'invalid-input-selection' $_.Exception.Message }

$report = [ordered]@{ schemaVersion = '1.0'; passed = $findings.Count -eq 0; fileCount = $files.Count;
    inspectedPayloadCount = $inspections.Count; files = @($files); inspections = @($inspections); findings = @($findings);
    scope = 'Explicit shipping inputs and optional active project graph; historical oracle/docs are not selected.' }
if ($Output) {
    $outputPath = [IO.Path]::GetFullPath($Output)
    $null = New-Item -ItemType Directory -Force -Path ([IO.Path]::GetDirectoryName($outputPath))
    [IO.File]::WriteAllText($outputPath, ($report | ConvertTo-Json -Depth 9))
}
foreach ($finding in $findings) { Write-Host "$($finding.reason): $($finding.identity) [$($finding.path)]" }
Write-Host "Dependency zero: passed=$($report.passed) files=$($files.Count) payloads=$($inspections.Count) findings=$($findings.Count)"
if (!$report.passed) { throw "Dependency zero failed: $($findings.Count) finding(s)." }
$global:LASTEXITCODE = 0
