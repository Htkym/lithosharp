using System.Text;

namespace LithoSharp;

internal static class BrowserAssets
{
    private static readonly string Navigation = string.Join("\n",
        Read("code-copy.mjs"), Read("layout.mjs"), Read("sidebar.mjs"), Read("toc.mjs"), Read("navigation.mjs"),
        "const basePath = new URL('../', import.meta.url).pathname;",
        "globalThis[Symbol.for('lithosharp.theme')].start(basePath);",
        "start({basePath});");

    internal static readonly string NavigationPath =
        "assets/navigation-" + AtomicPublisher.Hash(Encoding.UTF8.GetBytes(Navigation))[..16] + ".js";

    internal static void AddTo(Dictionary<string, byte[]> files)
    {
        files.Add(NavigationPath, Encoding.UTF8.GetBytes(Navigation));
        files.Add("assets/theme.js", Encoding.UTF8.GetBytes(Read("theme-controller.mjs")));
        files.Add("assets/site.css", Encoding.UTF8.GetBytes(Read("site.css")));
    }

    private static string Read(string name)
    {
        using var stream = typeof(BrowserAssets).Assembly.GetManifestResourceStream($"LithoSharp.Browser.{name}")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
