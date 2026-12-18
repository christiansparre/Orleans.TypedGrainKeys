namespace Orleans;

/// <summary>
/// Lists a grain key name used by a key in this assembly. The generator adds one for every <see cref="GrainKeyAttribute"/>
/// key, and for every hand-written <see cref="ITypedGrainKey{TSelf}"/> whose <c>GrainKeyName</c> is a constant.
/// The analyzer reads these from referenced assemblies to report duplicate names across projects (<c>TGK010</c>, <c>TGK012</c>),
/// and <see cref="GrainKeyNames"/> reads them at runtime.
/// </summary>
/// <remarks>Add it yourself for a hand-written key whose name isn't a constant. <paramref name="name"/> must match the key's <c>GrainKeyName</c>.</remarks>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class GrainKeyNameAttribute(string name, Type keyType) : Attribute
{
    /// <summary>The key's name, as returned by its <c>GrainKeyName</c>.</summary>
    public string Name { get; } = name;

    /// <summary>The key type.</summary>
    public Type KeyType { get; } = keyType;
}
