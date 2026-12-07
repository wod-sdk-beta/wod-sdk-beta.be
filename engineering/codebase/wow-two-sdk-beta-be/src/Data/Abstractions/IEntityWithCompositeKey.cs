namespace WoW.Two.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Defines an entity with a primary key spanning two or more columns.</summary>
/// <remarks>
/// The shape a join or link row takes. The provider keys on the real columns, so the key is declared in the
/// entity configuration rather than exposed as a member.
/// </remarks>
public interface IEntityWithCompositeKey : IEntity;
