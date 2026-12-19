namespace Orleans;

/// <summary>A grain interface whose string key is an encoded <typeparamref name="TGrainKey"/>.</summary>
/// <typeparam name="TGrainKey">The typed key that identifies the grain.</typeparam>
public interface IGrainWithTypedKey<TGrainKey> : IGrainWithStringKey where TGrainKey : ITypedGrainKey<TGrainKey>;