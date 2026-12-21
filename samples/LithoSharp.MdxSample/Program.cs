using LithoSharp;

var root = Directory.GetCurrentDirectory();
var site = await new MdxSampleFactory().CreateAsync(new SiteFactoryContext(root));
var files = await site.BuildAsync(root);
Console.WriteLine($"Generated {files.Count} files.");
