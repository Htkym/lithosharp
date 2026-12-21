[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$OutputDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$candidate = (Resolve-Path -LiteralPath $Package).ProviderPath
$prefix = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$analyzer = Join-Path $repo 'tests/LithoSharp.Analyzers.Tests/LithoSharp.Analyzers.Tests.csproj'
$fixes = Join-Path $repo 'tests/LithoSharp.CodeFixes.Tests/LithoSharp.CodeFixes.Tests.csproj'
$portable = Join-Path $repo 'tests/LithoSharp.Html.Portability/LithoSharp.Html.Portability.csproj'
$fixtures = Join-Path $repo 'tests/LithoSharp.Tests/Fixtures'
$cache = Join-Path $prefix 'packages'
$config = Join-Path $prefix 'NuGet.Config'
$nuget = [xml](Get-Content -LiteralPath (Join-Path $repo 'NuGet.Config') -Raw)
($nuget.configuration.packageSources.add | Where-Object key -eq 'markdown-fixed').value = Join-Path $repo 'eng/markdown/feed'
$source = $nuget.CreateElement('add')
$source.SetAttribute('key', 'candidate')
$source.SetAttribute('value', [IO.Path]::GetDirectoryName($candidate))
$null = $nuget.configuration.packageSources.AppendChild($source)
$mapping = $nuget.CreateElement('packageSource')
$mapping.SetAttribute('key', 'candidate')
$mapping.InnerXml = '<package pattern="LithoSharp" />'
$null = $nuget.configuration.packageSourceMapping.AppendChild($mapping)
$nuget.Save($config)
$runtime = @("-p:CompilerRuntimePackage=$Version", "-p:RestoreConfigFile=$config", "-p:RestorePackagesPath=$cache",
    '--artifacts-path', (Join-Path $prefix 'runtime'))
foreach ($project in $analyzer, $fixes, $portable) {
    dotnet restore $project --locked-mode
    if ($LASTEXITCODE) { throw "Restore failed for $project." }
}
dotnet restore $analyzer @runtime
if ($LASTEXITCODE) { throw 'Candidate runtime restore failed.' }
$restored = Get-ChildItem -LiteralPath (Join-Path $cache 'lithosharp') -Recurse -File -Filter '*.nupkg'
if (@($restored).Count -ne 1 -or (Get-FileHash -LiteralPath $candidate).Hash -cne (Get-FileHash -LiteralPath $restored.FullName).Hash) {
    throw 'The runtime parity tests must restore the exact candidate package.'
}

$archive = [IO.Compression.ZipFile]::OpenRead($candidate)
$previous = @{}
try {
    foreach ($framework in 'net10.0', 'net11.0') {
        $work = Join-Path $prefix $framework
        $proof = [IO.Directory]::CreateDirectory((Join-Path $work 'evidence')).FullName
        $inputs = @{
            RA01_NUPKG = $candidate
            RA01_EXPECTED_PACKAGE_VERSION = $Version
            RA01_PAYLOAD_DIR = Join-Path $work 'payload'
            RA01_CORE_METADATA = Join-Path $work 'LithoSharp.dll'
            RA01_HOST_PROOF = Join-Path $proof 'analyzer-host.json'
            RA03_RUNTIME_PROOF = Join-Path $proof 'runtime-contract.json'
            RA03_EVIDENCE_DIR = $proof
            RA04_EVIDENCE_DIR = $proof
            RA04B_EVIDENCE_DIR = $proof
            RA05_EVIDENCE_DIR = $proof
            HT07_RUNTIME_PROOF = Join-Path $proof 'html-runtime.json'
            INLINE_CSS_CORPUS = Join-Path $fixtures 'InlineCssUrlCases.json'
            SRCSET_CORPUS = Join-Path $fixtures 'SrcsetUrlCases.json'
        }
        foreach ($key in $inputs.Keys) {
            if (!$previous.ContainsKey($key)) { $previous[$key] = [Environment]::GetEnvironmentVariable($key) }
            [Environment]::SetEnvironmentVariable($key, $inputs[$key])
        }
        $entry = $archive.GetEntry("lib/$framework/LithoSharp.dll")
        if (!$entry) { throw "Candidate Core package has no $framework metadata assembly." }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $inputs.RA01_CORE_METADATA)
        foreach ($suite in 'runtime', 'analyzer', 'codefixes') {
            $target = if ($suite -eq 'codefixes') { $fixes } else { $analyzer }
            $options = if ($suite -eq 'runtime') { $runtime } else { @() }
            $results = Join-Path $work "trx/$suite"
            dotnet test --project $target --no-restore --configuration Release --framework $framework @options --report-trx --results-directory $results
            if ($LASTEXITCODE) { throw "Packed $suite tests failed on $framework." }
        }
        $corpus = Join-Path $fixtures 'HtmlObservation/html-observation-corpus-v1.json'
        $output = Join-Path $proof 'portability'
        dotnet run --project $portable --no-restore --configuration Release --framework $framework -- `
            $candidate $Version $corpus $inputs.HT07_RUNTIME_PROOF $inputs.RA01_CORE_METADATA $output
        if ($LASTEXITCODE) { throw "The isolated compiler host disagreed with the runtime on $framework." }
    }
}
finally {
    $archive.Dispose()
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
}
