using System.Globalization;
using System.Text;

namespace LithoSharp;

internal static class Cards
{
    internal static string Path(string url) => "cards/" + AtomicPublisher.Hash(Encoding.UTF8.GetBytes(url))[..24] + ".svg";

    internal static byte[] Create(string site, string title)
    {
        var text = new StringBuilder();
        var units = StringInfo.ParseCombiningCharacters(title);
        var step = units.Length <= 42 ? 14 : 19;
        for (var row = 0; row < 3 && row * step < units.Length; row++)
        {
            var start = row * step;
            var end = Math.Min(start + step, units.Length);
            var last = end == units.Length;
            var line = title[units[start]..(last ? title.Length : units[end])];
            text.Append($"<tspan x=\"78\" y=\"{242 + row * 92}\">{Html.Encode(line)}{(row == 2 && !last ? "…" : "")}</tspan>");
        }
        return Encoding.UTF8.GetBytes($"""
            <svg xmlns="http://www.w3.org/2000/svg" width="1200" height="630" viewBox="0 0 1200 630">
            <title>{Html.Encode(title)}</title><rect width="1200" height="630" fill="#141e30"/>
            <path stroke="#53d3bb" stroke-width="14" d="M78 80H1122"/>
            <g font-family="system-ui,sans-serif" fill="white">
            <text font-size="{(step == 14 ? 70 : 52)}" font-weight="700">{text}</text>
            <text x="78" y="552" fill="#91e4d6" font-size="34">{Html.Encode(site)}</text></g></svg>
            """.ReplaceLineEndings("\n"));
    }
}
