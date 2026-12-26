[CmdletBinding()]
param([string] $ToolPath, [string] $EvidenceDirectory)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'Invoke-ReleaseCli.ps1')
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (!$EvidenceDirectory) { $EvidenceDirectory = Join-Path ([IO.Path]::GetTempPath()) ('docs-' + [IO.Path]::GetRandomFileName()) }
$root = [IO.Directory]::CreateDirectory($EvidenceDirectory).FullName
if (@(Get-ChildItem -LiteralPath $root -Force).Count) { throw 'Documentation verification needs an empty directory.' }
$parts = [Collections.Generic.Stack[string]]::new()
for ($dir = [IO.DirectoryInfo]::new($root); $null -ne $dir.Parent; $dir = $dir.Parent) { $parts.Push($dir.Name) }
$root = [IO.Path]::GetPathRoot($root)
foreach ($part in $parts) {
    $dir = [IO.DirectoryInfo]::new((Join-Path $root $part))
    $root = ($dir.ResolveLinkTarget($true) ?? $dir).FullName
}

if (!$ToolPath) {
    $publish = Join-Path $root 'cli'
    dotnet publish (Join-Path $repo 'src/LithoSharp.Tool/LithoSharp.Tool.csproj') -f net11.0 -c Release -p:RestoreLockedMode=true -o $publish
    if ($LASTEXITCODE) { throw 'Could not publish the CLI and compiler companion.' }
    $ToolPath = Join-Path $publish 'LithoSharp.Tool.dll'
}
$lib = Join-Path $root 'example'
$content = Join-Path $root 'content'
$dist = Join-Path $root 'dist'
$null = New-Item -ItemType Directory -Path $lib, $content
$source = Join-Path $lib 'Arithmetic.cs'
$sample = Join-Path $root 'Sample.cs'
$document = Join-Path $content 'guide.md'
$marker = Join-Path $root 'snippet-ran.txt'
$config = Join-Path $root 'lithosharp.json'
Copy-Item -LiteralPath (Join-Path $repo 'global.json') -Destination $root
[IO.File]::WriteAllText((Join-Path $root 'NuGet.Config'), '<configuration><packageSources><clear/></packageSources></configuration>')
[IO.File]::WriteAllText((Join-Path $root 'Example.slnx'), '<Solution><Project Path="example/Example.csproj"/></Solution>')
[IO.File]::WriteAllText((Join-Path $lib 'Example.csproj'), @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
  </PropertyGroup>
</Project>
'@)
[IO.File]::WriteAllText($config, @'
{
  "site": { "title": "Example", "baseUrl": "https://example.test/docs/", "language": "en" },
  "api": { "projects": ["Example.slnx"] }
}
'@)
$library = @'
namespace VerificationFixture;

/// <summary>A checked documentation example.</summary>
public static class Arithmetic
{
    /// <summary>Adds two integers.</summary>
    public static int Add(int left, int right) { return left + right; }
    /// <summary>Adds two decimal values.</summary>
    public static decimal Add(decimal left, decimal right) => left + right;
}
'@
$guide = @'
---
sharpdeps:
  symbols: ["VerificationFixture.Arithmetic.Add"]
---
# Addition

```csharp verify
int sum = VerificationFixture.Arithmetic.Add(2, 3);
System.IO.File.WriteAllText(MARKER, sum.ToString());
```

```csharp verify file="../Sample.cs" region="Addition"
```

```csharp
NoSuchType.UncheckedExample();
```
'@
$guide = $guide.Replace('MARKER', ($marker | ConvertTo-Json -Compress))
$region = @'
#error Outside the selected region
#region Addition
int result = VerificationFixture.Arithmetic.Add(40, 2);
#endregion
'@
[IO.File]::WriteAllText($source, $library)
[IO.File]::WriteAllText($sample, $region)
[IO.File]::WriteAllText($document, $guide)

function Get-DocumentationSnapshot {
    return (Get-ChildItem -LiteralPath $dist -Recurse -File | Sort-Object FullName | ForEach-Object {
        [IO.Path]::GetRelativePath($dist, $_.FullName) + '=' + (Get-FileHash -LiteralPath $_.FullName).Hash
    }) -join "`n"
}

function Invoke-DocumentationBuild([string] $Case, [string] $ErrorPattern, [switch] $DryRun) {
    $options = @('build', $config, '--format', 'json')
    if ($DryRun) { $options += '--dry-run' }
    $exitCode = if ($ErrorPattern) { 1 } else { 0 }
    $result = Invoke-LithoSharpReleaseCli -ToolPath $ToolPath -Arguments $options -ExpectedExit $exitCode -Evidence (Join-Path $root $Case)
    if ($result.success -ne ($exitCode -eq 0) -or $result.exitCode -ne $exitCode) { throw "Inconsistent CLI result for $Case." }
    if ($ErrorPattern -and $result.error -notmatch $ErrorPattern) { throw "Unexpected diagnostic for $Case. $($result.error)" }
    if (Test-Path -LiteralPath $marker) { throw "The CLI executed a verification fence in $Case." }
    if (($DryRun -or $ErrorPattern) -and (Get-DocumentationSnapshot) -cne $original) {
        throw "A non-publishing build modified the last good documentation in $Case."
    }
    return $result
}

$first = Invoke-DocumentationBuild 'original'
$original = Get-DocumentationSnapshot
$xml = [IO.File]::ReadAllText((Join-Path $lib 'bin/Release/net10.0/Example.xml'))
if (!$xml.Contains('M:VerificationFixture.Arithmetic.Add(System.Int32,System.Int32)')) { throw 'API XML was not generated.' }
$api = @($first.generatedFiles | Where-Object { $_ -like 'api/*-arithmetic-add-*.html' })
if ($api.Count -ne 1) { throw 'The compiler did not group the Add overloads into one page.' }
$page = [IO.File]::ReadAllText((Join-Path $dist $api[0]))
$html = [IO.File]::ReadAllText((Join-Path $dist 'guide.html'))
if (!$page.Contains('Adds two integers.') -or !$page.Contains('Adds two decimal values.') -or
    !$page.Contains('Conceptual Guides') -or !$page.Contains('href="/docs/guide.html"') -or
    !$html.Contains('Related APIs') -or !$html.Contains('href="/docs/' + $api[0] + '"')) {
    throw 'API documentation or the guide and API cross-links are incomplete.'
}
$code = @([regex]::Matches($html, '(?s)<pre\b[^>]*>\s*<code\b[^>]*>.*?</code>\s*</pre>') | ForEach-Object {
    [Xml.Linq.XElement]::Parse($_.Value, [Xml.Linq.LoadOptions]::PreserveWhitespace).Value.TrimEnd()
})
if ($code.Count -ne 3 -or $html.Contains('Outside the selected region') -or
    $code[1] -cne 'int result = VerificationFixture.Arithmetic.Add(40, 2);' -or
    $code[2] -cne 'NoSuchType.UncheckedExample();') { throw 'Region selection or ordinary code display failed.' }

[IO.File]::WriteAllText($source, $library.Replace(' Add(', ' Sum('))
$broken = Invoke-DocumentationBuild 'api-change' 'guide\.md\(8,42\): CS0117'
$diagnostic = @($broken.diagnostics | Where-Object { $_.id -eq 'CS0117' -and $_.location.filePath.EndsWith('guide.md') })
if (!$diagnostic.Count -or $diagnostic[0].location.line -ne 8 -or $diagnostic[0].location.column -ne 42) {
    throw 'JSON did not point at the member access in the verification fence.'
}
$sarif = Invoke-LithoSharpReleaseCli -ToolPath $ToolPath -Arguments @('build', $config, '--dry-run', '--format', 'sarif') -ExpectedExit 1 -Evidence (Join-Path $root 'api-sarif')
$results = @($sarif.runs[0].results | Where-Object { $_.ruleId -ceq 'CS0117' -and $_.locations[0].physicalLocation.artifactLocation.uri.EndsWith('guide.md') })
if (!$results.Count -or $results[0].locations[0].physicalLocation.region.startLine -ne 8 -or
    $results[0].locations[0].physicalLocation.region.startColumn -ne 42 -or (Get-DocumentationSnapshot) -cne $original) {
    throw 'SARIF did not preserve the same source position and last successful output.'
}
[IO.File]::WriteAllText($source, $library)
[IO.File]::WriteAllText($sample, $region.Replace('.Add(', '.Missing('))
$null = Invoke-DocumentationBuild 'snippet-change' 'Sample\.cs\(3,45\): CS0117'
[IO.File]::WriteAllText($sample, $region + "`n" + $region)
$null = Invoke-DocumentationBuild 'ambiguous' 'LSDOC301.*Addition'
[IO.File]::WriteAllText($sample, $region)
[IO.File]::WriteAllText($document, $guide.Replace('file="../Sample.cs" region="Addition"', ''))
$null = Invoke-DocumentationBuild 'empty' 'guide\.md\(13,1\): LSDOC301'
[IO.File]::WriteAllText($document, $guide)
$null = Invoke-DocumentationBuild 'dry-run' -DryRun
$restored = Invoke-DocumentationBuild 'restored'
if ((Get-DocumentationSnapshot) -cne $original -or $restored.cached) { throw 'Corrected verification did not rebuild the original output.' }
Write-Host "Documentation verification passed. Evidence: $root"
