namespace WoW.Two.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Defines an entity with creation actor attribution.</summary>
/// <typeparam name="TActorId">The actor-id type.</typeparam>
public interface ICreatedActorAuditable<TActorId> : IEntity where TActorId : struct
{
    /// <summary>Gets or sets the actor id that created the entity; stamped once on insert and never changed.</summary>
    TActorId CreatedBy { get; set; }
}

/// <summary>Defines an entity with creation actor attribution by <see cref="Guid"/> id.</summary>
public interface ICreatedActorAuditable : ICreatedActorAuditable<Guid>;
