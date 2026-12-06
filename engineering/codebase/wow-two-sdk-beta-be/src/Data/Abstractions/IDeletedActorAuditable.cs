namespace WoW.Two.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Defines an entity with deletion actor attribution.</summary>
/// <remarks>Set together with <see cref="IDeletedTimeAuditable.DeletedAt"/> and cleared together with it on restore; a live row has no deleter.</remarks>
/// <typeparam name="TActorId">The actor-id type.</typeparam>
public interface IDeletedActorAuditable<TActorId> : IEntity where TActorId : struct
{
    /// <summary>Gets or sets the actor id that soft-deleted the entity, or null while it is live.</summary>
    TActorId? DeletedBy { get; set; }
}

/// <summary>Defines an entity with deletion actor attribution by <see cref="Guid"/> id.</summary>
public interface IDeletedActorAuditable : IDeletedActorAuditable<Guid>;
