using System.Text;

namespace LithoSharp;

public sealed record HtmlNode(string Tag, string? Value = null, HtmlNode[]? Children = null,
    (string Name, string? Value)[]? Attributes = null, int Offset = -1, int Length = 0)
{
    public static HtmlNode Text(string value) => new("", value);
    public static HtmlNode Element(string tag, params HtmlNode[] children) => new(tag, Children: children);
    public HtmlNode With(params (string Name, string? Value)[] attributes) => this with { Attributes = attributes };
    internal string? Attribute(string name) => Attributes?.FirstOrDefault(a => a.Name == name).Value;
    public string ToHtml()
    {
        var builder = new StringBuilder();
        Write(builder, null);
        return builder.ToString();
    }

    internal void Write(StringBuilder builder, ArticleFacts? facts)
    {
        if (Tag.Length == 0)
        {
            if (Value is not null)
            {
                builder.Append(Html.Encode(Value));
                facts?.Text(Value);
            }
            else
                builder.Append("<!-- -->");
            return;
        }
        facts?.Enter(this);
        builder.Append('<').Append(Tag);
        if (Attributes is not null)
            foreach (var (key, value) in Attributes)
                if (value is not null)
                    builder.Append(' ').Append(key).Append("=\"").Append(Html.Encode(value)).Append('"');
        builder.Append('>');
        if (Tag is "img" or "input" or "br" or "hr" or "meta" or "link" or "source" or "wbr" or "col" or "area" or "track")
            return;
        if (Value is not null)
        {
            builder.Append(Html.Encode(Value));
            facts?.Text(Value);
        }
        if (Children is not null)
            foreach (var child in Children)
                child.Write(builder, facts);
        builder.Append("</").Append(Tag).Append('>');
        facts?.Exit(this);
    }
}
