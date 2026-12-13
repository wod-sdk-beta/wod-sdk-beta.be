using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Tenancy.Core;
using WoD.Sdk.Beta.Be.Tenancy.PerRow;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>Verifies that <see cref="TenancyConventionOptions.RequireTenant"/> turns a tenant-less write into a failure.</summary>
public sealed class TenantRequireTenantTests
{
    [Theory]
    [InlineData(EntityState.Added)]
    [InlineData(EntityState.Modified)]
    [InlineData(EntityState.Deleted)]
    public async Task Stamp_ShouldThrow_WhenRequireTenantIsOnAndNoTenantIsSet(EntityState state)
    {
        await using var connection = await SeededAsync();
        var interceptor = new TenantStampInterceptor(new AmbientTenantContext(), new TenancyConventionOptions { RequireTenant = true });
        await using var context = new RequireContext(Options(connection, interceptor));

        Stage(context, state);
        var action = () => context.SaveChangesAsync();

        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("*RequireTenant*");
    }

    [Fact]
    public async Task Stamp_ShouldAllowTenantlessWrites_WhenRequireTenantIsOff()
    {
        await using var connection = await SeededAsync();
        var interceptor = new TenantStampInterceptor(new AmbientTenantContext(), new TenancyConventionOptions());
        await using var context = new RequireContext(Options(connection, interceptor));

        Stage(context, EntityState.Added);

        (await context.SaveChangesAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(EntityState.Added)]
    [InlineData(EntityState.Modified)]
    [InlineData(EntityState.Deleted)]
    public async Task AddTenantRowStamping_ShouldHonourRequireTenant_FromAddTenancy(EntityState state)
    {
        await using var provider = BuildProvider(requireTenant: true);
        await using var connection = await SeededAsync();
        await using var context = new RequireContext(Options(connection, provider.GetRequiredService<TenantStampInterceptor>()));

        Stage(context, state);
        var action = () => context.SaveChangesAsync();

        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("*RequireTenant*");
    }

    [Fact]
    public async Task AddTenantRowStamping_ShouldAllowTenantlessWrites_WhenAddTenancyLeavesRequireTenantOff()
    {
        await using var provider = BuildProvider(requireTenant: false);
        await using var connection = await SeededAsync();
        await using var context = new RequireContext(Options(connection, provider.GetRequiredService<TenantStampInterceptor>()));

        Stage(context, EntityState.Added);

        (await context.SaveChangesAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("tenant-a")]
    public async Task Save_ShouldNotThrow_ForANonTenantContext_WhenTheInterceptorIsRegistered(string? tenant)
    {
        await using var provider = BuildProvider(requireTenant: true);
        var ambient = provider.GetRequiredService<AmbientTenantContext>();
        if (tenant is not null) ambient.Set(tenant);
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<PlainContext>()
            .UseSqlite(connection)
            .AddInterceptors(provider.GetRequiredService<TenantStampInterceptor>())
            .Options;
        await using var context = new PlainContext(options);
        await context.Database.EnsureCreatedAsync();
        var plain = new Plain { Id = Guid.NewGuid(), Name = "first" };
        context.Plains.Add(plain);

        (await context.SaveChangesAsync()).Should().Be(1);

        plain.Name = "second";
        (await context.SaveChangesAsync()).Should().Be(1);
        context.Plains.Remove(plain);
        (await context.SaveChangesAsync()).Should().Be(1);
        ambient.Clear();
    }

    private static ServiceProvider BuildProvider(bool requireTenant)
    {
        var services = new ServiceCollection();
        services.AddTenancy(options => options.RequireTenant = requireTenant).AddTenantRowStamping();
        return services.BuildServiceProvider();
    }

    private static void Stage(RequireContext context, EntityState state)
    {
        var row = new Row { Id = state == EntityState.Added ? Guid.NewGuid() : SeedId, TenantId = "tenant-a", Value = "v" };
        context.Entry(row).State = state;
    }

    private static readonly Guid SeedId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    private static async Task<SqliteConnection> SeededAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var seed = new RequireContext(Options(connection));
        await seed.Database.EnsureCreatedAsync();
        seed.Rows.Add(new Row { Id = SeedId, TenantId = "tenant-a", Value = "v" });
        await seed.SaveChangesAsync();
        return connection;
    }

    private static DbContextOptions<RequireContext> Options(SqliteConnection connection, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
        => new DbContextOptionsBuilder<RequireContext>().UseSqlite(connection).AddInterceptors(interceptors).Options;

    private sealed record Row : IEntityWithId<Guid>, IHasTenant<string>
    {
        public required Guid Id { get; init; }
        public required string TenantId { get; set; }
        public required string Value { get; set; }
    }

    private sealed record Plain
    {
        public required Guid Id { get; init; }
        public required string Name { get; set; }
    }

    private sealed class PlainContext(DbContextOptions<PlainContext> options) : DbContext(options)
    {
        internal DbSet<Plain> Plains => Set<Plain>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Plain>(entity => entity.HasKey(value => value.Id));
    }

    private sealed class RequireContext(DbContextOptions<RequireContext> options) : DbContext(options)
    {
        internal DbSet<Row> Rows => Set<Row>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Row>(entity => entity.HasKey(value => value.Id));
    }
}
