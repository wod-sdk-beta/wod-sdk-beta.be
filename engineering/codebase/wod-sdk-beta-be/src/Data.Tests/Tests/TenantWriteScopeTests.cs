using System.Data.Common;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Tenancy.Core;
using WoD.Sdk.Beta.Be.Tenancy.PerRow;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>Verifies server-owned tenant stamping and stored-row write isolation without a read per row.</summary>
public sealed class TenantWriteScopeTests
{
    private static readonly Guid Own = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Foreign = Guid.Parse("00000000-0000-0000-0000-000000000002");

    // One ambient instance for the file: the cached EF model closes over it, and the ambient value is per async flow.
    private static readonly AmbientTenantContext Tenant = new();

    [Fact]
    public async Task Interceptor_ShouldOverwriteCreateTenant_AndRejectCrossTenantUpdate()
    {
        await using var connection = await OpenAsync();
        var options = Options<TenantContext>(connection, new TenantStampInterceptor(Tenant));
        await SeedAsync(options, Foreign, "tenant-b", "protected");

        Tenant.Set("tenant-a");
        await using (var create = new TenantContext(options))
        {
            var entity = new TenantEntity { Id = Own, TenantId = "tenant-b", Value = "created" };
            create.Entities.Add(entity);
            await create.SaveChangesAsync();
            entity.TenantId.Should().Be("tenant-a");
        }

        await using (var update = new TenantContext(options))
        {
            update.Entities.Update(new TenantEntity { Id = Foreign, TenantId = "tenant-a", Value = "stolen" });

            var action = () => update.SaveChangesAsync();

            await action.Should().ThrowAsync<DbUpdateConcurrencyException>();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Save_ShouldRefuseAnAttachedRowOfAnotherTenant(bool delete, bool useAsync)
    {
        await using var connection = await OpenAsync();
        var options = Options<TenantContext>(connection, new TenantStampInterceptor(Tenant));
        await SeedAsync(options, Foreign, "tenant-b", "protected");

        Tenant.Set("tenant-a");
        await using var context = new TenantContext(options);
        var attached = context.Entities.Attach(new TenantEntity { Id = Foreign, TenantId = "tenant-b", Value = "protected" }).Entity;
        if (delete)
        {
            context.Entities.Remove(attached);
        }
        else
        {
            attached.Value = "stolen";
        }

        Func<Task> action = useAsync ? () => context.SaveChangesAsync() : () => Task.Run(context.SaveChanges);

        await action.Should().ThrowAsync<DbUpdateConcurrencyException>();
        Tenant.Clear();
        await using var verify = new TenantContext(options);
        (await verify.Entities.AsNoTracking().SingleAsync()).Value.Should().Be("protected");
    }

    [Fact]
    public async Task Save_ShouldNotReadPerRow_WhenUpdatingTenantRows()
    {
        await using var connection = await OpenAsync();
        var counter = new SelectCounter();
        var options = Options<TenantContext>(connection, new TenantStampInterceptor(Tenant), counter);
        Tenant.Set("tenant-a");
        await using (var setup = new TenantContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
            for (var index = 0; index < 5; index++)
            {
                setup.Entities.Add(new TenantEntity { Id = Guid.NewGuid(), TenantId = "ignored", Value = "v1" });
            }

            await setup.SaveChangesAsync();
        }

        await using var update = new TenantContext(options);
        var rows = await update.Entities.ToListAsync();
        rows.Should().HaveCount(5);
        foreach (var row in rows)
        {
            row.Value = "v2";
        }

        counter.Selects = 0;
        var written = await update.SaveChangesAsync();

        written.Should().Be(5);
        counter.Selects.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_ShouldUpdateARowOfTheCurrentTenant(bool useAsync)
    {
        await using var connection = await OpenAsync();
        var options = Options<TenantContext>(connection, new TenantStampInterceptor(Tenant));
        await SeedAsync(options, Own, "tenant-a", "v1");

        Tenant.Set("tenant-a");
        await using var context = new TenantContext(options);
        var row = await context.Entities.SingleAsync();
        row.Value = "v2";

        if (useAsync) await context.SaveChangesAsync();
        else await Task.Run(context.SaveChanges);

        await using var verify = new TenantContext(options);
        var stored = await verify.Entities.AsNoTracking().SingleAsync();
        stored.Value.Should().Be("v2");
        stored.TenantId.Should().Be("tenant-a");
    }

    [Fact]
    public async Task Save_ShouldRefuseAWrite_WhenTheModelDoesNotMarkTenantIdAsConcurrencyToken()
    {
        await using var connection = await OpenAsync();
        var options = Options<UnfilteredContext>(connection, new TenantStampInterceptor(Tenant));
        await SeedAsync(options, Own, "tenant-a", "v1");

        Tenant.Set("tenant-a");
        await using var context = new UnfilteredContext(options);
        var row = await context.Entities.SingleAsync();
        row.Value = "v2";

        var action = () => context.SaveChangesAsync();

        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("*ApplyTenantFilter*");
    }

    [Fact]
    public async Task Save_ShouldResetAForgedTenantIdOnTheTrackedEntity_AfterAnUpdate()
    {
        await using var connection = await OpenAsync();
        var options = Options<TenantContext>(connection, new TenantStampInterceptor(Tenant));
        await SeedAsync(options, Own, "tenant-a", "v1");

        Tenant.Set("tenant-a");
        await using (var context = new TenantContext(options))
        {
            var row = await context.Entities.SingleAsync();
            row.TenantId = "tenant-b";
            row.Value = "v2";

            await context.SaveChangesAsync();

            row.TenantId.Should().Be("tenant-a");
        }

        Tenant.Clear();
        await using var verify = new TenantContext(options);
        var stored = await verify.Entities.AsNoTracking().SingleAsync();
        stored.TenantId.Should().Be("tenant-a");
        stored.Value.Should().Be("v2");
    }

    [Fact]
    public async Task Save_ShouldKeepTheStoredTenant_WhenAnOwnRowIsUpdatedWithAForgedTenantId()
    {
        await using var connection = await OpenAsync();
        var options = Options<TenantContext>(connection, new TenantStampInterceptor(Tenant));
        await SeedAsync(options, Own, "tenant-a", "v1");

        Tenant.Set("tenant-a");
        await using (var context = new TenantContext(options))
        {
            var forged = new TenantEntity { Id = Own, TenantId = "tenant-b", Value = "v2" };
            context.Entities.Update(forged);

            (await context.SaveChangesAsync()).Should().Be(1);

            forged.TenantId.Should().Be("tenant-a");
        }

        Tenant.Clear();
        await using var verify = new TenantContext(options);
        var stored = await verify.Entities.AsNoTracking().SingleAsync();
        stored.TenantId.Should().Be("tenant-a");
        stored.Value.Should().Be("v2");
    }

    [Fact]
    public async Task Save_ShouldRefuseARowWithNoTenant_InATenantScope()
    {
        await using var connection = await OpenAsync();
        var options = Options<NullableTenantContext>(connection, new TenantStampInterceptor(Tenant));
        await SeedAsync(options, Own, null, "v1");

        Tenant.Set("tenant-a");
        await using var context = new NullableTenantContext(options);
        var orphan = context.Entities.Attach(new TenantEntity { Id = Own, TenantId = null!, Value = "v1" }).Entity;
        orphan.Value = "v2";

        var action = () => context.SaveChangesAsync();

        await action.Should().ThrowAsync<DbUpdateConcurrencyException>();
        Tenant.Clear();
        await using var verify = new NullableTenantContext(options);
        var stored = await verify.Entities.AsNoTracking().SingleAsync();
        stored.Value.Should().Be("v1");
        stored.TenantId.Should().BeNull();
    }

    [Fact]
    public async Task Save_ShouldWriteARowWithNoTenant_WhenNoTenantIsInScope()
    {
        await using var connection = await OpenAsync();
        var options = Options<NullableTenantContext>(connection, new TenantStampInterceptor(Tenant));
        await SeedAsync(options, Own, null, "v1");

        await using (var context = new NullableTenantContext(options))
        {
            var orphan = context.Entities.Attach(new TenantEntity { Id = Own, TenantId = null!, Value = "v1" }).Entity;
            orphan.Value = "v2";

            (await context.SaveChangesAsync()).Should().Be(1);
        }

        await using var verify = new NullableTenantContext(options);
        var stored = await verify.Entities.AsNoTracking().SingleAsync();
        stored.Value.Should().Be("v2");
        stored.TenantId.Should().BeNull();
    }

    private static async Task<SqliteConnection> OpenAsync()
    {
        Tenant.Clear();
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        return connection;
    }

    private static DbContextOptions<TContext> Options<TContext>(SqliteConnection connection, params IInterceptor[] interceptors)
        where TContext : DbContext
        => new DbContextOptionsBuilder<TContext>().UseSqlite(connection).AddInterceptors(interceptors).Options;

    private static async Task SeedAsync<TContext>(DbContextOptions<TContext> options, Guid id, string? tenantId, string value)
        where TContext : DbContext
    {
        await using var setup = (TContext)Activator.CreateInstance(typeof(TContext), options)!;
        await setup.Database.EnsureCreatedAsync();
        setup.Set<TenantEntity>().Add(new TenantEntity { Id = id, TenantId = tenantId!, Value = value });
        await setup.SaveChangesAsync();
    }

    private sealed record TenantEntity : IEntityWithId<Guid>, IHasTenant<string>
    {
        public required Guid Id { get; init; }
        public required string TenantId { get; set; }
        public required string Value { get; set; }
    }

    private sealed class TenantContext(DbContextOptions<TenantContext> options) : DbContext(options)
    {
        internal DbSet<TenantEntity> Entities => Set<TenantEntity>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<TenantEntity>(entity =>
            {
                entity.HasKey(value => value.Id);
                entity.Property(value => value.TenantId).IsRequired();
            });
            modelBuilder.ApplyTenantFilter(Tenant);
        }
    }

    private sealed class NullableTenantContext(DbContextOptions<NullableTenantContext> options) : DbContext(options)
    {
        internal DbSet<TenantEntity> Entities => Set<TenantEntity>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<TenantEntity>(entity =>
            {
                entity.HasKey(value => value.Id);
                entity.Property(value => value.TenantId).IsRequired(false);
            });
            modelBuilder.ApplyTenantFilter(Tenant);
        }
    }

    private sealed class UnfilteredContext(DbContextOptions<UnfilteredContext> options) : DbContext(options)
    {
        internal DbSet<TenantEntity> Entities => Set<TenantEntity>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<TenantEntity>(entity =>
            {
                entity.HasKey(value => value.Id);
                entity.Property(value => value.TenantId).IsRequired();
            });
        }
    }

    private sealed class SelectCounter : DbCommandInterceptor
    {
        public int Selects { get; set; }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }

        private void Count(DbCommand command)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) Selects++;
        }
    }
}
