[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Directory,
    [Parameter(Mandatory)] [ValidateSet('net10.0', 'net11.0')] [string] $Framework,
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')] [string] $Version
)
$ErrorActionPreference = 'Stop'
$root = New-Item -ItemType Directory -Path $Directory
$null = New-Item -ItemType Directory -Path (Join-Path $root.FullName 'content')
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>$Framework</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <WarningsAsErrors>CS8032;CS9057;CS8784;CS8785</WarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="LithoSharp" Version="[$Version]" />
    <AdditionalFiles Include="content/welcome.md" LithoSharpCollection="docs" LithoSharpId="welcome.md" LithoSharpRoute="welcome.html" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $root.FullName 'Consumer.csproj')
@'
using LithoSharp;
using LithoSharp.Content;

var root = Directory.GetCurrentDirectory();
var site = await new GuideFactory().CreateAsync(new(root));
await site.BuildAsync(root);

public sealed class GuideFactory : ISiteFactory
{
    public Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DocsSite
        {
            Site = new() { Title = "Package consumer", BaseUrl = "https://example.com/docs/" },
            Assets = new Dictionary<string, byte[]> { ["factory.txt"] = "C# factory"u8.ToArray() }
        });
}

public sealed class GuideMetadata
{
    public required string Title { get; init; }
}

[StaticContentCollection(typeof(GuideMetadata), typeof(ContentEntry<GuideMetadata, string>), "docs", InputRoot = "content", EmitStaticSiteManifest = true)]
public static partial class Guides;
'@ | Set-Content -LiteralPath (Join-Path $root.FullName 'Program.cs')
@'
---
title: Welcome
---
Welcome
===

First steps
-----------

Packaged compiler and runtime
'@ | Set-Content -LiteralPath (Join-Path $root.FullName 'content/welcome.md')
