using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>EF mapping for <see cref="ScheduledMessageEntity"/> — DDL is owned by the bespoke migrator; this maps the CLR type over it.</summary>
internal sealed class ScheduledMessageConfiguration : IEntityTypeConfiguration<ScheduledMessageEntity>
{
    public void Configure(EntityTypeBuilder<ScheduledMessageEntity> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable(ScheduledMessageEntity.TableName);
        builder.HasKey(entity => entity.Id);
    }
}
