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
$factoryChild = $null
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

function Assert-SiteEquivalence([string] $FirstRoot, [string] $SecondRoot, [string] $Caption) {
    $manifestName = '.lithosharp-output-manifest.json'
    $firstSnap = Get-Snapshot $FirstRoot | ConvertFrom-Json
    $secondSnap = Get-Snapshot $SecondRoot | ConvertFrom-Json
    $firstNames = @($firstSnap.PSObject.Properties.Name | Where-Object { $_ -ne $manifestName } | Sort-Object)
    $secondNames = @($secondSnap.PSObject.Properties.Name | Where-Object { $_ -ne $manifestName } | Sort-Object)
    Assert-True (($firstNames -join "`n") -ceq ($secondNames -join "`n")) "$Caption artifact sets differ."
    foreach ($name in $firstNames) {
        Assert-True ($firstSnap.$name -ceq $secondSnap.$name) "$Caption artifact bytes differ: $name."
    }
    # The output manifest carries a per-cache build pointer whose node keys embed the host
    # LithoSharp.dll ModuleVersionId, so two compilations of identical sources legitimately
    # disagree there. Compare the manifest structurally with the pointer redacted, and require
    # a well-formed digest on both sides instead of byte equality.
    foreach ($root in @($FirstRoot, $SecondRoot)) {
        $manifest = Join-Path $root $manifestName
        Assert-True (Test-Path -LiteralPath $manifest -PathType Leaf) "$Caption output manifest is missing: $root."
    }
    $readRedacted = {
        param([string] $Root)
        $text = [IO.File]::ReadAllText((Join-Path $Root $manifestName))
        if ($text -notmatch '"buildCache"\s*:\s*"([0-9a-f]{64})"') { throw "$Caption output manifest has no well-formed buildCache pointer: $Root." }
        return $text -replace '"buildCache"\s*:\s*"[0-9a-f]{64}"', '"buildCache":"<redacted>"'
    }
    Assert-True ((& $readRedacted $FirstRoot) -ceq (& $readRedacted $SecondRoot)) "$Caption output manifests differ beyond the build cache pointer."
}

function Wait-Until([scriptblock] $Condition, [string] $Description) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 150
    }
    throw "Timed out waiting for $Description. Logs: $logs"
}

function Get-Http([string] $Url, [string] $Method = 'Get') {
    return Invoke-WebRequest -Uri $Url -Method $Method -NoProxy -SkipHttpErrorCheck -TimeoutSec 5
}

function Test-CompletedContentGeneration($Baseline, $Before, $State, [string] $Html, $After, [string] $ExpectedContent) {
    # The barriers fence the entire HTTP sample. They certify admitted inputs only,
    # not future native notifications; a build during the sample changes the witness.
    foreach ($barrier in @($Baseline, $Before, $After)) {
        if ($null -eq $barrier) { return $false }
        foreach ($name in @('schemaVersion', 'success', 'generation', 'scope', 'watch')) {
            if ($null -eq $barrier.PSObject.Properties[$name]) { return $false }
        }
        if ($barrier.schemaVersion -cne '1.0' -or $barrier.scope -cne 'admitted-inputs-only' -or
            $barrier.success -isnot [bool] -or !$barrier.success -or
            ($barrier.generation -isnot [long] -and $barrier.generation -isnot [int]) -or $barrier.generation -lt 1 -or
            $null -eq $barrier.watch) { return $false }
        foreach ($name in @('ownerId', 'hostId', 'inputRevision')) {
            if ($null -eq $barrier.watch.PSObject.Properties[$name]) { return $false }
        }
        if ($barrier.watch.ownerId -isnot [string] -or [string]::IsNullOrWhiteSpace($barrier.watch.ownerId) -or
            $barrier.watch.hostId -isnot [string] -or [string]::IsNullOrWhiteSpace($barrier.watch.hostId) -or
            ($barrier.watch.inputRevision -isnot [long] -and $barrier.watch.inputRevision -isnot [int]) -or
            $barrier.watch.inputRevision -lt 0) { return $false }
    }
    if ($null -eq $State) { return $false }
    foreach ($name in @('schemaVersion', 'success', 'generation', 'buildReport')) {
        if ($null -eq $State.PSObject.Properties[$name]) { return $false }
    }
    if ($State.schemaVersion -cne '1.0' -or $State.success -isnot [bool] -or !$State.success -or
        ($State.generation -isnot [long] -and $State.generation -isnot [int]) -or
        $null -eq $State.buildReport) { return $false }
    foreach ($name in @('cacheHitCount', 'cacheMissCount')) {
        if ($null -eq $State.buildReport.PSObject.Properties[$name]) { return $false }
        $count = $State.buildReport.$name
        if (($count -isnot [long] -and $count -isnot [int]) -or $count -lt 0) { return $false }
    }
    return $Before.generation -gt $Baseline.generation -and
        $Before.generation -eq $State.generation -and $State.generation -eq $After.generation -and
        $Before.watch.ownerId -ceq $Baseline.watch.ownerId -and $Before.watch.ownerId -ceq $After.watch.ownerId -and
        $Before.watch.hostId -ceq $After.watch.hostId -and $Before.watch.inputRevision -eq $After.watch.inputRevision -and
        $Before.watch.inputRevision -gt $Baseline.watch.inputRevision -and $Html.Contains($ExpectedContent)
}

