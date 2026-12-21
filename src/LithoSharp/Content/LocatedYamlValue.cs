using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using LithoSharp.Inspection;

namespace LithoSharp.Content;

internal closed class LocatedYamlValue(Diagnostics.SiteSourceLocation location)
{
    public Diagnostics.SiteSourceLocation Location { get; } = location;

    public static Diagnostics.SiteSourceLocation? GetLocation(object? value) =>
        value is LocatedYamlValue located ? located.Location : null;

    public static object? Unwrap(object? value) =>
        value is LocatedYamlScalar scalar ? scalar.Value : value;
}

internal sealed class LocatedYamlScalar(
    object? value,
    Diagnostics.SiteSourceLocation location)
    : LocatedYamlValue(location)
{
    public object? Value { get; } = value;
}

internal sealed class LocatedYamlSequence(
    IReadOnlyList<object?> values,
    Diagnostics.SiteSourceLocation location,
    IReadOnlyList<Diagnostics.SiteSourceLocation?>? itemLocations = null)
    : LocatedYamlValue(location), IReadOnlyList<object?>
{
    public object? this[int index] => values[index];

    public int Count => values.Count;

    public Diagnostics.SiteSourceLocation GetItemLocation(int index) =>
        itemLocations?[index] ?? GetLocation(values[index]) ?? Location;

    public IEnumerator<object?> GetEnumerator() => values.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class LocatedYamlMapping(
    IReadOnlyDictionary<string, object?> values,
    IReadOnlyDictionary<string, Diagnostics.SiteSourceLocation> keyLocations,
    IReadOnlyDictionary<string, Diagnostics.SiteSourceLocation> valueLocations,
    Diagnostics.SiteSourceLocation location)
    : LocatedYamlValue(location), IReadOnlyDictionary<string, object?>
{
    public object? this[string key] => values[key];

    public IEnumerable<string> Keys => values.Keys;

    public IEnumerable<object?> Values => values.Values;

    public int Count => values.Count;

    public bool ContainsKey(string key) => values.ContainsKey(key);

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => values.GetEnumerator();

    public bool TryGetValue(string key, out object? value) => values.TryGetValue(key, out value);

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public Diagnostics.SiteSourceLocation GetKeyLocation(string key) => keyLocations[key];

    public Diagnostics.SiteSourceLocation GetValueLocation(string key) => valueLocations[key];
}
