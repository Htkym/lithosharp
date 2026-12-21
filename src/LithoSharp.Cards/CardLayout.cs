using System.Globalization;

namespace LithoSharp;

internal static class CardLayout
{
    internal static (int Size, string[] Rows) Lines(string title)
    {
        var units = StringInfo.ParseCombiningCharacters(title);
        var step = units.Length <= 42 ? 14 : 19;
        var rows = new List<string>(3);
        var start = 0;
        while (start < units.Length && rows.Count < 3)
        {
            var end = start;
            var width = 0;
            while (end < units.Length)
            {
                var c = title[units[end]];
                width += char.IsAscii(c) && c is not ('M' or 'W' or '@') ? 3 : 4;
                if (width > step * 4)
                    break;
                end++;
            }
            if (end < units.Length && rows.Count < 2)
            {
                var min = Math.Max(start + step * 2 / 3, units.Length - (2 - rows.Count) * step);
                for (var split = end; split >= min; split--)
                {
                    var previous = title[units[split - 1]];
                    if (char.IsWhiteSpace(previous) || "、。".Contains(previous))
                    {
                        end = split;
                        break;
                    }
                }
                while (end > start + 1 && "、。）」』】！？,.!?)".Contains(title[units[end]]))
                    end--;
                if (char.IsAsciiLetterOrDigit(title[units[end]]))
                {
                    var split = end;
                    while (split > start && char.IsAsciiLetterOrDigit(title[units[split - 1]]))
                        split--;
                    if (split >= min)
                        end = split;
                }
            }
            var line = title[units[start]..(end == units.Length ? title.Length : units[end])].Trim();
            if (line.Length > 0)
                rows.Add(line + (rows.Count == 2 && end < units.Length ? "…" : ""));
            start = end;
        }
        return (step == 14 ? 70 : 52, rows.ToArray());
    }
}
