#if !NET11_0_OR_GREATER
namespace System.Runtime.CompilerServices;

internal interface IUnion
{
    object? Value { get; }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
internal sealed class UnionAttribute : Attribute;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class IsClosedTypeAttribute : Attribute
{
    public Type[] DerivedTypes { get; set; } = [];
}
#endif
