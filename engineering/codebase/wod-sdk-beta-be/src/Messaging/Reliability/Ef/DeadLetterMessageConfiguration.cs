using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>EF mapping for <see cref="DeadLetterMessageEntity"/> — DDL is owned by the bespoke migrator; this maps the CLR type over it.</summary>
internal sealed class DeadLetterMessageConfiguration : IEntityTypeConfiguration<DeadLetterMessageEntity>
{
    public void Configure(EntityTypeBuilder<DeadLetterMessageEntity> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable(DeadLetterMessageEntity.TableName);
        builder.HasKey(entity => entity.MessageId);
    }
}
