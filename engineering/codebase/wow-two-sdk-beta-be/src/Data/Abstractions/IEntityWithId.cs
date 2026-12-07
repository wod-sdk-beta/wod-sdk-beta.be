using WoW.Two.Sdk.Beta.Be.Foundation.Identifiers;

namespace WoW.Two.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Defines an entity with a primary key of type <typeparamref name="TId"/>.</summary>
/// <typeparam name="TId">The primary-key type must be non-null and equatable.</typeparam>
public interface IEntityWithId<out TId> : IEntity, IHasId<TId> where TId : notnull, IEquatable<TId>;
