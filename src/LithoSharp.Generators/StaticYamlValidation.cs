using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Syntamark;

namespace LithoSharp.Generators;

internal sealed class StaticYamlValidation : IEquatable<StaticYamlValidation>
{
    private static readonly YamlParseOptions TypedYamlOptions = new(maxNestingDepth: 64);
    private static readonly System.Reflection.MethodInfo? DateOnlyParser = DateTimeParser("System.DateOnly");
    private static readonly System.Reflection.MethodInfo? TimeOnlyParser = DateTimeParser("System.TimeOnly");
    private static readonly DiagnosticDescriptor StrictYaml = new("LSG005", "Invalid static content YAML", "{0}", "LithoSharp", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor Conversion = new("LSG006", "Invalid static content value", "{0}", "LithoSharp", DiagnosticSeverity.Error, true);

    private sealed class Values<T>(IEnumerable<T> values) : IEquatable<Values<T>>
    {
        public T[] Items { get; } = values.ToArray();
        public bool Equals(Values<T>? other) => other is not null && Items.SequenceEqual(other.Items);
        public override bool Equals(object? obj) => Equals(obj as Values<T>);
        public override int GetHashCode() => Items.Length;
    }

    private sealed record ValueTypeModel(string Name, SpecialType SpecialType, bool AllowsNull, bool IsScalar,
        ValueTypeModel? Element = null, ValueTypeModel? DictionaryValue = null, Values<string>? EnumNames = null);
    private sealed record Field(string YamlName, ValueTypeModel Type, bool Required, Values<RequiredWhenModel> RequiredWhen);
    private readonly Dictionary<string, Dictionary<string, Field>> types = new(StringComparer.Ordinal);
    private readonly ValueTypeModel root;

    public StaticYamlValidation(INamedTypeSymbol front) => root = Describe(front);

    public bool Equals(StaticYamlValidation? other) => other is not null && root == other.root && types.Count == other.types.Count
        && types.All(pair => other.types.TryGetValue(pair.Key, out var fields) && pair.Value.SequenceEqual(fields));
    public override bool Equals(object? obj) => Equals(obj as StaticYamlValidation);
    public override int GetHashCode() => root.GetHashCode();

    private ValueTypeModel Describe(ITypeSymbol type)
    {
        var allowsNull = GeneratorModel.AllowsNull(type);
        if (type is INamedTypeSymbol nullable && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            type = nullable.TypeArguments[0];
        var name = type.ToDisplayString().TrimEnd('?');
        if (type is IArrayTypeSymbol array)
            return new(name, type.SpecialType, allowsNull, false, Element: Describe(array.ElementType));
        if (type.SpecialType == SpecialType.System_Object)
            return new(name, type.SpecialType, allowsNull, true);
        var named = (INamedTypeSymbol)type;
        if (GeneratorModel.IsList(named))
            return new(name, type.SpecialType, allowsNull, false, Element: Describe(named.TypeArguments[0]));
        if (GeneratorModel.IsDictionary(named))
            return new(name, type.SpecialType, allowsNull, false, DictionaryValue: Describe(named.TypeArguments[1]));
        if (named.TypeKind == TypeKind.Enum)
            return new(name, named.EnumUnderlyingType!.SpecialType, allowsNull, true,
                EnumNames: new(named.GetMembers().OfType<IFieldSymbol>().Where(field => field.HasConstantValue).Select(field => field.Name)));
        if (GeneratorModel.IsScalar(type))
            return new(name, type.SpecialType, allowsNull, true);
        name = GeneratorModel.Display(named.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
        if (!types.ContainsKey(name))
        {
            var fields = new Dictionary<string, Field>(StringComparer.Ordinal);
            types.Add(name, fields);
            foreach (var member in GeneratorModel.GetMembers(named))
                fields.Add(member.YamlName, new(member.YamlName, Describe(member.Type),
                    member.Required || !member.AllowsNull && !member.HasDefault, new(member.RequiredWhen)));
        }
        return new(name, type.SpecialType, allowsNull, false);
    }

    internal bool Validate(string path, SourceText markdown, MarkdownFrontMatterScanResult document, Action<Diagnostic> report,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (document.State == MarkdownFrontMatterScanState.Absent && document.Status == MarkdownParseStatus.Complete)
        {
            report(Diagnostic.Create(StrictYaml, Location(path, markdown, 0, Math.Min(3, markdown.Length)), "Markdown front matter is required."));
            return true;
        }
        if (document.State == MarkdownFrontMatterScanState.Unterminated && document.Status == MarkdownParseStatus.Partial
            && document.OpeningSpan is { } opening && document.YamlSpan is { } unclosed && document.FailureSpan is not null)
        {
            var start = opening.End == markdown.Length ? opening.Start : unclosed.Start;
            report(Diagnostic.Create(StrictYaml, Location(path, markdown, start, 3), "Front matter is not closed."));
            return true;
        }
        if (document.State != MarkdownFrontMatterScanState.Closed || document.Status != MarkdownParseStatus.Complete
            || document.YamlSpan is not { } yamlSpan || document.OpeningSpan is null || document.ClosingSpan is null)
            return false;
        var yaml = markdown.ToString(new TextSpan(yamlSpan.Start, yamlSpan.Length));
        var offset = yamlSpan.Start;
        try
        {
            var parsed = YamlParser.Parse(yaml, TypedYamlOptions, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var diagnostic in parsed.Diagnostics)
            {
                report(Diagnostic.Create(StrictYaml,
                    Location(path, markdown, offset + diagnostic.RawSpan.Start, diagnostic.RawSpan.Length), diagnostic.Message));
            }
            if (parsed.Diagnostics.Count != 0)
                return true;
            if (parsed.Status != MarkdownParseStatus.Complete)
                return false;
            if (parsed.Root is null)
            {
                report(Diagnostic.Create(StrictYaml, Location(path, markdown, offset, 0), "Front matter must contain one YAML mapping."));
                return true;
            }
            if (!parsed.Root.IsComplete)
                return false;
            ValidateNode(path, markdown, offset, parsed.Root, root, report, string.Empty);
        }
        catch (NotSupportedException error)
        {
            report(Diagnostic.Create(StaticContentGenerator.InvalidDeclaration, Location(path, markdown, offset, 1), error.Message));
        }
        catch (ArgumentException error)
        {
            report(Diagnostic.Create(StrictYaml, Location(path, markdown, offset, 1), error.Message));
        }
        return true;
    }

    private void ValidateNode(string path, SourceText source, int offset, YamlNode node, ValueTypeModel type, Action<Diagnostic> report, string field)
    {
        if (field.Count(static character => character == '.') > 64)
        {
            report(Diagnostic.Create(StrictYaml, NodeLocation(path, source, offset, node), "YAML nesting is too deep."));
            return;
        }
        if (node.Kind == MarkdownYamlKind.Mapping)
        {
            var byName = types[type.Name];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in node.Entries)
            {
                var key = pair.Key;
                if (key.Kind != MarkdownYamlKind.Scalar || IsNull(key))
                {
                    report(Diagnostic.Create(StrictYaml, NodeLocation(path, source, offset, pair.Key), "YAML mapping keys must be strings."));
                    continue;
                }
                var name = (key.Value ?? string.Empty).Normalize(NormalizationForm.FormC);
                if (!seen.Add(name))
                    report(Diagnostic.Create(StrictYaml, NodeLocation(path, source, offset, key), $"Duplicate YAML field '{name}'."));
                if (!byName.TryGetValue(name, out var member))
                {
                    report(Diagnostic.Create(StrictYaml, NodeLocation(path, source, offset, key), $"Unknown YAML field '{name}'."));
                    continue;
                }
                ValidateValue(path, source, offset, pair.Value, member.Type, report, field.Length == 0 ? name : field + "." + name);
            }
            foreach (var member in byName.Values)
            {
                if (!seen.Contains(member.YamlName) && member.Required)
                    report(Diagnostic.Create(Conversion, NodeLocation(path, source, offset, node), $"Required YAML field '{member.YamlName}' is missing."));
                foreach (var rule in member.RequiredWhen.Items)
                {
                    var conditions = node.Entries.Where(entry => entry.Key.Kind == MarkdownYamlKind.Scalar
                        && string.Equals(entry.Key.Value?.Normalize(NormalizationForm.FormC), rule.Field, StringComparison.Ordinal)).ToArray();
                    if (conditions.Length != 1 || conditions[0].Value.Kind != MarkdownYamlKind.Scalar || IsNull(conditions[0].Value)
                        || !string.Equals(conditions[0].Value.Value, rule.EqualsValue, StringComparison.Ordinal))
                        continue;
                    var target = node.Entries.FirstOrDefault(entry => entry.Key.Kind == MarkdownYamlKind.Scalar
                        && string.Equals(entry.Key.Value?.Normalize(NormalizationForm.FormC), member.YamlName, StringComparison.Ordinal))?.Value;
                    if (target is null || IsNull(target) || target.Kind == MarkdownYamlKind.Scalar && string.IsNullOrWhiteSpace(target.Value)
                        || target.Kind == MarkdownYamlKind.Sequence && target.Children.Count == 0 || target.Kind == MarkdownYamlKind.Mapping && target.Entries.Count == 0)
                        report(Diagnostic.Create(Conversion, NodeLocation(path, source, offset, target ?? node),
                            $"Field '{member.YamlName}' is required when '{rule.Field}' equals '{rule.EqualsValue}'."));
                }
            }
            return;
        }
        report(Diagnostic.Create(Conversion, NodeLocation(path, source, offset, node), $"Expected a mapping for '{field}'."));
    }

    private void ValidateValue(string path, SourceText source, int offset, YamlNode node, ValueTypeModel type, Action<Diagnostic> report, string field)
    {
        if (IsNull(node))
        {
            if (!type.AllowsNull)
                report(Diagnostic.Create(Conversion, NodeLocation(path, source, offset, node), $"Field '{field}' does not allow null."));
            return;
        }
        if (type.Element is { } element)
        {
            ValidateSequence(path, source, offset, node, element, report, field);
            return;
        }
        if (type.SpecialType == SpecialType.System_Object)
        {
            ValidateUntypedNode(path, source, offset, node, report);
            return;
        }
        if (type.DictionaryValue is { } value)
        {
            if (node.Kind != MarkdownYamlKind.Mapping)
            {
                Invalid(path, source, offset, node, report, field, "Expected a mapping.");
                return;
            }
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in node.Entries)
            {
                var key = pair.Key;
                if (key.Kind != MarkdownYamlKind.Scalar || IsNull(key) || !keys.Add((key.Value ?? string.Empty).Normalize(NormalizationForm.FormC)))
                    report(Diagnostic.Create(StrictYaml, NodeLocation(path, source, offset, pair.Key), "Dictionary keys must be unique non-null strings."));
                ValidateValue(path, source, offset, pair.Value, value, report, field);
            }
            return;
        }
        if (type.EnumNames is { } names)
        {
            if (node.Kind != MarkdownYamlKind.Scalar || !(ScalarValid(node.Value, type)
                || node.Value is not null && node.Value.Split(',').All(part => names.Items.Contains(part.Trim(), StringComparer.Ordinal))))
                Invalid(path, source, offset, node, report, field, "Invalid enum value.");
            return;
        }
        if (!type.IsScalar)
        {
            ValidateNode(path, source, offset, node, type, report, field);
            return;
        }
        if (node.Kind != MarkdownYamlKind.Scalar || !ScalarValid(node.Value, type))
            Invalid(path, source, offset, node, report, field, "Value cannot be converted to the declared type.");
    }

    private void ValidateSequence(string path, SourceText source, int offset, YamlNode node, ValueTypeModel element, Action<Diagnostic> report, string field)
    {
        if (node.Kind != MarkdownYamlKind.Sequence)
        {
            Invalid(path, source, offset, node, report, field, "Expected a sequence.");
            return;
        }
        foreach (var item in node.Children)
            ValidateValue(path, source, offset, item, element, report, field);
    }

    private static void ValidateUntypedNode(string path, SourceText source, int offset, YamlNode node, Action<Diagnostic> report)
    {
        if (node.Kind == MarkdownYamlKind.Mapping)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in node.Entries)
            {
                var key = pair.Key;
                if (key.Kind != MarkdownYamlKind.Scalar || IsNull(key) || !keys.Add((key.Value ?? string.Empty).Normalize(NormalizationForm.FormC)))
                    report(Diagnostic.Create(StrictYaml, NodeLocation(path, source, offset, pair.Key), "Mapping keys must be unique non-null strings."));
                ValidateUntypedNode(path, source, offset, pair.Value, report);
            }
        }
        else if (node.Kind == MarkdownYamlKind.Sequence)
            foreach (var item in node.Children)
                ValidateUntypedNode(path, source, offset, item, report);
    }

    private static bool ScalarValid(string? value, ValueTypeModel type)
    {
        if (value is null)
            return false;
        if (type.SpecialType == SpecialType.System_String || type.SpecialType == SpecialType.System_Object)
            return true;
        if (type.SpecialType == SpecialType.System_Boolean)
            return bool.TryParse(value, out _);
        if (type.SpecialType == SpecialType.System_Char)
            return value.Length == 1;
        if (type.SpecialType == SpecialType.System_SByte)
            return sbyte.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        if (type.SpecialType == SpecialType.System_Byte)
            return byte.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        if (type.SpecialType == SpecialType.System_Int16)
            return short.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        if (type.SpecialType == SpecialType.System_Int32)
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        if (type.SpecialType == SpecialType.System_UInt16)
            return ushort.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        if (type.SpecialType == SpecialType.System_UInt32)
            return uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        if (type.SpecialType == SpecialType.System_UInt64)
            return ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        if (type.SpecialType == SpecialType.System_Int64)
            return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        if (type.SpecialType == SpecialType.System_Single)
            return float.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _);
        if (type.SpecialType == SpecialType.System_Double)
            return double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _);
        if (type.SpecialType == SpecialType.System_Decimal)
            return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _);
        if (type.SpecialType == SpecialType.System_DateTime)
            return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _);
        var name = type.Name;
        if (name is "System.DateOnly" or "System.TimeOnly")
        {
            var method = name == "System.DateOnly" ? DateOnlyParser : TimeOnlyParser;
            if (method is null)
                throw new NotSupportedException("Static DateOnly/TimeOnly validation requires a modern .NET compiler host. Use dotnet build.");
            return (bool)method.Invoke(null, new object?[] { value, CultureInfo.InvariantCulture, DateTimeStyles.None, null })!;
        }
        if (name == "System.DateTimeOffset")
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _);
        if (name == "System.TimeSpan")
            return TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out _);
        if (name == "System.Guid")
            return Guid.TryParseExact(value, "D", out _);
        if (name == "System.Uri")
            return Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out _);
        return true;
    }

    private static bool IsNull(YamlNode node) =>
        node.Kind == MarkdownYamlKind.Scalar && node.ScalarKind == YamlScalarKind.Null;

    private static void Invalid(string path, SourceText source, int offset, YamlNode node, Action<Diagnostic> report, string field, string message) =>
        report(Diagnostic.Create(Conversion, NodeLocation(path, source, offset, node), $"{field}: {message}"));

    private static Location NodeLocation(string path, SourceText source, int offset, YamlNode node) =>
        Location(path, source, offset + node.RawSpan.Start, node.RawSpan.Length);

    private static System.Reflection.MethodInfo? DateTimeParser(string name)
    {
        var type = Type.GetType(name);
        return type?.GetMethod("TryParse", new[] { typeof(string), typeof(IFormatProvider), typeof(DateTimeStyles), type.MakeByRefType() });
    }

    private static Location Location(string path, SourceText source, int offset, int length)
    {
        var safe = Math.Min(Math.Max(offset, 0), source.Length);
        var span = new TextSpan(safe, Math.Min(length, source.Length - safe));
        return Microsoft.CodeAnalysis.Location.Create(path, span, source.Lines.GetLinePositionSpan(span));
    }
}
