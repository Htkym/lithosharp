using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using LithoSharp.Inspection;

namespace LithoSharp.Content;

public sealed partial class ReflectionContentFrontMatterBinder<TFrontMatter>
{
    private bool TryConvert(
        object? input,
        Type targetType,
        NullabilityInfo? nullability,
        string fieldPath,
        Diagnostics.SiteSourceLocation? fallbackLocation,
        List<Diagnostics.SiteDiagnostic> diagnostics,
        out object? converted)
    {
        var location = LocatedYamlValue.GetLocation(input) ?? fallbackLocation;
        input = LocatedYamlValue.Unwrap(input);
        if (input is null)
        {
            converted = null;
            if (AllowsNull(targetType, nullability))
            {
                return true;
            }

            diagnostics.Add(Diagnostic(
                ContentFrontMatterDiagnosticIds.NullNotAllowed,
                $"Front matter field '{fieldPath}' does not allow null.",
                location));
            return false;
        }

        var nullableType = Nullable.GetUnderlyingType(targetType);
        if (nullableType is not null)
        {
            return TryConvert(
                input,
                nullableType,
                nullability?.GenericTypeArguments.FirstOrDefault(),
                fieldPath,
                location,
                diagnostics,
                out converted);
        }

        if (targetType == typeof(object))
        {
            converted = ContentScalarConversion.UnwrapTree(input);
            return true;
        }

        if (targetType.IsInstanceOfType(input))
        {
            converted = input;
            return true;
        }

        if (TryGetDictionaryValueType(targetType, out var dictionaryValueType)
            && input is IReadOnlyDictionary<string, object?> mapping)
        {
            return TryConvertDictionary(
                mapping,
                targetType,
                dictionaryValueType,
                nullability,
                fieldPath,
                location,
                diagnostics,
                out converted);
        }

        if (TryGetSequenceElementType(targetType, out var elementType)
            && input is IEnumerable sequence
            && input is not string
            && input is not IReadOnlyDictionary<string, object?>)
        {
            return TryConvertSequence(
                sequence,
                targetType,
                elementType,
                nullability,
                fieldPath,
                location,
                diagnostics,
                out converted);
        }

        if (input is IReadOnlyDictionary<string, object?> nestedValues
            && !IsScalarType(targetType))
        {
            var nestedPlan = ReflectionBindingPlan.Create(targetType);
            converted = BindObject(nestedPlan, nestedValues, location, diagnostics);
            return true;
        }

        if (TryConvertScalar(input, targetType, out converted))
        {
            return true;
        }

        diagnostics.Add(Diagnostic(
            ContentFrontMatterDiagnosticIds.InvalidValue,
            $"Front matter field '{fieldPath}' cannot be converted to '{targetType.Name}'.",
            location));
        return false;
    }

    private bool TryConvertDictionary(
        IReadOnlyDictionary<string, object?> mapping,
        Type targetType,
        Type valueType,
        NullabilityInfo? nullability,
        string fieldPath,
        Diagnostics.SiteSourceLocation? location,
        List<Diagnostics.SiteDiagnostic> diagnostics,
        out object? converted)
    {
        var concreteType = typeof(Dictionary<,>).MakeGenericType(typeof(string), valueType);
        var dictionary = (IDictionary)Activator.CreateInstance(concreteType)!;
        var success = true;
        foreach (var pair in mapping)
        {
            if (TryConvert(
                pair.Value,
                valueType,
                nullability?.GenericTypeArguments.ElementAtOrDefault(1),
                $"{fieldPath}.{pair.Key}",
                GetValueLocation(mapping, pair.Key, location),
                diagnostics,
                out var item))
            {
                dictionary.Add(pair.Key, item);
            }
            else
            {
                success = false;
            }
        }

        converted = targetType.IsAssignableFrom(concreteType)
            ? dictionary
            : null;
        if (converted is null)
        {
            diagnostics.Add(Diagnostic(
                ContentFrontMatterDiagnosticIds.InvalidValue,
                $"Front matter field '{fieldPath}' cannot be assigned to '{targetType.Name}'.",
                location));
        }

        return success && converted is not null;
    }

