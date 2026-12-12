using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.SoftDelete;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>A soft delete keeps the owner's owned collections, so a restore finds them again.</summary>
public sealed class SoftDeleteOwnedCollectionTests
{
    [Fact]
    public async Task SoftDeletingAnOwner_ShouldKeepItsOwnedCollectionRows()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<OrderContext>().UseSqlite(connection).AddInterceptors(new SoftDeleteInterceptor(TimeProvider.System)).Options;
        await using var context = new OrderContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Orders.Add(new Order { Id = 1, Lines = [new OrderLine { Sku = "a" }, new OrderLine { Sku = "b" }] });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var order = await context.Orders.SingleAsync();
        context.Orders.Remove(order);
        await context.SaveChangesAsync();

        context.ChangeTracker.Clear();
        Assert.NotNull((await context.Orders.IgnoreQueryFilters().SingleAsync()).DeletedAt);
        Assert.Equal(2, await context.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM order_lines").SingleAsync());
    }

    private sealed class Order : IDeletedTimeAuditable
    {
        public int Id { get; set; }

        public DateTimeOffset? DeletedAt { get; set; }

        public List<OrderLine> Lines { get; set; } = [];
    }

    private sealed class OrderLine
    {
        public string Sku { get; set; } = string.Empty;
    }

    private sealed class OrderContext(DbContextOptions<OrderContext> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Order>(entity =>
            {
                entity.ToTable("orders");
                entity.HasKey(order => order.Id);
                entity.OwnsMany(order => order.Lines, lines =>
                {
                    lines.ToTable("order_lines");
                    lines.WithOwner().HasForeignKey("OrderId");
                    lines.HasKey("OrderId", nameof(OrderLine.Sku));
                });
            });
    }
}
