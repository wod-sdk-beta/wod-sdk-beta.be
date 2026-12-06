namespace WoW.Two.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Defines an entity with a creation timestamp.</summary>
public interface ICreatedTimeAuditable : IEntity
{
    /// <summary>Gets or sets the timestamp when the entity was created; stamped once on insert and never changed.</summary>
    DateTimeOffset CreatedAt { get; set; }
}