    private bool TryConvertSequence(
        IEnumerable sequence,
        Type targetType,
        Type elementType,
        NullabilityInfo? nullability,
        string fieldPath,
        Diagnostics.SiteSourceLocation? location,
        List<Diagnostics.SiteDiagnostic> diagnostics,
        out object? converted)
    {
        var values = sequence.Cast<object?>().ToArray();
        var array = Array.CreateInstance(elementType, values.Length);
        var success = true;
        for (var index = 0; index < values.Length; index++)
        {
            if (TryConvert(
                values[index],
                elementType,
                nullability?.ElementType ?? nullability?.GenericTypeArguments.FirstOrDefault(),
                $"{fieldPath}[{index}]",
                sequence is LocatedYamlSequence located ? located.GetItemLocation(index) : location,
                diagnostics,
                out var item))
            {
                array.SetValue(item, index);
            }
            else
            {
                success = false;
            }
        }

        if (targetType.IsArray)
        {
            converted = array;
            return success;
        }

        var listType = typeof(List<>).MakeGenericType(elementType);
        var list = (IList)Activator.CreateInstance(listType)!;
        foreach (var item in array)
        {
            list.Add(item);
        }

        converted = targetType.IsAssignableFrom(listType)
            ? list
            : null;
        if (converted is null)
        {
            diagnostics.Add(Diagnostic(
                ContentFrontMatterDiagnosticIds.InvalidValue,
                $"Front matter field '{fieldPath}' cannot be assigned to '{targetType.Name}'.",
                location));
        }

        return success && converted is not null;
    }

    private static bool TryConvertScalar(object input, Type targetType, out object? converted)
    {
        if (targetType.IsEnum)
        {
            return Enum.TryParse(targetType, input as string ?? Convert.ToString(input, CultureInfo.InvariantCulture),
                ignoreCase: false, out converted);
        }
        return ContentScalarConversion.TryConvertScalar(input, targetType, out converted);
    }
    private static bool AllowsNull(Type type, NullabilityInfo? nullability) =>
        Nullable.GetUnderlyingType(type) is not null
        || (!type.IsValueType && nullability?.WriteState != NullabilityState.NotNull);

    private static bool IsScalarType(Type type) =>
        type.IsPrimitive
        || type.IsEnum
        || type == typeof(string)
        || type == typeof(decimal)
        || type == typeof(Guid)
        || type == typeof(DateTime)
        || type == typeof(DateTimeOffset)
        || type == typeof(DateOnly)
        || type == typeof(TimeOnly)
        || type == typeof(TimeSpan)
        || type == typeof(Uri);

    private static bool TryGetSequenceElementType(Type type, out Type elementType)
    {
        if (type.IsArray)
        {
            elementType = type.GetElementType()!;
            return true;
        }

        var sequenceType = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type
            : type.GetInterfaces().FirstOrDefault(static candidate =>
                candidate.IsGenericType
                && candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        elementType = sequenceType?.GetGenericArguments()[0] ?? typeof(object);
        return sequenceType is not null;
    }

    private static bool TryGetDictionaryValueType(Type type, out Type valueType)
    {
        var dictionaryType = type.IsGenericType
            && IsDictionaryType(type.GetGenericTypeDefinition())
            ? type
            : type.GetInterfaces().FirstOrDefault(static candidate =>
                candidate.IsGenericType
                && IsDictionaryType(candidate.GetGenericTypeDefinition()));
        if (dictionaryType is null || dictionaryType.GetGenericArguments()[0] != typeof(string))
        {
            valueType = typeof(object);
            return false;
        }

        valueType = dictionaryType.GetGenericArguments()[1];
        return true;
    }

    private static bool IsDictionaryType(Type type) =>
        type == typeof(IReadOnlyDictionary<,>)
        || type == typeof(IDictionary<,>);

    private static Diagnostics.SiteSourceLocation? GetKeyLocation(
        IReadOnlyDictionary<string, object?> values,
        string key,
        Diagnostics.SiteSourceLocation? fallback) =>
        values is LocatedYamlMapping mapping ? mapping.GetKeyLocation(key) : fallback;

    private static Diagnostics.SiteSourceLocation? GetValueLocation(
        IReadOnlyDictionary<string, object?> values,
        string key,
        Diagnostics.SiteSourceLocation? fallback) =>
        values is LocatedYamlMapping mapping ? mapping.GetValueLocation(key) : fallback;

    private static Diagnostics.SiteDiagnostic Diagnostic(
        string id,
        string message,
        Diagnostics.SiteSourceLocation? location) =>
        new(id, Diagnostics.SiteDiagnosticSeverity.Error, message, location);
}
