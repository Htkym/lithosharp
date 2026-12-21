[CmdletBinding()]
param([ValidateSet('chromium', 'firefox')][string[]]$Browser = @('chromium', 'firefox'))

$ErrorActionPreference = 'Stop'
$previous = $env:LS_BROWSER
Push-Location (Join-Path $PSScriptRoot '..')
try {
    dotnet run --project samples/LithoSharp.MdxSample --configuration Release --no-build -- --browser-demo
    if ($LASTEXITCODE -ne 0) { throw 'The production MDX sample build failed.' }
    foreach ($name in $Browser) {
        $env:LS_BROWSER = $name
        node tests/fixtures/mdx-browser/run.mjs
        if ($LASTEXITCODE -ne 0) { throw "Production MDX checks failed on $name." }
    }
} finally {
    $env:LS_BROWSER = $previous
    Pop-Location
}
