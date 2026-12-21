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
& $tool build $site
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $site 'dist/welcome.html'))) {
    throw 'Native CLI failed to compile the Markdown guide.'
}
& $tool verify-dist -o (Join-Path $site 'dist') --base-url https://example.com/
if ($LASTEXITCODE) { throw 'Native CLI failed to run the managed distribution verifier.' }
Copy-Item -LiteralPath $archive -Destination $zip
Get-FileHash -LiteralPath $zip -Algorithm SHA256
