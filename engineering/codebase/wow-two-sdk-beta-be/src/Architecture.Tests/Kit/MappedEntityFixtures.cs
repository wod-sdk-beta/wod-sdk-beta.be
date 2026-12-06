using Microsoft.EntityFrameworkCore;

namespace WoW.Two.Sdk.Beta.Be.Architecture.Tests.Kit;

/// <summary>An EF model with badly named entities for <see cref="MappedEntityNamingTestBaseTests"/>.</summary>
public static class MappedEntityFixtures
{
    /// <summary>Full-name prefix of every fixture type, nested types included.</summary>
    public const string Prefix = "WoW.Two.Sdk.Beta.Be.Architecture.Tests.Kit.MappedEntityFixtures+";

    /// <summary>A badly named entity: the base must report it.</summary>
    public sealed class OrderRow
    {
        /// <summary>Gets or sets the key.</summary>
        public int Id { get; set; }

        /// <summary>Gets or sets the owned address — an owned type is named by its owner, so the base leaves it alone.</summary>
        public AddressRow ShipTo { get; set; } = new();

        /// <summary>Gets the many-to-many tags; the join rides in a shared-type entity the base also leaves alone.</summary>
        public List<TagEntity> Tags { get; } = [];
    }

    /// <summary>A second badly named entity.</summary>
    public sealed class ShipmentRow
    {
        /// <summary>Gets or sets the key.</summary>
        public int Id { get; set; }
    }

    /// <summary>A badly named type that the model owns.</summary>
    public sealed class AddressRow
    {
        /// <summary>Gets or sets the street.</summary>
        public string Street { get; set; } = string.Empty;
    }

    /// <summary>A rightly named entity: the base must leave it alone.</summary>
    public sealed class TagEntity
    {
        /// <summary>Gets or sets the key.</summary>
        public int Id { get; set; }
    }

    /// <summary>The context under test; no table is ever created.</summary>
    public sealed class FixtureContext(DbContextOptions<FixtureContext> options) : DbContext(options)
    {
        /// <summary>Builds options for a provider pointed at a host that does not exist, so a connection attempt fails loudly.</summary>
        /// <returns>The options.</returns>
        public static DbContextOptions<FixtureContext> NoHostOptions() =>
            new DbContextOptionsBuilder<FixtureContext>()
                .UseNpgsql("Host=127.0.0.1;Port=1;Database=unused;Timeout=1")
                .Options;

        /// <inheritdoc />
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<OrderRow>(order =>
            {
                order.OwnsOne(o => o.ShipTo);
                order.HasMany(o => o.Tags).WithMany().UsingEntity("OrderTags"); // a shared-type Dictionary<string, object> join named "OrderTags"
            });
            modelBuilder.Entity<ShipmentRow>();
        }
    }
}