function Wait-Sse([string] $Event) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        $read = $sseReader.ReadLineAsync()
        $remaining = [Math]::Max(1, [int](($TimeoutSeconds - $watch.Elapsed.TotalSeconds) * 1000))
        if (!$read.Wait($remaining)) { throw "Timed out waiting for SSE '$Event'." }
        $line = $read.GetAwaiter().GetResult()
        if ($null -eq $line) { throw 'The SSE connection ended unexpectedly.' }
        if ($line -eq "data: $Event") { return }
    }
    throw "Did not receive SSE '$Event'."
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
    $project = Join-Path $site 'ToolFixture.csproj'
    $reference = [Security.SecurityElement]::Escape((Join-Path $repo 'src/LithoSharp/LithoSharp.csproj'))
    [IO.File]::WriteAllText($project, @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>$Framework</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup><ProjectReference Include="$reference" /></ItemGroup>
</Project>
"@)
    $sourcePath = Join-Path $site 'Program.cs'
    $source = @'
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LithoSharp;
using LithoSharp.Configuration;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Pages;
using LithoSharp.Quality;
using LithoSharp.Routing;

public sealed class FixtureFactory : ISiteFactory
{
    public async Task<SiteDefinition> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default)
    {
        var root = context.ProjectDirectory;
        if (File.Exists(Path.Combine(root, "wait.flag")))
        {
            var pidPath = Path.Combine(Directory.GetParent(root)!.FullName, "active-host.pid");
            var pendingPidPath = pidPath + "." + Environment.ProcessId + ".tmp";
            await File.WriteAllTextAsync(pendingPidPath, Environment.ProcessId.ToString(), cancellationToken);
            File.Move(pendingPidPath, pidPath, overwrite: true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        var entries = new List<ContentEntry<string, string>>();
        foreach (var id in new[] { "one", "two" })
        {
            var file = id + ".txt";
            var body = await File.ReadAllTextAsync(Path.Combine(root, file), cancellationToken);
            entries.Add(new(new ContentEntryId(id), file,
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body))), "Fixture page", body));
        }
        var collection = new ContentCollection<string, string>(new ContentCollectionId("fixture"), root, entries,
            entry => File.Exists(Path.Combine(root, "route-error.flag")) ? SiteRoute.ForDirectoryIndex("typed/one")
                : entry.Id.Value == "two" ? SiteRoute.ForFile("typed/two/index.html") : SiteRoute.ForDirectoryIndex("typed/one"),
            entry => new PageMetadata(entry.FrontMatter, "Fixture description", publishFrom: DateTimeOffset.UnixEpoch),
            transformationId: new ContentTransformationId("fixture:1"), isCacheable: true);
        return new SiteDefinition(new SiteSettings { Title = "Tool fixture", Description = "CLI integration", BaseUrl = "https://example.test/" }, [])
        {
            OutputDirectory = "../cli-output",
            Customization = new SiteCustomization { Template = new BlogSiteTemplate(), FaviconSourceDirectory = Path.Combine(root, "no-icons") },
            Options = new SiteGenerationOptions
            {
                BuildTimestamp = DateTimeOffset.FromUnixTimeSeconds(1700000000),
                BuildCacheDirectory = Path.Combine(root, ".lithosharp"),
                Quality = new SiteQualityOptions(),
                ContentCollections = [new SiteContentCollection<string, string>(collection, new FixtureLayout())
                    { RendererFingerprint = "fixture-layout:1", IsThreadSafe = true }],
                MaxDegreeOfParallelism = 2,
            },
        };
    }
}

