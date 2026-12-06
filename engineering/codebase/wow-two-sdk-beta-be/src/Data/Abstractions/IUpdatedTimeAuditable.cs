namespace WoW.Two.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Defines an entity with an update timestamp.</summary>
public interface IUpdatedTimeAuditable : IEntity
{
    /// <summary>Gets or sets the timestamp when the entity was last updated.</summary>
    DateTimeOffset UpdatedAt { get; set; }
}
