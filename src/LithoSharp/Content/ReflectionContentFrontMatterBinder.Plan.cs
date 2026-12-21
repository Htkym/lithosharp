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
