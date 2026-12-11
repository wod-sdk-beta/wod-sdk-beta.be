namespace WoD.Sdk.Beta.Be.Foundation.Identifiers;

/// <summary>Defines an object with a string key.</summary>
public interface IHasKey : IHasKey<string>
{
}

/// <summary>Defines an object with a key.</summary>
/// <typeparam name="TKey">The key type.</typeparam>
public interface IHasKey<out TKey> where TKey : notnull
{
    /// <summary>Gets the key.</summary>
    TKey Key { get; }
}
