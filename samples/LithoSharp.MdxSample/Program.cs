using LithoSharp;

if (args is not ([] or ["--browser-demo"]))
    throw new ArgumentException("Usage: LithoSharp.MdxSample [--browser-demo]");

var directory = new DirectoryInfo(AppContext.BaseDirectory);
while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "LithoSharp.MdxSample.csproj")))
    directory = directory.Parent;
var root = directory?.FullName ?? Directory.GetCurrentDirectory();
var site = await new MdxSampleFactory().CreateAsync(new SiteFactoryContext(root));
await using var renderer = site.Renderer as IAsyncDisposable;
var files = await site.BuildAsync(root);
Console.WriteLine($"Generated {files.Count} files.");
if (args.Length > 0)
    await BrowserDemo.BuildAsync(root);
