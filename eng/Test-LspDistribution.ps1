[CmdletBinding()]
param(
    [string] $Output,
    [string] $PublishDirectory,
    [switch] $SkipPublish,
    [string] $DotnetPath = 'dotnet',
    [ValidateSet(10, 11)] [int] $ExpectedRuntimeMajor
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (!$Output) { $Output = Join-Path $repo '.tmp/lsp-distribution' }
$Output = [IO.Path]::GetFullPath($Output)

function Fail([string] $Message) { throw "LSP distribution check failed: $Message" }

$publishDir = if ($PublishDirectory) { [IO.Path]::GetFullPath($PublishDirectory) } else { Join-Path $Output 'server' }
if ($PublishDirectory -and !$SkipPublish) { Fail '-PublishDirectory requires -SkipPublish; existing staged files are read-only inputs.' }
if ($PublishDirectory -and !(Test-Path -LiteralPath $publishDir -PathType Container)) { Fail 'supplied PublishDirectory does not exist.' }
$null = New-Item -ItemType Directory -Force -Path $Output
$rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
if (!$SkipPublish) {
    $project = Join-Path $repo 'src/LithoSharp.LanguageServer/LithoSharp.LanguageServer.csproj'
    & dotnet publish $project -c Release --framework net11.0 --runtime $rid -p:NuGetLockFilePath=obj/lsp-publish.lock.json -o $publishDir
    if ($LASTEXITCODE -ne 0) { Fail "dotnet publish failed with exit $LASTEXITCODE." }
}

$entry = if ($IsWindows) { 'LithoSharp.LanguageServer.exe' } else { 'LithoSharp.LanguageServer' }
$native = Join-Path $publishDir $entry
$dll = Join-Path $publishDir 'LithoSharp.Tool.dll'
$managed = [bool]$ExpectedRuntimeMajor
if ($managed) {
    foreach ($required in @('LithoSharp.Tool.dll', 'LithoSharp.Tool.deps.json', 'LithoSharp.Tool.runtimeconfig.json', 'LithoSharp.dll', 'LithoSharp.Mdx.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $publishDir $required) -PathType Leaf)) { Fail "missing '$required'." }
    }
    $runtimeOptions = (Get-Content -LiteralPath (Join-Path $publishDir 'LithoSharp.Tool.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions
    if ($runtimeOptions.tfm -cne "net$ExpectedRuntimeMajor.0") { Fail 'unexpected CLI framework.' }
} else {
    if (!(Test-Path -LiteralPath $native -PathType Leaf)) { Fail "Missing NativeAOT entry point '$native'." }
    if (Test-Path -LiteralPath (Join-Path $publishDir 'LithoSharp.LanguageServer.dll')) { Fail 'native server depends on a separate managed entry point.' }
    $runtimeOptions = $null
}
$inputs = @($publishDir)
if (!$managed) {
    $build = Join-Path $repo "src/LithoSharp.LanguageServer/bin/Release/net11.0/$rid"
    $inputs += @('LithoSharp.LanguageServer.deps.json', 'LithoSharp.LanguageServer.dll', 'LithoSharp.dll', 'LithoSharp.Mdx.dll', 'Syntamark.dll') |
        ForEach-Object { Join-Path $build $_ }
}
& (Join-Path $PSScriptRoot 'Test-DependencyZero.ps1') -Paths $inputs -Output (Join-Path $Output 'dependency-zero.json')
foreach ($name in @('Syntamark.LICENSE.txt', 'THIRD-PARTY-NOTICES.md')) {
    $published = Join-Path $publishDir "licenses/$name"
    if (!(Test-Path -LiteralPath $published -PathType Leaf)) { Fail "published server is missing redistribution notice '$name'." }
    $source = if ($name -eq 'THIRD-PARTY-NOTICES.md') { Join-Path $repo $name } else { Join-Path $repo "licenses/$name" }
    if ((Get-FileHash -LiteralPath $published).Hash -cne (Get-FileHash -LiteralPath $source).Hash) {
        Fail "published redistribution notice differs from upstream source '$name'."
    }
}
if (Test-Path -LiteralPath (Join-Path $publishDir 'worker/node_modules')) {
    Fail 'published worker must not bundle restored node_modules.'
}
$files = @(Get-ChildItem -LiteralPath $publishDir -Recurse -File -Force | Sort-Object FullName | ForEach-Object {
    [ordered]@{
        path = [IO.Path]::GetRelativePath($publishDir, $_.FullName).Replace('\', '/')
        bytes = $_.Length
        sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
})

function New-LspSession([string] $ServerDll, [string] $HostTrace) {
    $start = [Diagnostics.ProcessStartInfo]::new($(if ($managed) { $DotnetPath } else { $native }))
    $start.WorkingDirectory = $repo
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    if ($managed) {
        $start.ArgumentList.Add($ServerDll)
        $start.ArgumentList.Add('lsp')
    }
    if ($HostTrace) {
        foreach ($name in @($start.Environment.Keys)) {
            if ($name -match '^(DOTNET_ROLL_FORWARD|DOTNET_HOST_TRACE|COREHOST_TRACE)') {
                $null = $start.Environment.Remove($name)
            }
        }
        $start.Environment['DOTNET_HOST_TRACE'] = '1'
        $start.Environment['DOTNET_HOST_TRACEFILE'] = $HostTrace
    }
    $process = [Diagnostics.Process]::Start($start)
    return [ordered]@{
        process = $process
        stderr = $process.StandardError.ReadToEndAsync()
        stderrTail = ''
        shutdown = $false
        shutdownFailure = ''
        sequence = 1
        buffer = [Collections.Generic.List[byte]]::new()
    }
}

function Send-Lsp($Session, $Message) {
    $json = ($Message | ConvertTo-Json -Depth 12 -Compress)
    $bytes = [Text.Encoding]::UTF8.GetBytes($json)
    $header = [Text.Encoding]::ASCII.GetBytes("Content-Length: $($bytes.Length)`r`n`r`n")
    $stdin = $Session.process.StandardInput.BaseStream
    $stdin.Write($header, 0, $header.Length)
    $stdin.Write($bytes, 0, $bytes.Length)
    $stdin.Flush()
}

function Read-StreamBytes($Stream, [int] $Count, [DateTime] $Deadline, [Collections.Generic.List[byte]] $Sink) {
    # BaseStream disallows ReadTimeout; async reads with an explicit wait bound it instead.
    # ReadAsync returns as soon as any bytes arrive: only the read prefix is valid.
    # Bytes go straight into the sink because PowerShell enumerates function
    # return values, which would shred a byte array into boxed elements.
    $chunk = New-Object byte[] $Count
    $offset = 0
    while ($offset -lt $Count) {
        $remaining = [int]($Deadline - [DateTime]::UtcNow).TotalMilliseconds
        if ($remaining -le 0) { throw 'Timed out waiting for LSP message bytes.' }
        $task = $Stream.ReadAsync($chunk, $offset, $Count - $offset)
        if (!$task.Wait($remaining)) { throw 'Timed out waiting for LSP message bytes.' }
        if ($task.Result -eq 0) {
            if ($offset -eq 0) { throw 'LSP server closed stdout.' }
            break
        }
        $offset += $task.Result
        if ($offset -ge 4) { break }
    }
    for ($index = 0; $index -lt $offset; $index++) {
        $null = $Sink.Add($chunk[$index])
    }
}

function Read-LspMessage($Session, [int] $TimeoutMs) {
    $stream = $Session.process.StandardOutput.BaseStream
    $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    for (;;) {
        if ($Session.buffer.Count -ge 4) {
            $text = [Text.Encoding]::ASCII.GetString($Session.buffer.ToArray())
            $end = $text.IndexOf("`r`n`r`n")
            if ($end -ge 0) {
                $header = $text.Substring(0, $end)
                $length = [int]([regex]::Match($header, 'Content-Length:\s*(\d+)').Groups[1].Value)
                $total = $end + 4 + $length
                while ($Session.buffer.Count -lt $total) {
                    $null = Read-StreamBytes $stream ($total - $Session.buffer.Count) $deadline $Session.buffer
                }
                $body = $Session.buffer.GetRange($end + 4, $length).ToArray()
                $Session.buffer.RemoveRange(0, $total)
                return ([Text.Encoding]::UTF8.GetString($body) | ConvertFrom-Json -AsHashtable)
            }
        }
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Timed out waiting for LSP message header.' }
        $null = Read-StreamBytes $stream 4096 $deadline $Session.buffer
    }
}

function Wait-Publish($Session, [string] $Uri, [int] $TimeoutMs) {
    $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    for (;;) {
        $remaining = [int]($deadline - [DateTime]::UtcNow).TotalMilliseconds
        if ($remaining -le 0) { throw "Timed out waiting for diagnostics of $Uri." }
        $message = Read-LspMessage $Session $remaining
        if ($message.method -ceq 'textDocument/publishDiagnostics' -and $message.params.uri -ceq $Uri) {
            return $message.params
        }
    }
}

function Stop-Lsp($Session) {
    try {
        $id = "shutdown-$($Session.sequence)"
        $Session.sequence++
        Send-Lsp $Session @{ jsonrpc = '2.0'; id = $id; method = 'shutdown'; params = $null }
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        do {
            $remaining = [int]($deadline - [DateTime]::UtcNow).TotalMilliseconds
            if ($remaining -le 0) { throw 'Timed out waiting for the shutdown response.' }
            $response = Read-LspMessage $Session $remaining
        } until ($response['id'] -ceq $id)
        if (!$response.Contains('result') -or $null -ne $response.result) { throw 'Unexpected shutdown result.' }
        Send-Lsp $Session @{ jsonrpc = '2.0'; method = 'exit'; params = $null }
        if (!$Session.process.WaitForExit(10000)) { throw 'Timed out waiting for server exit.' }
        if ($Session.process.ExitCode -ne 0) { throw "Server exited with code $($Session.process.ExitCode)." }
        $Session.shutdown = $true
    }
    catch {
        $Session.shutdownFailure = $_.Exception.Message
        try { $Session.process.Kill($true) } catch { }
    }
    finally {
        try { if ($Session.stderr.Wait(10000)) { $Session.stderrTail = $Session.stderr.Result } } catch { }
        $Session.process.Dispose()
    }
}

$smokeResults = [ordered]@{}
function Invoke-Smoke([string] $Name, [string] $WorkerDirectory, [scriptblock] $Probe, [string] $NodeExecutable) {
    $hostTrace = if ($ExpectedRuntimeMajor) { Join-Path $Output "$Name.host.log" }
    $session = New-LspSession $dll $hostTrace
    try {
        $id = "init-$($session.sequence)"
        $session.sequence++
        $initializationOptions = @{}
        if ($WorkerDirectory) { $initializationOptions.workerDirectory = $WorkerDirectory }
        if ($NodeExecutable) { $initializationOptions.nodeExecutable = $NodeExecutable }
        Send-Lsp $session @{
            jsonrpc = '2.0'; id = $id; method = 'initialize'
            params = @{
                processId = $null; capabilities = @{}
                initializationOptions = $initializationOptions
            }
        }
        $response = Read-LspMessage $session 60000
        if ($response.id -cne $id -or $null -eq $response.result -or $null -eq $response.result.capabilities) {
            Fail "$Name`: initialize response has no capabilities."
        }
        if ([string]$response.result.serverInfo.name -cne 'lithosharp') {
            Fail "$Name`: unexpected serverInfo name."
        }
        if ($response.result.capabilities.textDocumentSync.change -ne 2) { Fail 'expected incremental document synchronization.' }
        Send-Lsp $session @{ jsonrpc = '2.0'; method = 'initialized'; params = @{} }
        $diagnostics = & $Probe $session
    }
    finally {
        Stop-Lsp $session
        [IO.File]::WriteAllText((Join-Path $Output "$Name.stderr.log"), $session.stderrTail)
    }
    if (!$session.shutdown) { Fail "$Name shutdown: $($session.shutdownFailure)" }
    $selectedRuntime = $null
    if ($hostTrace) {
        $trace = Get-Content -LiteralPath $hostTrace -Raw
        $selectedRuntime = [regex]::Match($trace, 'Chose FX version \[([^\r\n]+)\]').Groups[1].Value
        $sharedRuntime = Join-Path (Split-Path -Parent $DotnetPath) 'shared/Microsoft.NETCore.App'
        if (!$selectedRuntime -or (Split-Path -Leaf $selectedRuntime) -notmatch "^$ExpectedRuntimeMajor\." -or
            [IO.Path]::GetFullPath((Split-Path -Parent $selectedRuntime)) -ne [IO.Path]::GetFullPath($sharedRuntime)) {
            Fail "$Name expected .NET $ExpectedRuntimeMajor from '$sharedRuntime'. See '$hostTrace'."
        }
    }
    $smokeResults[$Name] = [ordered]@{ serverInfo = $response.result.serverInfo; markdownDiagnostics = @($diagnostics); shutdown = $session.shutdown; runtime = $selectedRuntime; hostTrace = $hostTrace }
    if ($Name -like 'mdx-without-*' -and $session.stderrTail -notmatch 'MDX analysis unavailable') {
        Fail "$Name`: no degradation explanation was written to stderr."
    }
    Write-Host "$Name`: passed."
}

$markdownDoc = "---`ntitle: Smoke`n---`nSee [^missing] here.`n"
$mdxDoc = "---`ntitle: Smoke`n---`nimport Counter from './Counter.jsx';`n`n<Counter />`n"

# 1. Full stack: Markdown diagnostics arrive with their original IDs.
Invoke-Smoke 'markdown-with-node' (Join-Path $publishDir 'worker') {
    param($session)
    Send-Lsp $session @{ jsonrpc = '2.0'; method = 'textDocument/didOpen'; params = @{
        textDocument = @{ uri = 'file:///smoke/note.md'; languageId = 'markdown'; version = 1; text = $markdownDoc } } }
    $published = Wait-Publish $session 'file:///smoke/note.md' 60000
    if (@($published.diagnostics | Where-Object { $_.code -ceq 'LIT001' }).Count -ne 1) {
        Fail "markdown diagnostics did not carry exactly one LIT001."
    }
    Send-Lsp $session @{ jsonrpc = '2.0'; method = 'textDocument/didChange'; params = @{
        textDocument = @{ uri = 'file:///smoke/note.md'; version = 2 }
        contentChanges = @(@{ range = @{ start = @{ line = 3; character = 4 }; end = @{ line = 3; character = 14 } }; text = 'fixed' }) } }
    $changed = Wait-Publish $session 'file:///smoke/note.md' 60000
    if ($changed.version -ne 2 -or $changed.diagnostics.Count -ne 0) { Fail 'ranged edit did not clear the resolved warning.' }
    $published.diagnostics.code
}

# 2. Node absent: the server stays alive and explains instead of crashing.
$missingNode = Join-Path $Output ('absent-node-' + [Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $missingNode) { Fail 'missing-node fixture unexpectedly exists.' }
Invoke-Smoke 'mdx-without-node' (Join-Path $publishDir 'worker') {
    param($session)
    Send-Lsp $session @{ jsonrpc = '2.0'; method = 'textDocument/didOpen'; params = @{
        textDocument = @{ uri = 'file:///smoke/widget.mdx'; languageId = 'mdx'; version = 1; text = $mdxDoc } } }
    $published = Wait-Publish $session 'file:///smoke/widget.mdx' 120000
    if (@($published.diagnostics).Count -ne 0) {
        Fail 'MDX without node must publish no fabricated diagnostics.'
    }
    # Still alive: Markdown analysis answers afterwards.
    Send-Lsp $session @{ jsonrpc = '2.0'; method = 'textDocument/didOpen'; params = @{
        textDocument = @{ uri = 'file:///smoke/after.md'; languageId = 'markdown'; version = 1; text = $markdownDoc } } }
    $later = Wait-Publish $session 'file:///smoke/after.md' 60000
    if (@($later.diagnostics | Where-Object { $_.code -ceq 'LIT001' }).Count -ne 1) {
        Fail 'server did not stay usable after node-less MDX analysis.'
    }
    $later.diagnostics.code
} -NodeExecutable $missingNode

# 3. Worker dependencies missing: same graceful degradation, Markdown unaffected.
$emptyWorker = Join-Path $Output 'empty-worker'
$null = New-Item -ItemType Directory -Force -Path $emptyWorker
Invoke-Smoke 'mdx-without-worker-deps' $emptyWorker {
    param($session)
    Send-Lsp $session @{ jsonrpc = '2.0'; method = 'textDocument/didOpen'; params = @{
        textDocument = @{ uri = 'file:///smoke/bare.mdx'; languageId = 'mdx'; version = 1; text = $mdxDoc } } }
    $published = Wait-Publish $session 'file:///smoke/bare.mdx' 120000
    if (@($published.diagnostics).Count -ne 0) {
        Fail 'MDX without worker dependencies must publish no fabricated diagnostics.'
    }
    Send-Lsp $session @{ jsonrpc = '2.0'; method = 'textDocument/didOpen'; params = @{
        textDocument = @{ uri = 'file:///smoke/still.md'; languageId = 'markdown'; version = 1; text = $markdownDoc } } }
    $later = Wait-Publish $session 'file:///smoke/still.md' 60000
    if (@($later.diagnostics | Where-Object { $_.code -ceq 'LIT001' }).Count -ne 1) {
        Fail 'Markdown analysis broke after unrestored-worker MDX analysis.'
    }
    $later.diagnostics.code
}

$report = [ordered]@{
    schemaVersion = '1.0'
    publishDirectory = $publishDir
    frameworkDependent = $managed
    runtimeOptions = $runtimeOptions
    trimsSingleFileOrAot = !$managed
    fileCount = $files.Count
    files = @($files)
    smokes = @('markdown-with-node', 'mdx-without-node', 'mdx-without-worker-deps')
    protocol = $smokeResults
}
[IO.File]::WriteAllText((Join-Path $Output 'lsp-distribution.json'), (($report | ConvertTo-Json -Depth 8)))
Write-Host 'LSP distribution passed with graceful Node and worker degradation.'
