namespace WoW.Two.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Defines an entity with update actor attribution.</summary>
/// <typeparam name="TActorId">The actor-id type.</typeparam>
public interface IUpdatedActorAuditable<TActorId> : IEntity where TActorId : struct
{
    /// <summary>Gets or sets the actor id that last updated the entity.</summary>
    TActorId UpdatedBy { get; set; }
}

/// <summary>Defines an entity with update actor attribution by <see cref="Guid"/> id.</summary>
public interface IUpdatedActorAuditable : IUpdatedActorAuditable<Guid>;
