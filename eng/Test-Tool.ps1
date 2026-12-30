[CmdletBinding()]
param(
    [string] $ToolPath,
    [ValidateRange(30, 600)] [int] $TimeoutSeconds = 180,
    [switch] $KeepFixture,
    [switch] $SkipCancellation,
    [ValidateSet('net10.0', 'net11.0')] [string] $Framework,
    [string] $PackagePath,
    [string] $RuntimeRoot,
    [string] $Output
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if ($PackagePath) {
    if (!$Framework -or !$RuntimeRoot -or !$Output -or $ToolPath) {
        throw 'Package launch requires -Framework, -RuntimeRoot and -Output.'
    }
    $PackagePath = (Resolve-Path -LiteralPath $PackagePath).Path
    $RuntimeRoot = (Resolve-Path -LiteralPath $RuntimeRoot).Path
    $Output = [IO.Path]::GetFullPath($Output)
    $feed = Join-Path $Output 'feed'
    $null = New-Item -ItemType Directory -Path $Output, $feed
    Copy-Item -LiteralPath $PackagePath -Destination $feed
    $package = Join-Path $feed ([IO.Path]::GetFileName($PackagePath))
    $archive = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        $nuspec = @($archive.Entries | Where-Object FullName -like '*.nuspec')
        if ($nuspec.Count -ne 1) { throw 'Expected a single tool package manifest.' }
        $reader = [IO.StreamReader]::new($nuspec[0].Open())
        try { $metadata = ([xml]$reader.ReadToEnd()).package.metadata }
        finally { $reader.Dispose() }
        if ($metadata.id -cne 'LithoSharp.Tool' -or $metadata.packageTypes.packageType.name -cne 'DotnetTool') {
            throw 'Expected the LithoSharp.Tool .NET tool package.'
        }
        $assetHashes = [ordered]@{}
        foreach ($tfm in @('net10.0', 'net11.0')) {
            foreach ($name in @('DotnetToolSettings.xml', 'LithoSharp.Tool.dll', 'LithoSharp.Tool.deps.json', 'LithoSharp.Tool.runtimeconfig.json')) {
                $entryPath = "tools/$tfm/any/$name"
                $entry = $archive.GetEntry($entryPath)
                if (!$entry -or !$entry.Length) { throw "Missing tool package asset '$entryPath'." }
                $stream = $entry.Open()
                try { $assetHashes[$entryPath] = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
                finally { $stream.Dispose() }
            }
        }
    } finally { $archive.Dispose() }

    $toolDir = Join-Path $Output 'tool'
    $config = Join-Path $Output 'NuGet.Config'
    $source = [Security.SecurityElement]::Escape($feed)
    [IO.File]::WriteAllText($config, "<configuration><packageSources><clear/><add key='candidate' value='$source'/></packageSources></configuration>")
    $installArguments = @('tool', 'install', 'LithoSharp.Tool', '--tool-path', $toolDir, '--version', $metadata.version, '--configfile', $config)
    if ($Framework -ceq 'net10.0') { $installArguments += @('--framework', $Framework) }
    $sdkDotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $installEnvironment = @{
        DOTNET_CLI_HOME = Join-Path $Output 'cli-home'
        DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
        DOTNET_NOLOGO = '1'
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        NUGET_PACKAGES = Join-Path $Output 'packages'
        NUGET_SCRATCH = Join-Path $Output 'nuget-scratch'
        NUGET_HTTP_CACHE_PATH = Join-Path $Output 'nuget-http'
    }
    $previousEnvironment = @{}
    foreach ($name in $installEnvironment.Keys) {
        $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $installEnvironment[$name])
    }
    Push-Location $repo
    try {
        & $sdkDotnet @installArguments
        if ($LASTEXITCODE -ne 0) { throw "Tool install failed with exit code $LASTEXITCODE." }
    } finally {
        Pop-Location
        foreach ($name in $previousEnvironment.Keys) {
            [Environment]::SetEnvironmentVariable($name, $previousEnvironment[$name])
        }
    }
    $toolDlls = @(Get-ChildItem -LiteralPath $toolDir -Recurse -Force -File -Filter 'LithoSharp.Tool.dll')
    $entries = @{}
    foreach ($tfm in @('net10.0', 'net11.0')) {
        $prefix = "tools/$tfm/any/"
        $dll = @($toolDlls | Where-Object { $_.FullName.Replace('\', '/').EndsWith("/${prefix}LithoSharp.Tool.dll", [StringComparison]::Ordinal) })
        if ($dll.Count -ne 1) { throw "Expected one installed $tfm entry point." }
        $entries[$tfm] = $dll[0].FullName
        foreach ($entryPath in $assetHashes.Keys | Where-Object { $_.StartsWith($prefix, [StringComparison]::Ordinal) }) {
            $installed = Join-Path $dll[0].DirectoryName ($entryPath.Substring($prefix.Length))
            if ((Get-FileHash -LiteralPath $installed).Hash -cne $assetHashes[$entryPath]) {
                throw "Installed tool asset differs from the package: $entryPath"
            }
        }
    }

    $shim = Join-Path $toolDir $(if ($IsWindows) { 'lithosharp.exe' } else { 'lithosharp' })
    $tracePath = Join-Path $Output 'tool.host.log'
    $start = [Diagnostics.ProcessStartInfo]::new($shim)
    $start.WorkingDirectory = $Output
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($name in @($start.Environment.Keys)) {
        if ($name -match '^(DOTNET_ROOT|DOTNET_ROLL_FORWARD|DOTNET_HOST_TRACE|COREHOST_TRACE)') {
            $null = $start.Environment.Remove($name)
        }
    }
    $start.Environment['DOTNET_ROOT'] = $RuntimeRoot
    $start.Environment['DOTNET_HOST_TRACE'] = '1'
    $start.Environment['DOTNET_HOST_TRACEFILE'] = $tracePath
    $start.ArgumentList.Add('--version')
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(30000)) {
            $process.Kill($true)
            throw 'Timed out launching the installed tool shim.'
        }
        $version = $stdout.GetAwaiter().GetResult().Trim()
        $errorText = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0 -or $version -cne ($metadata.version -split '-', 2)[0]) {
            throw "Tool shim launch failed (exit $($process.ExitCode), version '$version'). $errorText"
        }
    } finally { $process.Dispose() }
    $trace = Get-Content -LiteralPath $tracePath -Raw
    if (!$trace.Contains("App path: [$($entries[$Framework])]")) { throw "Tool shim did not load the installed $Framework entry point." }
    $major = $Framework.Substring(3, 2)
    $selected = @([regex]::Matches($trace, 'Chose FX version \[([^\r\n]+)\]') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
    foreach ($name in @('Microsoft.NETCore.App', 'Microsoft.AspNetCore.App')) {
        $sharedFramework = Join-Path $RuntimeRoot "shared/$name"
        $matches = @($selected | Where-Object { (Split-Path -Parent $_) -eq $sharedFramework -and (Split-Path -Leaf $_) -match "^$major\." })
        if ($matches.Count -ne 1) { throw "Expected $name $major from '$RuntimeRoot'. See '$tracePath'." }
    }
    [ordered]@{
        package = $PackagePath
        packageSha256 = (Get-FileHash -LiteralPath $package).Hash
        packageAssetHashes = $assetHashes
        framework = $Framework
        installArguments = $installArguments
        shim = $shim
        managedEntryPoint = $entries[$Framework]
        version = $version
        exitCode = 0
        selectedFrameworks = $selected
        hostTrace = $tracePath
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $Output 'tool-launch.json')
    Write-Host "Installed tool $version launched with $Framework from '$RuntimeRoot'."
    return
}
if (!$ToolPath) {
    if (!$Framework) { $Framework = 'net10.0' }
    $ToolPath = Join-Path $repo "src/LithoSharp.Tool/bin/Release/$Framework/LithoSharp.Tool.dll"
}
$ToolPath = [IO.Path]::GetFullPath($ToolPath)
if (!(Test-Path -LiteralPath $ToolPath -PathType Leaf)) { throw "Build the Release tool first: $ToolPath" }
$runtimeConfig = Get-Content -LiteralPath ([IO.Path]::ChangeExtension($ToolPath, '.runtimeconfig.json')) -Raw | ConvertFrom-Json
if (!$Framework) { $Framework = $runtimeConfig.runtimeOptions.tfm }
if ($runtimeConfig.runtimeOptions.tfm -cne $Framework) { throw "Tool at $ToolPath does not target $Framework." }
& (Join-Path $PSScriptRoot 'Test-Preflight.ps1') -ToolPath $ToolPath -KeepFixture:$KeepFixture
$temporaryParent = [IO.Path]::GetFullPath((Join-Path $repo '.tmp'))
$fixture = Join-Path $temporaryParent ('tool-test-' + [Guid]::NewGuid().ToString('N'))
$site = Join-Path $fixture 'site'
$logs = Join-Path $fixture 'logs'
$null = New-Item -ItemType Directory -Path $site, $logs
$processes = [Collections.Generic.List[object]]::new()
$passed = $false
$http = $null
$sseResponse = $null
$sseReader = $null
$sequence = 0

function Assert-True([bool] $Condition, [string] $Message) {
    if (!$Condition) { throw $Message }
}

function Start-TestProcess([string] $Executable, [string[]] $Arguments, [string] $Name, [string] $WorkingDirectory = $site) {
    $start = [Diagnostics.ProcessStartInfo]::new($Executable)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.WorkingDirectory = $WorkingDirectory
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    $running = [pscustomobject]@{
        Process = $process
        Output = $process.StandardOutput.ReadToEndAsync()
        Error = $process.StandardError.ReadToEndAsync()
        Name = $Name
    }
    $processes.Add($running)
    return $running
}

function Stop-TestProcess($Running) {
    if (!$Running.Process.HasExited) {
        $Running.Process.Kill($true)
        if (!$Running.Process.WaitForExit(10000)) { throw "Process tree did not exit: $($Running.Name)" }
    }
}

function Complete-TestProcess($Running, [int[]] $ExpectedExit = @(0)) {
    if (!$Running.Process.WaitForExit($TimeoutSeconds * 1000)) {
        Stop-TestProcess $Running
        throw "Timed out: $($Running.Name)"
    }
    $stdout = $Running.Output.GetAwaiter().GetResult()
    $stderr = $Running.Error.GetAwaiter().GetResult()
    [IO.File]::WriteAllText((Join-Path $logs ($Running.Name + '.stdout.txt')), $stdout)
    [IO.File]::WriteAllText((Join-Path $logs ($Running.Name + '.stderr.txt')), $stderr)
    if ($ExpectedExit -notcontains $Running.Process.ExitCode) {
        throw "$($Running.Name) exited $($Running.Process.ExitCode), expected $ExpectedExit.`n$stderr`n$stdout"
    }
    return $stdout
}

function Invoke-Dotnet([string[]] $Arguments, [int] $ExpectedExit = 0, [string] $WorkingDirectory = $site) {
    $script:sequence++
    $running = Start-TestProcess 'dotnet' $Arguments ('command-' + $script:sequence) -WorkingDirectory $WorkingDirectory
    return Complete-TestProcess $running $ExpectedExit
}

function Get-Snapshot([string] $Root) {
    $snapshot = [ordered]@{}
    if (Test-Path -LiteralPath $Root) {
        foreach ($file in Get-ChildItem -LiteralPath $Root -File -Recurse -Force | Sort-Object FullName) {
            $relative = [IO.Path]::GetRelativePath($Root, $file.FullName).Replace('\', '/')
            $snapshot[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        }
    }
    return ConvertTo-Json -InputObject $snapshot -Compress -Depth 10
}

function Get-JsonShape($Node, [string] $Prefix = '') {
    $paths = [Collections.Generic.List[string]]::new()
    if ($null -eq $Node) { $paths.Add("$Prefix=<null>"); return $paths }
    if ($Node -is [System.Management.Automation.PSCustomObject]) {
        foreach ($property in $Node.PSObject.Properties) {
            foreach ($path in (Get-JsonShape $property.Value ($Prefix + '.' + $property.Name))) { $paths.Add($path) }
        }
        return $paths
    }
    if ($Node -is [System.Collections.IEnumerable] -and $Node -isnot [string]) {
        $items = @($Node)
        if ($items.Count -eq 0) { $paths.Add("$Prefix[]"); return $paths }
        $elementShape = $null
        foreach ($item in $items) {
            $shape = @(Get-JsonShape $item ($Prefix + '[]') | Sort-Object)
            if ($null -eq $elementShape) { $elementShape = $shape }
            elseif (($elementShape -join "`n") -cne ($shape -join "`n")) {
                throw "JSON array elements have different shapes at '$Prefix'."
            }
        }
        # Additive capability entries and scope lengths do not change the wire
        # schema. Every element must still carry the same complete shape.
        foreach ($path in $elementShape) { $paths.Add($path) }
        return $paths
    }
    $paths.Add($Prefix)
    return $paths
}

try {
    & (Join-Path $PSScriptRoot 'New-ToolFixture.ps1') -Site $site -Framework $Framework
    $project = Join-Path $site 'ToolFixture.csproj'
    $sourcePath = Join-Path $site 'Program.cs'
    $source = [IO.File]::ReadAllText($sourcePath)
    $cliOutput = Join-Path $fixture 'cli-output'
    $directOutput = Join-Path $fixture 'direct-output'
    $cliState = Join-Path $fixture 'cli-state'
    $common = @($project, '-c', 'Release', '-o', $cliOutput, '--state-dir', $cliState, '--format', 'json')
    Write-Host 'Checking build, direct-library equivalence and inspection...'
    $build = Invoke-Dotnet -Arguments (@($ToolPath, 'build') + $common) | ConvertFrom-Json
    Assert-True ($build.success -and $build.exitCode -eq 0 -and $build.schemaVersion -eq '1.0' -and $build.diagnostics -is [array]) 'Build omitted its stable JSON envelope.'
    Assert-True ($build.generatedFiles -contains 'typed/one/index.html' -and $build.generatedFiles -contains 'typed/two.html') 'Typed guide routes are missing.'
    Assert-True ($build.outputDirectory -eq $cliOutput -and $build.siteBasePath -ceq '/' -and !$build.cached) 'Build did not report the selected output and site path.'
    $fixtureDll = Join-Path $site "bin/Release/$Framework/ToolFixture.dll"
    $null = Invoke-Dotnet -Arguments @($fixtureDll)
    $before = Get-Snapshot $cliOutput
    Assert-True ($before -cne '{}' -and $before -ceq (Get-Snapshot $directOutput)) 'Published CLI and direct-library bytes differ.'
    $cache = Get-Snapshot $cliState
    Assert-True ($cache -cne '{}') 'Build left the requested state directory empty.'
    $common += '--no-restore'
    $inspect = Invoke-Dotnet -Arguments (@($ToolPath, 'inspect') + $common) | ConvertFrom-Json
    $dry = Invoke-Dotnet -Arguments (@($ToolPath, 'build', '--dry-run') + $common) | ConvertFrom-Json
    foreach ($report in $inspect, $dry) {
        Assert-True ($report.success -and $report.schemaVersion -eq '1.0' -and $report.exitCode -eq 0) 'Inspect or dry-run omitted the stable envelope.'
        Assert-True (!(Compare-Object $build.generatedFiles $report.generatedFiles -CaseSensitive)) 'Non-publishing command changed the file plan.'
    }

    $routeFlag = Join-Path $site 'route-error.flag'
    [IO.File]::WriteAllText($routeFlag, 'duplicate route')
    try {
        $route = Invoke-Dotnet -Arguments (@($ToolPath, 'build', '--dry-run') + $common) -ExpectedExit 1 | ConvertFrom-Json
        $direct = Invoke-Dotnet -Arguments @($fixtureDll) -ExpectedExit 1
        Assert-True (!$route.success -and $route.error -match 'Duplicate route' -and $direct.Trim() -ceq $route.error) 'CLI route error differs from the library.'
    } finally { Remove-Item -LiteralPath $routeFlag }
    Assert-True ($before -ceq (Get-Snapshot $cliOutput)) 'Non-publishing commands or failed builds changed published output.'
    Assert-True ($cache -ceq (Get-Snapshot $cliState)) 'Non-publishing commands changed state.'

    Write-Host 'Checking output diagnostics and ownership...'
    $verify = @($ToolPath, 'verify-dist', '-o', $cliOutput, '--base-url', 'https://example.test/', '--format')
    $clean = Invoke-Dotnet -Arguments ($verify + 'json') | ConvertFrom-Json
    Assert-True ($clean.diagnostics -is [array] -and $clean.diagnostics.Count -eq 0 -and $before -ceq (Get-Snapshot $cliOutput)) 'Verification rejected or rewrote generated output.'
    $unowned = Join-Path $cliOutput 'user.html'
    [IO.File]::WriteAllText($unowned, '<!doctype html><title>User</title><a href="missing.html">broken</a>')
    $withUser = Get-Snapshot $cliOutput
    $text = Invoke-Dotnet -Arguments ($verify + 'text') -ExpectedExit 1
    $json = Invoke-Dotnet -Arguments ($verify + 'json') -ExpectedExit 1 | ConvertFrom-Json
    $sarif = Invoke-Dotnet -Arguments ($verify + 'sarif') -ExpectedExit 1 | ConvertFrom-Json
    Assert-True ($text -match 'missing.html' -and $json.diagnostics.Count -gt 0) 'Output verification omitted the broken link.'
    Assert-True ($sarif.version -eq '2.1.0' -and $sarif.runs[0].results.Count -gt 0) 'Output verification omitted SARIF diagnostics.'
    $blocked = Invoke-Dotnet -Arguments (@($ToolPath, 'build') + $common) -ExpectedExit 1 | ConvertFrom-Json
    Assert-True (!$blocked.success -and $blocked.error -match 'unmanaged output' -and $withUser -ceq (Get-Snapshot $cliOutput)) 'Build replaced or changed an unowned file.'

    $translationRoot = Join-Path $fixture 'translation'
    $null = New-Item -ItemType Directory -Path (Join-Path $translationRoot 'content/ja') -Force
    $projectJson = Join-Path $translationRoot 'lithosharp.json'
    [IO.File]::WriteAllText($projectJson, '{"locales":[{"code":"en","label":"English","prefix":""},{"code":"ja","label":"日本語","prefix":"ja"}]}')
    $original = Join-Path $translationRoot 'content/guide.md'
    [IO.File]::WriteAllText($original, '# Topic')
    [IO.File]::WriteAllText((Join-Path $translationRoot 'content/ja/guide.md'), '# 見出し')
    $recorded = Invoke-Dotnet -Arguments @($ToolPath, 'translation', 'record', $projectJson, '--format', 'json') | ConvertFrom-Json
    Assert-True ($recorded.translation.pairs.Count -eq 1 -and $recorded.translation.pairs[0].state -ceq 'Current') 'The default locale paired with its own translated subtree.'
    $ledger = Join-Path $translationRoot '.lithosharp/translation-reviews.json'
    $recordHash = (Get-FileHash -LiteralPath $ledger).Hash
    [IO.File]::WriteAllText($original, '# Updated topic')
    $stale = Invoke-Dotnet -Arguments @($ToolPath, 'translation', 'verify', $translationRoot, '--strict', '--format', 'sarif') -ExpectedExit 1 | ConvertFrom-Json
    Assert-True ($stale.runs[0].results[0].ruleId -ceq 'LSTR001' -and $stale.runs[0].results[0].level -ceq 'error' -and
        $recordHash -ceq (Get-FileHash -LiteralPath $ledger).Hash) 'Strict verification must report a changed original without advancing the review ledger.'

    Write-Host 'Checking capability contract...'
    $outsideProject = Join-Path $fixture 'no-project'
    $null = New-Item -ItemType Directory -Path $outsideProject
    [IO.File]::WriteAllText((Join-Path $outsideProject 'broken.csproj'), '<Project><ThisIsNotXml')
    Push-Location $outsideProject
    try {
        $capabilitiesText = Invoke-Dotnet -Arguments @($ToolPath, 'capabilities', '--format', 'json') -WorkingDirectory $outsideProject
        $capabilitiesTextPath = Invoke-Dotnet -Arguments @($ToolPath, 'capabilities') -WorkingDirectory $outsideProject
    }
    finally { Pop-Location }
    $capabilities = $capabilitiesText | ConvertFrom-Json
    Assert-True ($capabilities.schemaVersion -eq '1.0' -and $capabilities.success -and $capabilities.exitCode -eq 0) 'Capability report omitted the stable envelope.'
    Assert-True (![string]::IsNullOrWhiteSpace($capabilities.tool.name) -and $capabilities.tool.version -match '^\d+\.\d+\.\d+$') 'Capability report omitted the tool identity.'
    Assert-True (![string]::IsNullOrWhiteSpace($capabilities.core.name) -and $capabilities.core.version -match '^\d+\.\d+\.\d+$') 'Capability report omitted the bundled Core identity.'
    Assert-True ($capabilities.project.resolved -eq $false -and $null -eq $capabilities.project.coreVersion) 'Capability report filled an unresolved project version.'
    Assert-True (@($capabilities.contracts).Count -eq 5) 'Capability report did not list the five stable contracts.'
    $capabilityNames = @($capabilities.capabilities | ForEach-Object name)
    Assert-True (@($capabilityNames | Sort-Object -Unique).Count -eq $capabilityNames.Count) 'Capability report duplicated a capability name.'
    foreach ($required in @('document-inspection', 'versioned-snapshot', 'serve-shutdown', 'source-route-lookup', 'mcp-stdio', 'openapi-reference', 'translation-verification', 'api-diff', 'test-examples', 'incremental-stage-cache', 'csharp-reference-rename', 'proofreading', 'open-knowledge-format', 'publication-compatibility', 'preflight-static-inputs', 'preflight-trusted-catalog')) {
        Assert-True ($capabilityNames -contains $required) "Capability report omitted '$required'."
    }
    foreach ($name in @('preflight-static-inputs', 'preflight-trusted-catalog')) {
        $preflight = @($capabilities.capabilities | Where-Object name -eq $name)[0]
        Assert-True ($preflight.maturity -ceq 'Preview' -and $preflight.schemaVersion -ceq '1.0') "Preflight capability '$name' changed its declared contract."
    }
    $inspectionCapability = @($capabilities.capabilities | Where-Object name -eq 'document-inspection')[0]
    Assert-True ($inspectionCapability.scope -contains 'markdown' -and $inspectionCapability.scope -contains 'mdx') 'Document inspection did not declare its languages.'
    Assert-True ($inspectionCapability.scope -contains 'syntax' -and $inspectionCapability.scope -contains 'runtime') 'Document inspection did not declare its stages.'
    try { $null = [System.Text.Json.JsonDocument]::Parse($capabilitiesText) } catch { throw "Capability stdout was not one JSON document: $($_.Exception.Message)" }
    foreach ($required in $capabilityNames) { Assert-True ($capabilitiesTextPath -match [regex]::Escape($required)) "Text capability output omitted '$required'." }
    # The documented wire shape must stay in step with the golden sample.
    $golden = Get-Content -LiteralPath (Join-Path $repo 'eng/verification/1.1.0/contracts/capabilities.golden.json') -Raw | ConvertFrom-Json
    $goldenShape = (Get-JsonShape $golden | Sort-Object) -join "`n"
    $actualShape = (Get-JsonShape $capabilities | Sort-Object) -join "`n"
    Assert-True ($goldenShape -ceq $actualShape) "Capability report shape drifted from the golden sample.`n$goldenShape`n---`n$actualShape"
    Write-Host 'Checking API impacts and explicit example execution...'
    $checks = Join-Path $fixture 'documentation'
    $checkContent = Join-Path $checks 'content'
    $checkApi = Join-Path $checks 'api'
    $null = New-Item -ItemType Directory -Path $checkContent, $checkApi
    $checkProject = Join-Path $checkApi 'Example.csproj'
    [IO.File]::WriteAllText($checkProject, "<Project Sdk=`"Microsoft.NET.Sdk`"><PropertyGroup><TargetFramework>$Framework</TargetFramework></PropertyGroup></Project>")
    $checkSource = Join-Path $checkApi 'Api.cs'
    [IO.File]::WriteAllText($checkSource, 'namespace Sample; public static class Api { public static string Show() => "ok"; } public class Store<T> { public void Save() { } }')
    $null = Invoke-Dotnet -Arguments @('pack', $checkProject, '-c', 'Release', '-o', $checks)
    [IO.File]::WriteAllText($checkSource, 'namespace Sample; public static class Api { public static int Show() => 1; } public class Store<T> { }')
    $checkConfig = Join-Path $checks 'lithosharp.json'
    [IO.File]::WriteAllText($checkConfig, '{"api":{"projects":["api/Example.csproj"]},"bundles":[{"path":"vault"}]}')
    $vault = (New-Item -ItemType Directory -Path (Join-Path $checks 'vault')).FullName
    [IO.File]::WriteAllText((Join-Path $vault 'index.md'), "---`nokf_version: '0.3'`n---`n# Index")
    [IO.File]::WriteAllText((Join-Path $vault 'note.md'), "---`ntype: contract`nsharpdeps:`n  symbols: [Api.Show, Store.Save]`n---`n# Contract")
    [IO.File]::WriteAllText((Join-Path $vault 'draft.md'), "---`ntype: contract`nstatus: draft`nsharpdeps.symbols: [Api.Show]`n---`n# Draft")
    $guide = Join-Path $checkContent 'guide.md'
    [IO.File]::WriteAllText($guide, "---`r`ntitle: Guide`r`n---`r`n  ~~~csharp verify`n  using Sample;`n  Console.WriteLine(Api.Show());`n  ~~~`n")
    [IO.File]::WriteAllText((Join-Path $checks 'external.cs'), "#region Use`nConsole.WriteLine(Sample.Api.Show());`n#endregion`n")
    [IO.File]::AppendAllText($guide, "~~~csharp verify file=`"../external.cs`" region=`"Use`"`n~~~`n")
    $diff = @($ToolPath, 'api-diff', $checks, '--baseline', (Join-Path $checks 'Example.1.0.0.nupkg'), '--fail-on-breaking', '--format', 'json')
    $changes = Invoke-Dotnet -Arguments $diff -ExpectedExit 1 | ConvertFrom-Json
    Assert-True ($changes.impacts.Count -eq 4 -and $changes.impacts[1].line -eq 8 -and $changes.impacts[0].id -ceq 'M:Sample.Api.Show' -and
        $changes.impacts[0].kind -ceq 'signature' -and $changes.impacts[0].line -eq 6 -and $changes.impacts[0].column -eq 25) 'API signature impact lost the original C# method location.'
    Assert-True ($changes.impacts[2].path -ceq 'vault/note.md' -and $changes.impacts[2].line -eq 4 -and
        $changes.impacts[2].column -eq 13 -and $changes.impacts[2].id -ceq 'M:Sample.Api.Show') 'Published OKF symbol location differs.'
    Assert-True ($changes.impacts[3].path -ceq 'vault/note.md' -and $changes.impacts[3].id -ceq 'M:Sample.Store`1.Save' -and
        $changes.impacts[3].kind -ceq 'removed') 'Generic member removal missed its short name in OKF metadata.'
    $spec = '{"openapi":"3.0.0","paths":{"/v1":{"get":{"responses":{"200":{"description":"ok"}}}}},"components":{"schemas":{"Item":{"type":"integer"}}}}'
    $baseline = Join-Path $checks 'old.json'
    [IO.File]::WriteAllText($baseline, $spec)
    [IO.File]::WriteAllText((Join-Path $checks 'new.json'), $spec.Replace('integer', 'string').Replace('/v1', '/v2'))
    [IO.File]::WriteAllText($checkConfig, '{"api":{"openapi":["new.json"]}}')
    $diff[4] = $baseline
    $noImpact = Invoke-Dotnet -Arguments $diff | ConvertFrom-Json
    Assert-True ($noImpact.impacts.Count -eq 0 -and $noImpact.changes.Count -eq 3) 'Unreferenced API changes must not fail the build.'
    [IO.File]::WriteAllText($guide, 'See `O:GET /v1` and `S:Item`.')
    $rest = Invoke-Dotnet -Arguments $diff -ExpectedExit 1 | ConvertFrom-Json
    Assert-True ($rest.impacts.Count -eq 2 -and $rest.impacts[0].kind -ceq 'removed' -and $rest.impacts[1].id -ceq 'S:Item' -and
        $rest.impacts[1].kind -ceq 'signature') 'OpenAPI operation or schema references were not checked.'
    $examples = @($ToolPath, 'test-examples', $checks, '--format', 'json', '--filter', 'guide.md')
    [IO.File]::WriteAllText($guide, "~~~csharp`nConsole.WriteLine(42); // => 42`n~~~`n")
    $verified = Invoke-Dotnet -Arguments $examples | ConvertFrom-Json
    Assert-True ($verified.tested -eq 1 -and $verified.success) 'Expected-output example did not run.'
    [IO.File]::WriteAllText($guide, "Text`n`n~~~csharp verify run`nConsole.WriteLine(0); // => 42`n~~~`n")
    $mismatch = Invoke-Dotnet -Arguments $examples -ExpectedExit 1 | ConvertFrom-Json
    Assert-True ($mismatch.diagnostics[0].id -ceq 'LSDOC301' -and $mismatch.diagnostics[0].location.line -eq 3) 'Output mismatch lost its fence location.'
    $started = Join-Path $checks 'started.txt'
    [IO.File]::WriteAllText($guide, "~~~csharp verify run`nFile.WriteAllText(@`"$started`", `"ready`");`nawait Task.Delay(-1);`n~~~`n")
    $expired = Invoke-Dotnet -Arguments ($examples + @('--timeout-seconds', '2')) -ExpectedExit 1 | ConvertFrom-Json
    Assert-True ((Test-Path -LiteralPath $started) -and $expired.diagnostics[0].id -ceq 'LSDOC301' -and
        $expired.diagnostics[0].message -match 'timed out') 'The isolated example did not run to its timeout.'
    Write-Host 'Checking machine-readable failures...'
    $usage = Invoke-Dotnet -Arguments @($ToolPath, 'build', '--format', 'json', '--bogus-option') -ExpectedExit 2 | ConvertFrom-Json
    Assert-True ($usage.schemaVersion -eq '1.0' -and $usage.success -eq $false -and $usage.exitCode -eq 2) 'JSON usage error omitted the stable envelope.'

    Assert-True ($usage.diagnostics -is [array] -and $usage.diagnostics.Count -eq 0 -and $usage.error -match 'bogus-option') 'Usage failure omitted its error or diagnostic array.'
    $manifest = Join-Path $fixture 'dry-run-manifest.json'
    $invalidPlan = Invoke-Dotnet -Arguments (@($ToolPath, 'build', '--dry-run', '--emit-deploy-manifest', $manifest) + $common) -ExpectedExit 2 | ConvertFrom-Json
    Assert-True (!$invalidPlan.success -and $invalidPlan.error.Contains('--dry-run') -and !(Test-Path -LiteralPath $manifest)) 'Dry-run emitted a deployment manifest or omitted the conflict.'
    $invalid = Invoke-Dotnet -Arguments @($ToolPath, 'migrate', 'docusaurus', $site, '--format', 'json') -ExpectedExit 2 | ConvertFrom-Json
    Assert-True ($invalid.schemaVersion -eq '1.0' -and !$invalid.success -and $invalid.exitCode -eq 2) 'Migrate usage error omitted the stable envelope.'
    . (Join-Path $PSScriptRoot 'Test-ToolServe.ps1')
    $passed = $true
    $cancellationNote = if ($SkipCancellation) { ' (console-signal cancellation skipped).' } else { ', cancellation.' }
    Write-Host "Tool integration passed: build/library equivalence, non-publishing inspection, verification formats, output ownership, serve rebuilds, path safety, and machine control contract$cancellationNote"
}
finally {
    if ($sseReader) { $sseReader.Dispose() }
    if ($sseResponse) { $sseResponse.Dispose() }
    if ($http) { $http.Dispose() }
    foreach ($running in $processes) {
        try { Stop-TestProcess $running }
        finally { $running.Process.Dispose() }
    }
    if ($passed -and !$KeepFixture) {
        $resolved = [IO.Path]::GetFullPath($fixture)
        $relative = [IO.Path]::GetRelativePath($temporaryParent, $resolved)
        if ([IO.Path]::IsPathRooted($relative) -or $relative.StartsWith('..') -or !$relative.StartsWith('tool-test-')) {
            throw "Refusing to remove unexpected fixture path: $resolved"
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
    else { Write-Host "Fixture and logs retained: $fixture" }
}
