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
public sealed partial class ReflectionContentFrontMatterBinder<TFrontMatter>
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
}
