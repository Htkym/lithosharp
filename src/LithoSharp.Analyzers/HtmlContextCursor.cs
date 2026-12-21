using System;

namespace LithoSharp.Analyzers;

internal sealed class HtmlContextCursor
{
    internal const int MaxNameLength = 128;
    private enum State { Text, Open, Tag, BeforeAttribute, Attribute, AfterAttribute, BeforeValue, Quoted, Unquoted, Slash, Comment, Raw, Unknown }
    private State state;
    private string tag = "", attribute = "", pending = "";
    private bool closing;
    private char quote;
    internal bool Known => state != State.Unknown;
    internal bool Quoted => state == State.Quoted;
    internal string? ForbiddenPosition => state switch
    {
        State.Open when pending.Length == 0 => "tag name",
        State.Tag => "tag name",
        State.BeforeAttribute or State.Attribute or State.AfterAttribute => "attribute name",
        State.BeforeValue or State.Unquoted => "unquoted attribute value",
        _ => null
    };
    internal string? SpecialContext => state == State.Raw ? tag : Quoted &&
        (attribute.StartsWith("on", StringComparison.Ordinal) && attribute.Length > 2 || attribute == "style") ? attribute : null;


    internal bool AcceptsEncoded => state is State.Text or State.Quoted || state == State.Raw && pending.Length == 0;
    internal void Invalidate() => state = State.Unknown;
    internal void Feed(string literal)
    {
        foreach (var character in literal)
        {
            if (!Known)
                return;
            var c = character >= 'A' && character <= 'Z' ? (char)(character + 32) : character;
            var space = c is ' ' or '\t' or '\r' or '\n' or '\f';
            switch (state)
            {
                case State.Text:
                    if (c == '<')
                    {
                        state = State.Open;
                        pending = "";
                        tag = "";
                        closing = false;
                    }
                    break;
                case State.Open:
                    if (pending.Length == 0 && c == '/' && !closing)
                    {
                        closing = true;
                        break;
                    }
                    if (pending.Length == 0 && c >= 'a' && c <= 'z')
                    {
                        tag = c.ToString();
                        state = State.Tag;
                        break;
                    }
                    pending += c;
                    if (pending == "!--")
                    {
                        state = State.Comment;
                        pending = "";
                    }
                    else if (!"!--".StartsWith(pending, StringComparison.Ordinal))
                        Invalidate();
                    break;
                case State.Tag:
                    if (space)
                        state = State.BeforeAttribute;
                    else if (c == '>')
                        EndTag();
                    else if (c == '/')
                        state = State.Slash;
                    else if (Name(c))
                        tag += c;
                    else
                        Invalidate();

                    if (tag == "svg" || tag == "math")
                        Invalidate();
                    break;
                case State.BeforeAttribute:
                    if (space)
                        break;
                    if (c == '>')
                        EndTag();
                    else if (c == '/')
                        state = State.Slash;
                    else if (!closing && Name(c))
                    {
                        attribute = c.ToString();
                        state = State.Attribute;
                    }
                    else
                        Invalidate();
                    break;
                case State.Attribute:
                    if (space)
                        state = State.AfterAttribute;
                    else if (c == '=')
                        state = State.BeforeValue;
                    else if (c == '>')
                        EndTag();
                    else if (c == '/')
                        state = State.Slash;
                    else if (Name(c))
                        attribute += c;
                    else
                        Invalidate();
                    break;
                case State.AfterAttribute:
                    if (space)
                        break;
                    if (c == '=')
                        state = State.BeforeValue;
                    else if (c == '>')
                        EndTag();
                    else if (c == '/')
                        state = State.Slash;
                    else if (Name(c))
                    {
                        attribute = c.ToString();
                        state = State.Attribute;
                    }
                    else
                        Invalidate();
                    break;
                case State.BeforeValue:
                    if (space)
                        break;
                    if (c is '\'' or '"')
                    {
                        quote = c;
                        state = State.Quoted;
                    }
                    else if (c is '<' or '>' or '=' or '`')
                        Invalidate();
                    else
                        state = State.Unquoted;
                    break;
                case State.Quoted:
                    if (c == quote)
                        state = State.BeforeAttribute;
                    break;
                case State.Unquoted:
                    if (space)
                        state = State.BeforeAttribute;
                    else if (c == '>')
                        EndTag();
                    else if (c is '<' or '=' or '`' or '\'' or '"')
                        Invalidate();
                    break;
                case State.Slash:
                    if (c == '>')
                        EndTag();
                    else
                        Invalidate();
                    break;
                case State.Comment:
                    pending = (pending + c);
                    if (pending.EndsWith("-->", StringComparison.Ordinal))
                    {
                        state = State.Text;
                        pending = "";
                    }
                    else if (pending.Length > 3)
                        pending = pending.Substring(pending.Length - 3);
                    break;
                case State.Raw:
                    if (tag == "script" && pending == "<" && c == '!')
                    {
                        Invalidate();
                        break;
                    }
                    var end = "</" + tag;
                    if (pending == end && (space || c is '>' or '/'))
                    {
                        closing = true;
                        state = c == '>' ? State.Text : c == '/' ? State.Slash : State.BeforeAttribute;
                        pending = "";
                        break;
                    }
                    pending += c;
                    if (!end.StartsWith(pending, StringComparison.Ordinal))
                        pending = c == '<' ? "<" : "";
                    break;
            }
            if (tag.Length > MaxNameLength || attribute.Length > MaxNameLength)
                Invalidate();
        }
    }
    private void EndTag()
    {
        state = !closing && (tag == "script" || tag == "style") ? State.Raw :
            !closing && (tag == "textarea" || tag == "title" || tag == "plaintext" || tag == "xmp" || tag == "iframe" || tag == "noembed" || tag == "noscript") ? State.Unknown : State.Text;
        pending = "";
    }
    private static bool Name(char c) => c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c is '-' or '_' or ':';
}
