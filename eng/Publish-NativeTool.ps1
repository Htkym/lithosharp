[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PackageDirectory,
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')] [string] $Version,
    [Parameter(Mandatory)] [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
$package = (Resolve-Path -LiteralPath (Join-Path $PackageDirectory "LithoSharp.Tool.$Version.nupkg")).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
$null = New-Item -ItemType Directory -Force -Path $output
$zip = Join-Path $output "LithoSharp.Tool.$Version.$rid.zip"
if (Test-Path -LiteralPath $zip) { throw "Archive already exists: $zip" }
$work = Join-Path $repo ('.tmp/native-tool-' + [guid]::NewGuid().ToString('N'))
$native = Join-Path $work 'native'
$stage = Join-Path $work 'distribution'
$null = New-Item -ItemType Directory -Path $native, $stage
$project = Join-Path $repo 'src/LithoSharp.Tool/LithoSharp.Tool.csproj'
dotnet publish $project -c Release -f net11.0 -r $rid --self-contained --artifacts-path (Join-Path $work 'artifacts') -o $native "-p:Version=$Version" "-p:NuGetLockFilePath=obj/publish.$rid.lock.json"
if ($LASTEXITCODE) { throw "NativeAOT publish failed for $rid." }

$extension = if ($IsWindows) { '.exe' } else { '' }
Copy-Item -LiteralPath (Join-Path $native "LithoSharp.Tool$extension") -Destination (Join-Path $stage "lithosharp$extension")
if (!$IsWindows) {
    chmod 755 (Join-Path $stage 'lithosharp')
    if ($LASTEXITCODE) { throw 'Could not set the native executable permissions.' }
}
$unpacked = Join-Path $work 'package'
[IO.Compression.ZipFile]::ExtractToDirectory($package, $unpacked)
$source = Join-Path $unpacked 'tools/net11.0/any'
$managed = New-Item -ItemType Directory -Path (Join-Path $stage 'managed')
foreach ($entry in Get-ChildItem -LiteralPath $source) {
    if ($entry.Name -eq 'DotnetToolSettings.xml' -or $entry.Name -like '*.pdb') { continue }
    $destination = if ($entry.Name -in @('compiler', 'cards', 'worker', 'licenses')) { $stage } else { $managed.FullName }
    Copy-Item -LiteralPath $entry.FullName -Destination $destination -Recurse
}

$compiler = Join-Path $stage 'compiler'
$ready = Join-Path $work 'ready'
$compilerProject = Join-Path $work 'NativeCompiler.csproj'
[IO.File]::WriteAllText($compilerProject, @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <PublishReadyToRun>true</PublishReadyToRun>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="$(CompilerDirectory)/*.dll" />
  </ItemGroup>
</Project>
'@)
dotnet publish $compilerProject -c Release --no-self-contained -r $rid -o $ready "-p:CompilerDirectory=$compiler"
if ($LASTEXITCODE) { throw "Compiler precompilation failed for $rid." }

function Get-CompilerModuleId([string] $Path, [switch] $RequireNativeCode) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            if ($RequireNativeCode -and !$pe.PEHeaders.CorHeader.ManagedNativeHeaderDirectory.Size) {
                throw "Missing ReadyToRun code: $Path"
            }
            $reader = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            return $reader.GetGuid($reader.GetModuleDefinition().Mvid)
        } finally { $pe.Dispose() }
    } finally { $stream.Dispose() }
}

foreach ($assembly in Get-ChildItem -LiteralPath $compiler -File -Filter '*.dll') {
    $compiled = Join-Path $ready $assembly.Name
    if ((Get-CompilerModuleId $assembly.FullName) -ne (Get-CompilerModuleId $compiled -RequireNativeCode)) {
        throw "Precompiled module does not match the package: $($assembly.Name)"
    }
    Copy-Item -LiteralPath $compiled -Destination $assembly.FullName -Force
}

$skill = 'skills/lithosharp-query'
$null = New-Item -ItemType Directory -Path (Join-Path $stage "$skill/references") -Force
foreach ($file in @('SKILL.md', 'references/api-examples.md')) {
    Copy-Item -LiteralPath (Join-Path $repo "$skill/$file") -Destination (Join-Path $stage "$skill/$file")
}
$archive = Join-Path $work 'tool.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $archive)
$installed = Join-Path $work 'installed'
[IO.Compression.ZipFile]::ExtractToDirectory($archive, $installed)
foreach ($name in @('managed/LithoSharp.Tool.dll', 'compiler/LithoSharp.Compiler.dll', 'cards/LithoSharp.Cards.dll',
    'worker/guide.mjs', 'worker/render.mjs', 'worker/package-lock.json', 'licenses/Syntamark.LICENSE.txt',
    'licenses/Unicode.LICENSE.txt', 'licenses/WHATWG.LICENSE.txt', 'licenses/AngleSharp.LICENSE.txt')) {
    if (!(Test-Path -LiteralPath (Join-Path $installed $name) -PathType Leaf)) { throw "Missing native tool payload: $name" }
}
$tool = Join-Path $installed "lithosharp$extension"
if (!$IsWindows -and !([IO.File]::GetUnixFileMode($tool) -band [IO.UnixFileMode]::UserExecute)) {
    throw 'The extracted native CLI lost its executable bit.'
}
$site = Join-Path $work 'site'
$actual = & $tool --version
if ($LASTEXITCODE -ne 0 -or $actual -cne ($Version -split '-', 2)[0]) { throw "Native CLI version mismatch: $actual" }
& $tool init $site
if ($LASTEXITCODE) { throw 'Native CLI initialization failed.' }
$example = Join-Path $site 'example.cs'
[IO.File]::WriteAllText($example, 'System.Console.WriteLine("before");')
[IO.File]::AppendAllText((Join-Path $site 'content/welcome.md'), "`n~~~csharp verify file=`"../example.cs`"`n~~~`n")
& $tool build $site
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $site 'dist/welcome.html'))) {
    throw 'Native CLI failed to compile the Markdown guide.'
}
$repeat = & $tool build $site --format json | ConvertFrom-Json
if ($LASTEXITCODE -or !$repeat.cached) { throw 'The unchanged verified example missed the build cache.' }
$ticks = [IO.File]::GetLastWriteTimeUtc($example)
[IO.File]::WriteAllText($example, 'System.Console.WriteLine("edited");')
[IO.File]::SetLastWriteTimeUtc($example, $ticks)
& $tool build $site --verify-hashes
if ($LASTEXITCODE -or ![IO.File]::ReadAllText((Join-Path $site 'dist/welcome.md')).Contains('WriteLine("edited")')) {
    throw 'An included C# edit with the same timestamp and size was missed.'
}
& $tool verify-dist -o (Join-Path $site 'dist') --base-url https://example.com/
if ($LASTEXITCODE) { throw 'Native CLI failed to run the managed distribution verifier.' }
& node (Join-Path $PSScriptRoot 'Test-Mcp.mjs') $tool
if ($LASTEXITCODE) { throw 'Native CLI failed the MCP stdio checks.' }
Copy-Item -LiteralPath $archive -Destination $zip
Get-FileHash -LiteralPath $zip -Algorithm SHA256
