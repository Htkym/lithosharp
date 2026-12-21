using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using LithoSharp.Inspection;

namespace LithoSharp.Content;

internal static class ContentFrontMatterDiagnosticIds
{
    public const string UnknownField = "LSC101";

    public const string NullNotAllowed = "LSC102";

    public const string InvalidValue = "LSC103";

    public const string MissingRequiredField = "LSC104";

    public const string ConditionalRequiredField = "LSC105";
}

/// <summary>Requires a public parameterless constructor. Uses snake_case unless ContentName supplies a name; absent members keep constructor/initializer values.</summary>
internal sealed class ReflectionContentFrontMatterBinder<TFrontMatter>
    : IContentFrontMatterBinder<TFrontMatter>
    where TFrontMatter : notnull
{
    private readonly ReflectionBindingPlan _plan;

    public ReflectionContentFrontMatterBinder(bool rejectUnknownFields = true)
    {
        RejectUnknownFields = rejectUnknownFields;
        _plan = ReflectionBindingPlan.Create(typeof(TFrontMatter));
    }

    public bool RejectUnknownFields { get; }

    /// <inheritdoc />
    public ContentParseResult<TFrontMatter> Bind(
        IReadOnlyDictionary<string, object?> values,
        Diagnostics.SiteSourceLocation? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(values);

        var diagnostics = new List<Diagnostics.SiteDiagnostic>();
        var value = BindObject(_plan, values, sourceLocation, diagnostics);
        return diagnostics.Count == 0
            ? ContentParseResult<TFrontMatter>.Success((TFrontMatter)value)
            : ContentParseResult<TFrontMatter>.Failure(diagnostics);
    }

    /// <summary>Shares the validation binding plan; completion keys are not a separate hard-coded list.</summary>
    internal FrontMatterSchema DescribeSchema(string name, bool isBuiltIn) =>
        DescribeObject(typeof(TFrontMatter), name, isBuiltIn, _plan, RejectUnknownFields, new HashSet<Type>());

    private static FrontMatterSchema DescribeObject(
        Type root, string name, bool isBuiltIn, ReflectionBindingPlan plan, bool rejectUnknown, HashSet<Type> stack)
    {
        stack.Add(root);
        try
        {
            var fields = plan.Members.Values.OrderBy(member => member.YamlName, StringComparer.Ordinal)
                .Select(member => DescribeField(member, stack)).ToArray();
            return new FrontMatterSchema(name, isBuiltIn, root, rejectUnknown, fields);
        }
        finally
        {
            stack.Remove(root);
        }
    }

    private static FrontMatterFieldInfo DescribeField(
        ReflectionBindingMember member, HashSet<Type> stack)
    {
        var valueType = Nullable.GetUnderlyingType(member.ValueType) ?? member.ValueType;
        var allowsNull = AllowsNull(member.ValueType, member.Nullability);
        var required = member.IsRequired;
        var buildRequired = !required && !allowsNull && !member.ValueType.IsValueType;
        var descriptionAttribute = member.Member.CustomAttributes.FirstOrDefault(attribute => attribute.AttributeType == typeof(DescriptionAttribute));
        var description = descriptionAttribute?.ConstructorArguments.FirstOrDefault().Value as string;
        var obsolete = member.Member.GetCustomAttribute<ObsoleteAttribute>();
        var deprecated = obsolete is not null;
        if (valueType.IsEnum)
        {
            return new FrontMatterFieldInfo(member.YamlName, "enum", null, required, allowsNull,
                Enum.GetNames(valueType), deprecated, obsolete?.Message, description, [], buildRequired);
        }
        if (IsScalarType(valueType))
        {
            return new FrontMatterFieldInfo(member.YamlName, FriendlyScalarName(valueType), null, required,
                allowsNull, [], deprecated, obsolete?.Message, description, [], buildRequired);
        }
        if (valueType == typeof(object))
        {
            return new FrontMatterFieldInfo(member.YamlName, "any", null, required,
                allowsNull, [], deprecated, obsolete?.Message, description, [], buildRequired);
        }
        if (TryGetDictionaryValueType(valueType, out var dictionaryValueType))
        {
            var value = Nullable.GetUnderlyingType(dictionaryValueType) ?? dictionaryValueType;
            return new FrontMatterFieldInfo(member.YamlName, "dictionary", FriendlyName(value), required,
                allowsNull, [], deprecated, obsolete?.Message, description, NestedFields(value, stack), buildRequired);
        }
        if (TryGetSequenceElementType(valueType, out var elementType))
        {
            var element = Nullable.GetUnderlyingType(elementType) ?? elementType;
            return new FrontMatterFieldInfo(member.YamlName, "array", FriendlyName(element), required,
                allowsNull, [], deprecated, obsolete?.Message, description, NestedFields(element, stack), buildRequired);
        }
        return new FrontMatterFieldInfo(member.YamlName, "object", null, required,
            allowsNull, [], deprecated, obsolete?.Message, description, NestedFields(valueType, stack), buildRequired);
    }

    private static IReadOnlyList<FrontMatterFieldInfo> NestedFields(Type type, HashSet<Type> stack)
    {
        if (type == typeof(object) || type.IsEnum || IsScalarType(type) || stack.Contains(type))
        {
            return [];
        }
        stack.Add(type);
        try
        {
            var nested = ReflectionBindingPlan.Create(type);
            return nested.Members.Values.OrderBy(member => member.YamlName, StringComparer.Ordinal)
                .Select(member => DescribeField(member, stack)).ToArray();
        }
        finally
        {
            stack.Remove(type);
        }
    }

    private static string FriendlyName(Type type)
    {
        if (type.IsEnum)
        {
            return "enum";
        }
        if (IsScalarType(type))
        {
            return FriendlyScalarName(type);
        }
        if (type == typeof(object))
        {
            return "any";
        }
        if (TryGetDictionaryValueType(type, out _))
        {
            return "dictionary";
        }
        if (TryGetSequenceElementType(type, out _))
        {
            return "array";
        }
        return "object";
    }

    private static string FriendlyScalarName(Type type)
    {
        if (type == typeof(bool))
        {
            return "boolean";
        }
        if (type == typeof(sbyte) || type == typeof(byte) || type == typeof(short) || type == typeof(ushort)
            || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong))
        {
            return "integer";
        }
        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
        {
            return "number";
        }
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset))
        {
            return "date-time";
        }
        if (type == typeof(DateOnly))
        {
            return "date";
        }
        if (type == typeof(TimeOnly))
        {
            return "time";
        }
        if (type == typeof(Guid))
        {
            return "uuid";
        }
        if (type == typeof(Uri))
        {
            return "uri";
        }
        return "string";
    }

    private object BindObject(
        ReflectionBindingPlan plan,
        IReadOnlyDictionary<string, object?> values,
        Diagnostics.SiteSourceLocation? sourceLocation,
        List<Diagnostics.SiteDiagnostic> diagnostics)
    {
        var instance = plan.CreateInstance();
        var assignedNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var pair in values)
        {
            if (!plan.Members.TryGetValue(pair.Key, out var member))
            {
                if (RejectUnknownFields)
                {
                    diagnostics.Add(Diagnostic(
                        ContentFrontMatterDiagnosticIds.UnknownField,
                        $"Unknown front matter field '{pair.Key}'.",
                        GetKeyLocation(values, pair.Key, sourceLocation)));
                }

                continue;
            }

            assignedNames.Add(pair.Key);
            var location = GetValueLocation(values, pair.Key, sourceLocation);
            if (TryConvert(
                pair.Value,
                member.ValueType,
                member.Nullability,
                pair.Key,
                location,
                diagnostics,
                out var converted))
            {
                try
                {
                    member.SetValue(instance, converted);
                }
                catch (TargetInvocationException exception)
                    when (exception.InnerException is ArgumentException
                        or FormatException
                        or InvalidOperationException)
                {
                    diagnostics.Add(Diagnostic(
                        ContentFrontMatterDiagnosticIds.InvalidValue,
                        $"Front matter field '{pair.Key}' was rejected: {exception.InnerException.Message}",
                        location));
                }
                catch (ArgumentException exception)
                {
                    diagnostics.Add(Diagnostic(
                        ContentFrontMatterDiagnosticIds.InvalidValue,
                        $"Front matter field '{pair.Key}' was rejected: {exception.Message}",
                        location));
                }
            }
        }

        foreach (var member in plan.Members.Values)
        {
            foreach (var condition in member.Conditions)
            {
                if (!values.TryGetValue(condition.ConditionField, out var actual)
                    || !GeneratedContentBindingContext.ConditionalMatches(actual, condition.ExpectedValue))
                    continue;
                values.TryGetValue(member.YamlName, out var supplied);
                if (GeneratedContentBindingContext.ConditionalMissing(supplied))
                    diagnostics.Add(Diagnostic(ContentFrontMatterDiagnosticIds.ConditionalRequiredField,
                        $"Field '{member.YamlName}' is required when '{condition.ConditionField}' equals '{condition.ExpectedValue}'.",
                        values.ContainsKey(member.YamlName) ? GetValueLocation(values, member.YamlName, sourceLocation) : sourceLocation));
            }
            if (assignedNames.Contains(member.YamlName))
            {
                continue;
            }

            var current = member.GetValue(instance);
            if (member.IsRequired || (current is null && !AllowsNull(member.ValueType, member.Nullability)))
            {
                diagnostics.Add(Diagnostic(
                    ContentFrontMatterDiagnosticIds.MissingRequiredField,
                    $"Required front matter field '{member.YamlName}' is missing.",
                    sourceLocation));
            }
        }

        return instance;
    }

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

    private sealed class ReflectionBindingPlan
    {
        private ReflectionBindingPlan(
            Func<object> createInstance,
            IReadOnlyDictionary<string, ReflectionBindingMember> members)
        {
            CreateInstance = createInstance;
            Members = members;
        }

        public Func<object> CreateInstance { get; }

        public IReadOnlyDictionary<string, ReflectionBindingMember> Members { get; }

        // Plans contain only immutable type metadata, never input values or per-bind policy.
        // Weak keys avoid keeping collectible nested DTO types alive through this cache.
        private static readonly ConditionalWeakTable<Type, ReflectionBindingPlan> Plans = new();

        public static ReflectionBindingPlan Create(Type type) => Plans.GetValue(type, Build);

        private static ReflectionBindingPlan Build(Type type)
        {
            var constructor = type.IsValueType
                ? null
                : type.GetConstructor(Type.EmptyTypes)
                    ?? throw new InvalidOperationException(
                        $"Front matter type '{type.FullName}' requires a public parameterless constructor.");
            var nullability = new NullabilityInfoContext();
            var members = new Dictionary<string, ReflectionBindingMember>(StringComparer.Ordinal);

            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (property.GetIndexParameters().Length != 0
                    || property.SetMethod is not { IsPublic: true }
                    || property.GetCustomAttribute<ContentIgnoreAttribute>() is not null)
                {
                    continue;
                }

                AddMember(
                    members,
                    new ReflectionBindingMember(
                        GetYamlName(property),
                        property.PropertyType,
                        nullability.Create(property),
                        property.IsDefined(typeof(RequiredMemberAttribute)),
                        Conditions(property),
                        property.GetValue,
                        property.SetValue,
                        property));
            }

            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                if (field.IsInitOnly || field.GetCustomAttribute<ContentIgnoreAttribute>() is not null)
                {
                    continue;
                }

                AddMember(
                    members,
                    new ReflectionBindingMember(
                        GetYamlName(field),
                        field.FieldType,
                        nullability.Create(field),
                        field.IsDefined(typeof(RequiredMemberAttribute)),
                        Conditions(field),
                        field.GetValue,
                        field.SetValue,
                        field));
            }

            foreach (var member in members.Values)
                foreach (var condition in member.Conditions)
                    if (!members.ContainsKey(condition.ConditionField))
                        throw new InvalidOperationException($"Conditional field '{condition.ConditionField}' is not declared in front matter type '{type.FullName}'.");
            return new ReflectionBindingPlan(
                type.IsValueType
                    ? () => Activator.CreateInstance(type)!
                    : () => constructor!.Invoke(null),
                members);
        }

        private static IReadOnlyList<ContentRequiredWhenAttribute> Conditions(MemberInfo member) =>
            Array.AsReadOnly(Attribute.GetCustomAttributes(member, typeof(ContentRequiredWhenAttribute), inherit: true)
                .Cast<ContentRequiredWhenAttribute>().DistinctBy(condition => (condition.ConditionField, condition.ExpectedValue)).ToArray());

        private static void AddMember(
            IDictionary<string, ReflectionBindingMember> members,
            ReflectionBindingMember member)
        {
            if (!members.TryAdd(member.YamlName, member))
            {
                throw new InvalidOperationException(
                    $"Front matter type has more than one member named '{member.YamlName}'.");
            }
        }

        private static string GetYamlName(MemberInfo member)
        {
            var name = member.GetCustomAttribute<ContentNameAttribute>()?.Name
                ?? ContentMemberNaming.ToSnakeCase(member.Name);
            return name.Normalize(NormalizationForm.FormC);
        }
    }

    private sealed record ReflectionBindingMember(
        string YamlName,
        Type ValueType,
        NullabilityInfo Nullability,
        bool IsRequired,
        IReadOnlyList<ContentRequiredWhenAttribute> Conditions,
        Func<object, object?> GetValue,
        Action<object, object?> SetValue,
        MemberInfo Member);
}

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
