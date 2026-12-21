[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Site,
    [ValidateSet('net10.0', 'net11.0')] [string] $Framework = 'net10.0'
)
$ErrorActionPreference = 'Stop'
$reference = [Security.SecurityElement]::Escape([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../src/LithoSharp/LithoSharp.csproj')))
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>$Framework</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$reference" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $Site 'ToolFixture.csproj')
@'
using LithoSharp;

var root = Directory.GetCurrentDirectory();
var site = await new TestFactory().CreateAsync(new(root));
try
{
    await site.BuildAsync(root);
    return 0;
}
catch (InvalidDataException e)
{
    Console.WriteLine(e.Message);
    return 1;
}

public sealed class TestFactory : ISiteFactory
{
    public async Task<DocsSite> CreateAsync(SiteFactoryContext context, CancellationToken cancellationToken = default)
    {
        var root = context.ProjectDirectory;
        if (File.Exists(Path.Combine(root, "wait.flag")))
        {
            await File.WriteAllTextAsync(Path.Combine(root, "../active-host.pid"), Environment.ProcessId.ToString(), cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        var one = await File.ReadAllTextAsync(Path.Combine(root, "one.txt"), cancellationToken);
        var two = await File.ReadAllTextAsync(Path.Combine(root, "two.txt"), cancellationToken);
        var duplicate = File.Exists(Path.Combine(root, "route-error.flag"));
        return new DocsSite
        {
            Site = new() { Title = "Control fixture", BaseUrl = "https://example.test/" },
            Footer = "layout-v1",
            OutputDir = "../direct-output",
            Pages =
            [
                new GuideSource("one.md", "# First page\n\n" + one) { Route = "typed/one/" },
                new GuideSource("two.md", "# Second page\n\n" + two) { Route = duplicate ? "typed/one/" : "typed/two.html" }
            ]
        };
    }
}
'@ | Set-Content -LiteralPath (Join-Path $Site 'Program.cs')
[IO.File]::WriteAllText((Join-Path $Site 'one.txt'), 'control-v1')
[IO.File]::WriteAllText((Join-Path $Site 'two.txt'), 'stable-content')
