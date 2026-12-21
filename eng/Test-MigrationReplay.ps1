[CmdletBinding()]
param([string] $Output = (Join-Path $PSScriptRoot ('../.tmp/migration-replay-' + [Guid]::NewGuid().ToString('N'))))

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$tool = Join-Path $repo 'src/LithoSharp.Tool/bin/Release/net10.0/LithoSharp.Tool.dll'
$replay = Join-Path $repo 'eng/MigrationReplay/bin/Release/net10.0/MigrationReplay.dll'
$worker = Join-Path $repo 'src/LithoSharp.Mdx/worker'
foreach ($file in $tool, $replay, (Join-Path $worker 'node_modules/esbuild/package.json')) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing Release build or restored MDX worker: $file" }
}
$root = [IO.Path]::GetFullPath($Output)
$null = New-Item -ItemType Directory -Path $root
$source = Join-Path $root 'source'
$null = New-Item -ItemType Directory -Path (Join-Path $source 'docs'), (Join-Path $source 'blog')
[IO.File]::WriteAllText((Join-Path $source 'docs/intro.mdx'), @'
---
title: Getting started
---

Overview
--------

MigrationBeacon appears in this guide.

[Read the news](../blog/2026-01-02-news.md#details)
'@)
[IO.File]::WriteAllText((Join-Path $source 'blog/2026-01-02-news.md'), @'
---
title: News
authors: [editor]
---

Details
-------

PublicationBeacon appears in this post.

[Read the guide](../docs/intro.mdx#overview)
'@)
[IO.File]::WriteAllText((Join-Path $source 'blog/authors.yml'), "editor:`n  name: Test Editor`n")
[IO.File]::WriteAllText((Join-Path $source 'docs/other.md'), "# Outside the candidate scope")
$routes = @(
    @{ path = '/old/docs/intro'; sourcePath = 'docs/intro.mdx'; format = 'mdx' }
    @{ path = '/old/blog/2026/01/02/news'; sourcePath = 'blog/2026-01-02-news.md'; format = 'md' }
    @{ path = '/old/docs/other'; sourcePath = 'docs/other.md'; format = 'md' }
)
$oracle = @{ sourceVersion = '3.6.2'; basePath = '/old/'; routes = @($routes | ForEach-Object {
    @{ path = $_.path; kind = 'document'; locale = 'en' }
}) }
$config = [ordered]@{
    action = 'candidate-build'; siteId = 'synthetic'; sourceDirectory = $source
    routeOracle = Join-Path $root 'oracle.json'; routeSourceMap = Join-Path $root 'sources.json'
    fullReportPath = Join-Path $root 'full.json'; manualPatchReportPath = Join-Path $root 'manual.json'
    convertedDirectory = Join-Path $root 'converted'; candidateSourceDirectory = Join-Path $root 'candidate-source'
    candidateOutputDirectory = Join-Path $root 'candidate-output'; candidateReportPath = Join-Path $root 'candidate.json'
    serveReportPath = Join-Path $root 'serve.json'; baseUrl = 'https://example.test/mig/'; defaultLocale = 'en'
    workerDirectory = $worker; buildTimestamp = '2026-09-29T00:00:00+00:00'; candidatePageLimit = 2
}
[IO.File]::WriteAllText($config.routeOracle, ($oracle | ConvertTo-Json -Depth 6))
[IO.File]::WriteAllText($config.routeSourceMap, (@{ routes = $routes } | ConvertTo-Json -Depth 6))
dotnet $tool migrate docusaurus $source --output $config.convertedDirectory --expected-routes $config.routeOracle `
    --base-url $config.baseUrl --compare-normalized-pages > (Join-Path $root 'conversion.json')
if ($LASTEXITCODE -notin 0, 3) { throw "Synthetic migration failed: $root" }
foreach ($step in 'candidate-build', 'serve-check') {
    $config.action = $step
    $path = Join-Path $root "$step.json"
    [IO.File]::WriteAllText($path, ($config | ConvertTo-Json))
    dotnet $replay $path
    if ($LASTEXITCODE -ne 0) { throw "Migration replay failed at $step in $root" }
}
$candidate = Get-Content -LiteralPath $config.candidateReportPath -Raw | ConvertFrom-Json
$serve = Get-Content -LiteralPath $config.serveReportPath -Raw | ConvertFrom-Json
$search = Get-Content -LiteralPath (Join-Path $config.candidateOutputDirectory 'search-index.json') -Raw | ConvertFrom-Json
$expected = @('/mig/blog/2026/01/02/news/', '/mig/docs/intro/')
$post = Get-Content -LiteralPath (Join-Path $config.candidateOutputDirectory 'blog/2026/01/02/news/index.html') -Raw
if ($candidate.candidatePageSet.status -cne 'Match' -or $candidate.candidateBuild.renderedMdxPages -ne 1 -or
    $candidate.candidateBuild.compiledMdxModules -lt 1 -or @($candidate.selectedPages).Count -ne 2 -or
    !$post.Contains('Test Editor') -or !$post.Contains('datetime="2026-01-02"') -or
    ($candidate.selectedExpectedRoutes.route -join ',') -cne ($expected -join ',') -or
    (Test-Path -LiteralPath (Join-Path $config.candidateOutputDirectory 'docs/other/index.html'))) {
    throw "Unexpected page coverage or rendering: $root"
}
if ($serve.candidateOutputHash -cne $candidate.candidateBuild.actualOutputHash -or
    $serve.operations.status -cne 'passed' -or $serve.operations.navigation.checkedLinks -ne 2 -or
    $serve.operations.navigation.checkedArticleLinks -ne 2 -or $serve.operations.search.mappedSelectedPages -ne 2 -or
    !$search.terms.migrationbeacon -or !$search.terms.publicationbeacon) {
    throw "Missing links, article text or search entries: $root"
}
Write-Host "Migration replay passed for two linked pages from three sources: $root"
