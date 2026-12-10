using Microsoft.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

namespace WoD.Sdk.Beta.Be.Data.Tests.Harness;

/// <summary>An audited widget — the minimal entity the wiring and guard assertions write through.</summary>
public sealed class Widget : IEntityWithId<Guid>, ICreatedTimeAuditable, IUpdatedTimeAuditable, IHasTableName
{
    /// <summary>The table this entity maps to.</summary>
    public static string TableName => "widgets";

    /// <summary>Row id.</summary>
    public Guid Id { get; set; }

    /// <summary>A mutable payload column, so an update has something to diff.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Creation stamp, written by <c>AuditInterceptor</c>.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Modification stamp, written by <c>AuditInterceptor</c>.</summary>
    public DateTimeOffset UpdatedAt { get; set; }
}
