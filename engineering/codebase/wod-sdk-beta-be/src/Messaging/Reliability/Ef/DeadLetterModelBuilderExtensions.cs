using Microsoft.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>Model-builder extension registering the dead-letter entity mapping.</summary>
public static class DeadLetterModelBuilderExtensions
{
    /// <summary>Map <see cref="DeadLetterMessageEntity"/> into the model. Call from the context's <c>OnModelCreating</c> when using the EF dead-letter store.</summary>
    /// <param name="modelBuilder">The model builder.</param>
    public static ModelBuilder ApplyDeadLetterModel(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfiguration(new DeadLetterMessageConfiguration());
        return modelBuilder;
    }
}
