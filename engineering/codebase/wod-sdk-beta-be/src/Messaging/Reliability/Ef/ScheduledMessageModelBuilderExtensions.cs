using Microsoft.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>Model-builder extension registering the scheduled-message entity mapping.</summary>
public static class ScheduledMessageModelBuilderExtensions
{
    /// <summary>Map <see cref="ScheduledMessageEntity"/> into the model. Call from the context's <c>OnModelCreating</c> when using the EF scheduled delivery.</summary>
    /// <param name="modelBuilder">The model builder.</param>
    public static ModelBuilder ApplyScheduledMessageModel(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfiguration(new ScheduledMessageConfiguration());
        return modelBuilder;
    }
}
