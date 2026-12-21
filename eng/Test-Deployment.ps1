[CmdletBinding()]
param(
    [int] $Port = 0,
    [int] $TimeoutSeconds = 300,
    [string] $ToolPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'Invoke-ReleaseCli.ps1')
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$fixture = Join-Path $repo ('.tmp/deployment-' + [Guid]::NewGuid().ToString('N'))
$project = Join-Path $fixture 'site'
$content = Join-Path $project 'content/guide'
$dist = Join-Path $fixture 'dist'
$manifest = Join-Path $fixture 'deployment.json'
$null = New-Item -ItemType Directory -Path $content
[IO.File]::WriteAllText((Join-Path $project 'lithosharp.json'), @'
{
  "site": { "title": "Deploy", "baseUrl": "https://example.test/sub/", "language": "en" },
  "urlStyle": "clean"
}
'@)
[IO.File]::WriteAllText((Join-Path $content 'a.md'), "# Page A`n`nFirst words.`n")
[IO.File]::WriteAllText((Join-Path $content 'b.md'), "# Page B`n`nSecond words.`n")
$arguments = @('build', $project, '--output', $dist, '--emit-deploy-manifest', $manifest, '--format', 'json')
$result = Invoke-LithoSharpReleaseCli -ToolPath $ToolPath -Arguments $arguments -Evidence (Join-Path $fixture 'build')
if (!$result.success -or $result.siteBasePath -cne '/sub/' -or $result.generatedFiles -cnotcontains 'guide/a/index.html' -or
    $result.generatedFiles -cnotcontains 'guide/b/index.html') { throw 'Sub-path publication did not emit clean guide URLs.' }
$records = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
$files = [Collections.Generic.Dictionary[string,IO.FileInfo]]::new([StringComparer]::Ordinal)
foreach ($file in Get-ChildItem -LiteralPath $dist -Recurse -File -Force) {
    $relative = [IO.Path]::GetRelativePath($dist, $file.FullName).Replace('\', '/')
    if ($relative -match '(^|/)\.lithosharp(/|$)' -or $relative -eq 'deployment.json') { throw "Build state leaked into $relative." }
    $files.Add($relative, $file)
}
if (Compare-Object $result.generatedFiles $records.path -CaseSensitive) { throw 'The deploy manifest omitted or added files.' }
foreach ($record in $records) {
    if (!$files.ContainsKey($record.path)) { throw "Unexpected or duplicate deployment entry $($record.path)." }
    $file = $files[$record.path]
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($file.Length -ne $record.size -or $hash -cne $record.sha256 -or !$record.contentType) {
        throw "Deployment metadata did not match $($record.path)."
    }
    if ($record.path -cmatch '^assets/navigation-([a-f0-9]{16})\.js$' -and
        (!$hash.StartsWith($Matches[1]) -or $record.contentType -notlike 'text/javascript*')) {
        throw 'Navigation version or MIME does not match the deployed script.'
    }
    $null = $files.Remove($record.path)
}
if ($files.Count) { throw 'Published files were absent from the deploy manifest.' }
$server = $null
try {
    if ($Port -eq 0) {
        $probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
        $probe.Start()
        $Port = $probe.LocalEndpoint.Port
        $probe.Stop()
    }
    $start = [Diagnostics.ProcessStartInfo]::new('node')
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = Join-Path $repo 'tests/fixtures/mdx-browser'
    $start.ArgumentList.Add('serve.mjs')
    $start.ArgumentList.Add($dist)
    $start.ArgumentList.Add([string] $Port)
    $start.Environment['LS_BASE_PATH'] = '/sub'
    $start.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $server = [Diagnostics.Process]::Start($start)
    $origin = "http://127.0.0.1:$Port"
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        try {
            $response = Invoke-WebRequest -Uri "$origin/sub/guide/a/" -NoProxy -SkipHttpErrorCheck -TimeoutSec 5
            if ([int] $response.StatusCode -eq 200) { break }
        }
        catch { }
        if ($server.HasExited) { throw "Sub-path server exited early with code $($server.ExitCode)." }
        if ($watch.Elapsed.TotalSeconds -gt $TimeoutSeconds) { throw 'Sub-path server did not respond in time.' }
        Start-Sleep -Milliseconds 500
    }
    Push-Location (Join-Path $repo 'tests/fixtures/mdx-browser')
    try {
        node run-subpath.mjs $origin
        if ($LASTEXITCODE -ne 0) { throw 'Sub-path browser checks failed.' }
    }
    finally { Pop-Location }
    Write-Host "Deployment checks passed (sub-path, versioned assets, trailing slash, navigation, 404). Fixture: $fixture"
}
finally {
    if ($null -ne $server) {
        if (!$server.HasExited) { $server.Kill($true); $server.WaitForExit() }
        $server.Dispose()
    }
}
