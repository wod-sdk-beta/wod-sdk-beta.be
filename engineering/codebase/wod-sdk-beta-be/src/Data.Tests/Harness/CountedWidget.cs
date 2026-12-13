using WoD.Sdk.Beta.Be.Data.Abstractions;

namespace WoD.Sdk.Beta.Be.Data.Tests.Harness;

/// <summary>A widget guarded by a nullable <see cref="int"/> counter, declared through an entity spec, not <see cref="IVersioned"/>.</summary>
public sealed class CountedWidget : IEntityWithId<Guid>, IHasTableName
{
    public static string TableName => "counted_widgets";

    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int? Counter { get; set; }
}
