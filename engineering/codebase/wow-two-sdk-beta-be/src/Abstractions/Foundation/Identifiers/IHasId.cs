namespace WoW.Two.Sdk.Beta.Be.Foundation.Identifiers;

/// <summary>Defines an object with an identifier.</summary>
/// <typeparam name="TId">The identifier type.</typeparam>
public interface IHasId<out TId> where TId : notnull
{
    /// <summary>Gets the identifier.</summary>
    TId Id { get; }
}