public sealed class FixtureLayout : IPageLayout<ContentEntry<string, string>>
{
    public IHtmlContent Render(SitePage<ContentEntry<string, string>> page, PageRenderingContext context) =>
        new BlogPageLayout().Render(new SitePage<PageLayoutContent>(page.Id, page.Route,
            new PageLayoutContent(Html.UnsafeRaw("<h1>Fixture page</h1><p>layout-v1</p><p>"
                + Html.Encode(page.Content.Body) + "</p>")), page.Metadata), context);
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var definition = await new FixtureFactory().CreateAsync(new SiteFactoryContext(args[0]));
        try
        {
        var result = await new SiteGenerator().GenerateWithOptionsAsync(definition.Site, definition.Posts, args[1], true,
            definition.Customization, definition.Options, CancellationToken.None);
        await File.WriteAllTextAsync(args[2], JsonSerializer.Serialize(new
        {
            Diagnostics = result.QualityReport.Format(SiteDiagnosticFormat.Json),
            Paths = result.BuildPlan.Artifacts.Select(artifact => artifact.RelativeOutputPath).Order(StringComparer.Ordinal).ToArray(),
            Routes = result.Routes.Select(route => new { Output = route.RelativeOutputPath, Public = route.PublicPath })
                .OrderBy(route => route.Output, StringComparer.Ordinal).ToArray(),
        }));
        return 0;
        }
        catch (SiteRouteValidationException exception)
        {
            await File.WriteAllTextAsync(args[2], new SiteQualityReport(exception.Diagnostics).Format(SiteDiagnosticFormat.Json));
            return 1;
        }
        catch (SiteBuildPlanValidationException exception)
        {
            await File.WriteAllTextAsync(args[2], new SiteQualityReport(exception.Diagnostics).Format(SiteDiagnosticFormat.Json));
            return 1;
        }
    }
}
'@
    [IO.File]::WriteAllText($sourcePath, $source)
    [IO.File]::WriteAllText((Join-Path $site 'one.txt'), 'content-v1')
    [IO.File]::WriteAllText((Join-Path $site 'two.txt'), 'stable-content')
    $cliOutput = Join-Path $fixture 'cli-output'
    $directOutput = Join-Path $fixture 'direct-output'
    $directReportPath = Join-Path $fixture 'direct.json'
    $common = @($project, '-c', 'Release')

    Write-Host 'Checking build, direct-library equivalence, and inspection...'
    $build = Invoke-Dotnet -Arguments (@($ToolPath, 'build') + $common + @('--format', 'json')) | ConvertFrom-Json
    Assert-True $build.success 'CLI build did not succeed.'
    $fixtureDll = Join-Path $site "bin/Release/$Framework/ToolFixture.dll"
    $null = Invoke-Dotnet -Arguments @($fixtureDll, $site, $directOutput, $directReportPath)
    Assert-SiteEquivalence $cliOutput $directOutput 'CLI and direct-library'
    $direct = Get-Content -LiteralPath $directReportPath -Raw | ConvertFrom-Json
    $paths = @($build.buildPlan | ForEach-Object artifacts | ForEach-Object path | Sort-Object)
    Assert-True (($paths -join "`n") -ceq ($direct.Paths -join "`n")) 'CLI and library route/artifact paths differ.'
    $cliRoutes = @($build.buildPlan | ForEach-Object artifacts | ForEach-Object { "$($_.path)`t$($_.publicPath)" } | Sort-Object)
    $directRoutes = @($direct.Routes | ForEach-Object { "$($_.Output)`t$($_.Public)" } | Sort-Object)
    Assert-True (($cliRoutes -join "`n") -ceq ($directRoutes -join "`n")) 'CLI and direct-library public routes differ.'
    Assert-True ($cliRoutes -contains "typed/one/index.html`t/typed/one/" -and $cliRoutes -contains "typed/two/index.html`t/typed/two/index.html") 'Directory and file index routes were conflated.'
    Assert-True ($build.diagnosticsText -ceq $direct.Diagnostics) 'CLI and direct-library diagnostics differ.'
    Assert-True (($direct.Diagnostics | ConvertFrom-Json).diagnostics.Count -gt 0) 'Fixture did not exercise diagnostic output.'
    $inspect = Invoke-Dotnet -Arguments (@($ToolPath, 'inspect') + $common + @('--format', 'json')) | ConvertFrom-Json
    Assert-True ($inspect.buildReport.cacheHitCount -gt 0 -and $inspect.buildReport.cacheMissCount -eq 0) 'No-op inspect did not report actual cache hits.'
    Assert-True (@($inspect.buildPlan | ForEach-Object artifacts | Where-Object publicPath).Count -gt 0) 'Inspect omitted public routes.'

    Write-Host 'Checking diagnostic formats and nonpublishing check...'
    $beforeCheck = Get-Snapshot $cliOutput
    $cacheBeforeCheck = Get-Snapshot (Join-Path $site '.lithosharp')
    $text = Invoke-Dotnet -Arguments (@($ToolPath, 'check') + $common + @('--format', 'text'))
    Assert-True ($text -match 'LSQ009') 'Text check omitted fixture diagnostics.'
    $json = Invoke-Dotnet -Arguments (@($ToolPath, 'check') + $common + @('--format', 'json')) | ConvertFrom-Json
    Assert-True ($json.diagnostics.Count -gt 0) 'JSON check did not produce a diagnostic report.'
    $sarif = Invoke-Dotnet -Arguments (@($ToolPath, 'check') + $common + @('--format', 'sarif')) | ConvertFrom-Json
    Assert-True ($sarif.version -eq '2.1.0' -and $sarif.runs[0].results.Count -gt 0) 'SARIF check did not produce valid diagnostic results.'
    Assert-True ($build.schemaVersion -eq '1.0' -and $build.exitCode -eq 0) 'Build JSON omitted the stable envelope.'
    Assert-True ($build.diagnostics -is [array]) 'Build JSON omitted the structured diagnostic array.'
    Assert-True ($inspect.schemaVersion -eq '1.0' -and $inspect.exitCode -eq 0) 'Inspect JSON omitted the stable envelope.'
    Assert-True ($beforeCheck -ceq (Get-Snapshot $cliOutput)) 'Check changed published output.'
    Assert-True ($cacheBeforeCheck -ceq (Get-Snapshot (Join-Path $site '.lithosharp'))) 'Check changed the normal build cache.'

    Write-Host 'Checking original route diagnostics on failure...'
    $routeFlag = Join-Path $site 'route-error.flag'
    [IO.File]::WriteAllText($routeFlag, 'duplicate route')
    try {
        $routeDiagnostics = Invoke-Dotnet -Arguments (@($ToolPath, 'check') + $common + @('--format', 'json')) -ExpectedExit 1
        $null = Invoke-Dotnet -Arguments @($fixtureDll, $site, $directOutput, $directReportPath) -ExpectedExit 1
        Assert-True ($routeDiagnostics.Trim() -ceq (Get-Content -LiteralPath $directReportPath -Raw)) 'CLI dropped or changed library route diagnostics.'
        Assert-True (($routeDiagnostics | ConvertFrom-Json).diagnostics.Count -gt 0) 'Route collision returned no diagnostics.'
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
    foreach ($required in @('document-inspection', 'versioned-snapshot', 'serve-shutdown', 'source-route-lookup', 'preflight-static-inputs', 'preflight-trusted-catalog')) {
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
    Write-Host 'Checking machine-readable failures...'
    $usage = Invoke-Dotnet -Arguments @($ToolPath, 'build', '--format', 'json', '--bogus-option') -ExpectedExit 2 | ConvertFrom-Json
    Assert-True ($usage.schemaVersion -eq '1.0' -and $usage.success -eq $false -and $usage.exitCode -eq 2) 'JSON usage error omitted the stable envelope.'
    # Snapshot the 1.0 envelope: empty arrays and null fields keep their shape for old consumers.
    Assert-True ($usage.diagnostics -is [array] -and $usage.diagnostics.Count -eq 0) 'Failure envelope changed the empty diagnostics array.'
    Assert-True ($null -eq $usage.buildReport -and $null -eq $usage.outputDirectory -and $null -eq $usage.diagnosticsText) 'Failure envelope changed its null fields.'
    Assert-True (![string]::IsNullOrWhiteSpace($usage.error)) 'Failure envelope omitted the error message.'
    Assert-True ($usage.generatedFiles -is [array] -and $usage.generatedFiles.Count -eq 0) 'Failure envelope changed the empty generatedFiles array.'
    Assert-True ($usage.removedFiles -is [array] -and $usage.removedFiles.Count -eq 0 -and $usage.ignoredPaths.Count -eq 0) 'Failure envelope changed the empty removedFiles/ignoredPaths arrays.'
    Assert-True ($usage.buildPlan -is [array] -and $usage.buildPlan.Count -eq 0 -and $usage.extensions.Count -eq 0) 'Failure envelope changed the empty buildPlan/extensions arrays.'
    $migrateUsage = Invoke-Dotnet -Arguments @($ToolPath, 'migrate', 'docusaurus') -ExpectedExit 2 | ConvertFrom-Json
    Assert-True ($migrateUsage.schemaVersion -eq '1.0' -and $migrateUsage.success -eq $false -and $migrateUsage.exitCode -eq 2) 'Migrate usage error omitted the stable envelope.'
        Assert-True ($beforeCheck -ceq (Get-Snapshot $cliOutput)) 'Failed route validation changed published output.'
    }
    finally { Remove-Item -LiteralPath $routeFlag }

    Write-Host 'Checking ownership-aware clean...'
    $modified = Join-Path $cliOutput 'typed/one/index.html'
    [IO.File]::AppendAllText($modified, '<!-- user modification -->')
    $modifiedHash = (Get-FileHash -LiteralPath $modified).Hash
    $unowned = Join-Path $cliOutput 'user.txt'
    [IO.File]::WriteAllText($unowned, 'preserve user file')
    $clean = Invoke-Dotnet -Arguments (@($ToolPath, 'clean') + $common + @('--format', 'json')) | ConvertFrom-Json
    Assert-True ($clean.success -and $clean.removedFiles.Count -gt 0) 'Clean did not remove unchanged owned artifacts.'
    Assert-True ((Test-Path -LiteralPath $modified) -and (Get-FileHash -LiteralPath $modified).Hash -eq $modifiedHash) 'Clean removed or changed a modified owned file.'
    Assert-True ((Get-Content -LiteralPath $unowned -Raw) -eq 'preserve user file') 'Clean removed an unowned file.'
    Assert-True (!(Test-Path -LiteralPath (Join-Path $cliOutput 'index.html'))) 'Clean kept an unchanged owned page.'

    # A separate hidden console permits a real Windows Ctrl+C without interrupting this test runner.
    $controllerPath = Join-Path $fixture 'serve-controller.ps1'
    [IO.File]::WriteAllText($controllerPath, @'
param([string] $Mode, [string] $Tool, [string] $Project, [string] $Output, [string] $PidFile, [int] $Port, [int] $SignalPid, [string] $Format)
$ErrorActionPreference = 'Stop'
if ($IsWindows) {
    Add-Type -TypeDefinition @"
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class ToolTestConsole {
    private delegate bool Handler(uint signal);
    private static readonly Handler Ignore = signal => true;
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool AllocConsole();
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool GenerateConsoleCtrlEvent(uint signal, uint group);
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool SetConsoleCtrlHandler(Handler handler, bool add);
    [DllImport("kernel32.dll")] private static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    public static void Create() {
        FreeConsole();
        if (!AllocConsole()) throw new Win32Exception(Marshal.GetLastWin32Error());
        ShowWindow(GetConsoleWindow(), 0);
        SetConsoleCtrlHandler(Ignore, true);
    }
    public static void Signal(int processId) {
        FreeConsole();
        if (!AttachConsole((uint)processId)) throw new Win32Exception(Marshal.GetLastWin32Error());
        SetConsoleCtrlHandler(Ignore, true);
        if (!GenerateConsoleCtrlEvent(0, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        System.Threading.Thread.Sleep(300);
        FreeConsole();
    }
}
"@
}
if ($Mode -eq 'signal') {
    if ($IsWindows) { [ToolTestConsole]::Signal($SignalPid) }
    else {
        $signalStart = [Diagnostics.ProcessStartInfo]::new('kill')
        $signalStart.UseShellExecute = $false
        foreach ($argument in @('-INT', $SignalPid.ToString())) { $signalStart.ArgumentList.Add($argument) }
        $signal = [Diagnostics.Process]::Start($signalStart)
        $signal.WaitForExit()
        exit $signal.ExitCode
    }
    exit 0
}
if ($IsWindows) { [ToolTestConsole]::Create() }
$start = [Diagnostics.ProcessStartInfo]::new('dotnet')
$start.UseShellExecute = $false
$start.CreateNoWindow = !$IsWindows
$start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
foreach ($argument in @($Tool, 'serve', $Project, '-c', 'Release', '-o', $Output, '--port', $Port.ToString())) { $start.ArgumentList.Add($argument) }
if ($Format) { $start.ArgumentList.Add('--format'); $start.ArgumentList.Add($Format) }
$server = [Diagnostics.Process]::Start($start)
[IO.File]::WriteAllText($PidFile, $server.Id.ToString())
$stdout = $server.StandardOutput.ReadToEndAsync()
$stderr = $server.StandardError.ReadToEndAsync()
try {
    $server.WaitForExit()
    [Console]::Out.Write($stdout.GetAwaiter().GetResult())
    [Console]::Error.Write($stderr.GetAwaiter().GetResult())
    exit $server.ExitCode
}
finally {
    if (!$server.HasExited) { $server.Kill($true); $server.WaitForExit() }
    $server.Dispose()
}
'@)
    Write-Host 'Checking serve, rebuilds, diagnostics, traversal, and cancellation...'
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $listener.Stop()
    $url = "http://127.0.0.1:$port"
    $serverOutput = Join-Path $site 'server-output'
    $serverPidPath = Join-Path $fixture 'server.pid'
    $pwsh = (Get-Process -Id $PID).Path
    $server = Start-TestProcess $pwsh @('-NoProfile', '-File', $controllerPath, '-Mode', 'serve', '-Tool', $ToolPath,
        '-Project', $project, '-Output', $serverOutput, '-PidFile', $serverPidPath, '-Port', $port.ToString(), '-Format', 'json') 'serve'
    Wait-Until {
        if ($server.Process.HasExited) { throw "Serve exited before listening: $($server.Error.GetAwaiter().GetResult())" }
        try { return (Get-Http "$url/typed/one/").StatusCode -eq 200 } catch { return $false }
    } 'serve startup'
    $html = (Get-Http "$url/typed/one/").Content
    Assert-True ($html.Contains('src="/_lithosharp/reload.js"') -and $html.Contains('layout-v1')) 'Serve omitted HTML reload injection or custom layout.'
    $reloadClient = Get-Http "$url/_lithosharp/reload.js"
    Assert-True ($reloadClient.StatusCode -eq 200 -and $reloadClient.Content.Contains("EventSource('/_lithosharp/reload')")) 'Serve omitted the external reload client.'
    Assert-True (!(Get-Content -LiteralPath (Join-Path $serverOutput 'typed/one/index.html') -Raw).Contains('EventSource(')) 'Serve persisted its injected client into production output.'

    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false
    $http = [Net.Http.HttpClient]::new($handler)
    $http.Timeout = [Threading.Timeout]::InfiniteTimeSpan
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, "$url/_lithosharp/reload")
    $connect = $http.SendAsync($request, [Net.Http.HttpCompletionOption]::ResponseHeadersRead)
    Assert-True ($connect.Wait(10000)) 'SSE endpoint did not send headers.'
    $sseResponse = $connect.GetAwaiter().GetResult()
    Assert-True ([int]$sseResponse.StatusCode -eq 200) 'SSE connection failed.'
    $sseReader = [IO.StreamReader]::new($sseResponse.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
    $beforeContentEdit = $null
    Wait-Until {
        try {
            $script:beforeContentEdit = (Get-Http "$url/_lithosharp/watch-barrier" -Method 'Post').Content | ConvertFrom-Json
            return $beforeContentEdit.success
        } catch { return $false }
    } 'completed generation before content edit'
    [IO.File]::WriteAllText((Join-Path $site 'one.txt'), 'content-v2')
    Wait-Sse 'reload'
    $completedContentState = $null
    Wait-Until {
        try {
            $before = (Get-Http "$url/_lithosharp/watch-barrier" -Method 'Post').Content | ConvertFrom-Json
            $observed = (Get-Http "$url/_lithosharp/diagnostics").Content | ConvertFrom-Json
            $observedHtml = (Get-Http "$url/typed/one/").Content
            $after = (Get-Http "$url/_lithosharp/watch-barrier" -Method 'Post').Content | ConvertFrom-Json
        } catch { return $false }
        if (!(Test-CompletedContentGeneration $beforeContentEdit $before $observed $observedHtml $after 'content-v2')) { return $false }
        $script:completedContentState = $observed
        return $true
    } 'content HTML and counts from the same completed generation'
    $state = $completedContentState
    Assert-True ($state.success -and $state.buildReport.cacheHitCount -gt 0 -and $state.buildReport.cacheMissCount -gt 0) 'Content rebuild did not expose incremental hit/miss counts.'

    $source = $source.Replace('layout-v1', 'layout-v2')
    [IO.File]::WriteAllText($sourcePath, $source)
    Wait-Sse 'reload'
    Wait-Until { (Get-Http "$url/typed/one/").Content.Contains('layout-v2') } 'C# layout rebuild'
    $beforeError = Get-Snapshot $serverOutput
    $compileFailureWatch = [Diagnostics.Stopwatch]::StartNew()
    [IO.File]::WriteAllText($sourcePath, $source + "`nthis is invalid C#;`n")
    Wait-Sse 'error'
    $compileFailureWatch.Stop()
    $state = (Get-Http "$url/_lithosharp/diagnostics").Content | ConvertFrom-Json
    Assert-True (!$state.success -and ![string]::IsNullOrWhiteSpace($state.error)) 'Compile error did not reach diagnostics endpoint.'
    Assert-True ($beforeError -ceq (Get-Snapshot $serverOutput)) 'Compile failure changed the previous output.'
    Assert-True ((Get-Http "$url/typed/one/").Content.Contains('layout-v2')) 'Serve lost the last successful page after compile failure.'

    # Keep this output inside the watched project: a failure must retain its exclusion.
    # Observe the event stream for twice the measured failed-build latency, rather than sleeping blindly.
    $probeResponse = $null
    $probeReader = $null
    $probeRead = $null
    try {
        $probeRequest = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, "$url/_lithosharp/reload")
        $probeConnect = $http.SendAsync($probeRequest, [Net.Http.HttpCompletionOption]::ResponseHeadersRead)
        Assert-True ($probeConnect.Wait(10000)) 'Ignore-path probe could not connect to SSE.'
        $probeResponse = $probeConnect.GetAwaiter().GetResult()
        $probeReader = [IO.StreamReader]::new($probeResponse.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
        foreach ($expected in @(': connected', '')) {
            $line = $probeReader.ReadLineAsync()
            Assert-True ($line.Wait(10000) -and $line.GetAwaiter().GetResult() -ceq $expected) 'Unexpected SSE connection preamble.'
        }
        $probeRead = $probeReader.ReadLineAsync()
        [IO.File]::WriteAllText((Join-Path $serverOutput 'unowned-watch-probe.txt'), 'Output changes remain ignored after a failed build.')
        $quietMilliseconds = [int][Math]::Min($TimeoutSeconds * 1000, [Math]::Max(2000, $compileFailureWatch.Elapsed.TotalMilliseconds * 2 + 500))
        Assert-True (!$probeRead.Wait($quietMilliseconds)) 'Writing ignored output after a compile failure caused another rebuild/SSE event.'
    }
    finally {
        if ($probeReader) { $probeReader.Dispose() }
        if ($probeResponse) { $probeResponse.Dispose() }
        if ($probeRead -and $probeRead.IsFaulted) { $null = $probeRead.Exception }
    }
    [IO.File]::WriteAllText($sourcePath, $source)
    Wait-Sse 'reload'

    $outside = Join-Path $fixture 'outside'
    $null = New-Item -ItemType Directory -Path $outside
    [IO.File]::WriteAllText((Join-Path $outside 'secret.txt'), 'OUTSIDE_TOOL_TEST_SECRET')
    foreach ($path in @('/%2e%2e%2foutside%2fsecret.txt', '/..%5coutside%5csecret.txt')) {
        $response = Get-Http ($url + $path)
        Assert-True ($response.StatusCode -ne 200 -and !$response.Content.Contains('OUTSIDE_TOOL_TEST_SECRET')) "Traversal was served: $path"
    }
    $link = Join-Path $serverOutput 'outside-link'
    $null = New-Item -ItemType $(if ($IsWindows) { 'Junction' } else { 'SymbolicLink' }) -Path $link -Target $outside
    try {
        $response = Get-Http "$url/outside-link/secret.txt"
        Assert-True ($response.StatusCode -eq 404 -and !$response.Content.Contains('OUTSIDE_TOOL_TEST_SECRET')) 'Serve followed an outside directory link.'
    }
    finally { Remove-Item -LiteralPath $link -Force }

    # Hold an actual factory subprocess open so cancellation must terminate a child as well.
    [IO.File]::WriteAllText((Join-Path $site 'wait.flag'), 'wait')
    $childPidPath = Join-Path $fixture 'active-host.pid'
    Wait-Until { Test-Path -LiteralPath $childPidPath } 'waiting factory child'
    $hostPid = [int](Get-Content -LiteralPath $childPidPath -Raw)
    $factoryChild = Get-Process -Id $hostPid -ErrorAction SilentlyContinue
    Assert-True ($null -ne $factoryChild) 'The cancellation fixture child was not running.'
    $null = $factoryChild.Handle # Bind the original live process before sending Ctrl+C.
    Assert-True (!$factoryChild.HasExited) 'The cancellation fixture child exited before Ctrl+C.'
    $toolPid = [int](Get-Content -LiteralPath $serverPidPath -Raw)
    if ($SkipCancellation) {
        # Some non-interactive hosts cannot deliver a console Ctrl+C; the structured shutdown
        # path arrives with V110-13 and CI keeps running this check without the switch.
        Write-Host 'Skipping the console-signal cancellation check (-SkipCancellation).'
        Stop-TestProcess $server
    }
    else {
        $signal = Start-TestProcess $pwsh @('-NoProfile', '-File', $controllerPath, '-Mode', 'signal', '-SignalPid', $toolPid.ToString()) 'cancel'
        $null = Complete-TestProcess $signal
        $null = Complete-TestProcess $server @(0, 130)
    }
    Wait-Until { $factoryChild.HasExited } 'factory child termination'
    Assert-True ($null -eq (Get-Process -Id $toolPid -ErrorAction SilentlyContinue)) 'Serve process remained alive after cancellation.'
    Remove-Item -LiteralPath (Join-Path $site 'wait.flag') -ErrorAction SilentlyContinue
    if ($sseReader) { $sseReader.Dispose(); $sseReader = $null }
    if ($sseResponse) { $sseResponse.Dispose(); $sseResponse = $null }
    if ($http) { $http.Dispose(); $http = $null }

    # Port conflict must report structured startup-failed without regex parsing.
    $conflictListener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $conflictListener.Start()
    $conflictPort = $conflictListener.LocalEndpoint.Port
    try {
        $conflictOut = Invoke-Dotnet -Arguments @($ToolPath, 'serve', $project, '-c', 'Release', '-o', (Join-Path $site 'conflict-output'), '--port', $conflictPort.ToString(), '--format', 'json') -ExpectedExit 1
        $conflictLines = @($conflictOut -split "`r?`n" | Where-Object { ![string]::IsNullOrWhiteSpace($_) })
        Assert-True ($conflictLines.Count -eq 1) 'Port conflict did not emit a single machine event.'
        $conflictEvent = $conflictLines[0] | ConvertFrom-Json
        Assert-True ($conflictEvent.event -eq 'startup-failed' -and $conflictEvent.schemaVersion -eq '1.0' -and $conflictEvent.success -eq $false) 'Port conflict omitted structured startup-failed.'
    } finally { $conflictListener.Stop() }
    # Initial build failure must report structured startup-failed.
    $oneBackup = Get-Content -LiteralPath (Join-Path $site 'one.txt') -Raw
    Remove-Item -LiteralPath (Join-Path $site 'one.txt')
    try {
        $failOut = Invoke-Dotnet -Arguments @($ToolPath, 'serve', $project, '-c', 'Release', '-o', (Join-Path $site 'fail-output'), '--port', '0', '--format', 'json') -ExpectedExit 1
        $failEvent = ($failOut -split "`r?`n" | Where-Object { ![string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1) | ConvertFrom-Json
        Assert-True ($failEvent.event -eq 'startup-failed' -and $failEvent.schemaVersion -eq '1.0') 'Initial build failure omitted structured startup-failed.'
    } finally { [IO.File]::WriteAllText((Join-Path $site 'one.txt'), $oneBackup) }
    # Graceful Ctrl+C must emit startup and shutdown JSON and leave no server/worker behind.
    if ($SkipCancellation) {
        Write-Host 'Skipping the machine console-signal shutdown check (-SkipCancellation).'
    }
    else {
    $gmListener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $gmListener.Start()
    $gmPort = $gmListener.LocalEndpoint.Port
    $gmListener.Stop()
    $gmUrl = "http://127.0.0.1:$gmPort"
    $gmOutput = Join-Path $site 'server-grace-output'
    $gmPidFile = Join-Path $fixture 'grace-machine.pid'
    $gmServer = Start-TestProcess $pwsh @('-NoProfile', '-File', $controllerPath, '-Mode', 'serve', '-Tool', $ToolPath,
        '-Project', $project, '-Output', $gmOutput, '-PidFile', $gmPidFile, '-Port', $gmPort.ToString(), '-Format', 'json') 'serve-machine'
    Wait-Until {
        if ($gmServer.Process.HasExited) { throw "Machine serve exited before listening." }
        try { return (Get-Http "$gmUrl/typed/one/").StatusCode -eq 200 } catch { return $false }
    } 'machine graceful startup'
    $gmToolPid = [int](Get-Content -LiteralPath $gmPidFile -Raw)
    $gmSignal = Start-TestProcess $pwsh @('-NoProfile', '-File', $controllerPath, '-Mode', 'signal', '-SignalPid', $gmToolPid.ToString()) 'cancel-machine'
    $null = Complete-TestProcess $gmSignal
    $gmStdout = Complete-TestProcess $gmServer @(0, 130)
    $gmLines = @($gmStdout -split "`r?`n" | Where-Object { ![string]::IsNullOrWhiteSpace($_) -and !$_.StartsWith('WARNING:') })
    # Controller forwards only the serve stdout; every line must be a machine event.
    foreach ($line in $gmLines) { try { $null = $line | ConvertFrom-Json } catch { throw "Graceful machine stdout was not pure JSON Lines: $line" } }
    $gmParsed = @($gmLines | ForEach-Object { $_ | ConvertFrom-Json })
    Assert-True (($gmParsed | Where-Object { $_.event -eq 'startup' }).Count -eq 1) 'Graceful machine run omitted startup.'
    Assert-True (($gmParsed | Where-Object { $_.event -eq 'shutdown' }).Count -eq 1) 'Graceful machine run omitted shutdown.'
    $gmStartup = $gmParsed | Where-Object { $_.event -eq 'startup' } | Select-Object -First 1
    Assert-True ($gmStartup.url -eq $gmUrl -and $gmStartup.actualPort -eq $gmPort) 'Graceful machine startup URL did not match selected port.'
    Assert-True ($null -eq (Get-Process -Id $gmToolPid -ErrorAction SilentlyContinue)) 'Machine serve remained alive after cancellation.'
    }
    $passed = $true
    $cancellationNote = if ($SkipCancellation) { ' (console-signal cancellation skipped).' } else { ', cancellation.' }
    Write-Host "Tool integration passed: build/library equivalence, cache inspection, check formats, clean ownership, serve rebuilds, path safety, and machine control contract$cancellationNote"
}
finally {
    if ($sseReader) { $sseReader.Dispose() }
    if ($sseResponse) { $sseResponse.Dispose() }
    if ($http) { $http.Dispose() }
    if ($factoryChild) { $factoryChild.Dispose() }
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
