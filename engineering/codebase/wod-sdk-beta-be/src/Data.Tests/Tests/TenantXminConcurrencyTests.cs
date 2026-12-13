using System.Data.Common;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Tenancy.Core;
using WoD.Sdk.Beta.Be.Tenancy.PerRow;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>Verifies on real Postgres that the tenant concurrency token composes with one <c>xmin</c> row-version token.</summary>
[Collection(DataTestCollection.Name)]
public sealed class TenantXminConcurrencyTests(DataTestDb testDb)
    : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    // One ambient instance for the file: the cached EF model closes over it, and the ambient value is per async flow.
    private static readonly AmbientTenantContext Tenant = new();

    [Fact]
    public async Task Save_ShouldRaiseTheOrdinaryConflict_WhenTwoContextsOfTheSameTenantEditTheSameRow()
    {
        Tenant.Clear();
        var id = await SeedAsync();
        Tenant.Set("tenant-a");
        await using var first = NewContext(new UpdateRecorder());
        await using var second = NewContext(new UpdateRecorder());
        var firstRow = await first.Rows.SingleAsync(row => row.Id == id);
        var secondRow = await second.Rows.SingleAsync(row => row.Id == id);

        firstRow.Value = "first";
        (await first.SaveChangesAsync()).Should().Be(1);
        secondRow.Value = "second";
        var action = () => second.SaveChangesAsync();

        await action.Should().ThrowAsync<DbUpdateConcurrencyException>();
        await using var verify = NewContext(new UpdateRecorder());
        (await verify.Rows.AsNoTracking().SingleAsync(row => row.Id == id)).Value.Should().Be("first");
    }

    [Fact]
    public async Task Save_ShouldRefuseAStaleXminWrite_WhenTenantIdIsAlsoAToken()
    {
        Tenant.Clear();
        var id = await SeedAsync();
        Tenant.Set("tenant-a");
        await using var context = NewContext(new UpdateRecorder());
        var row = await context.Rows.SingleAsync(value => value.Id == id);
        context.Model.FindEntityType(typeof(TenantXminRow))!.GetProperties()
            .Where(property => property.IsConcurrencyToken).Select(property => property.Name)
            .Should().BeEquivalentTo(nameof(TenantXminRow.TenantId), nameof(TenantXminRow.Xmin));
        await using (var other = NewContext(new UpdateRecorder()))
        {
            await other.Database.ExecuteSqlAsync($"UPDATE tenant_xmin_rows SET value = 'raw' WHERE id = {id}");
        }

        row.Value = "stale";
        var action = () => context.SaveChangesAsync();

        await action.Should().ThrowAsync<DbUpdateConcurrencyException>();
        await using var verify = NewContext(new UpdateRecorder());
        (await verify.Rows.AsNoTracking().SingleAsync(value => value.Id == id)).Value.Should().Be("raw");
    }

    [Fact]
    public async Task Save_ShouldAcceptAFreshWrite_WhenTenantIdAndXminAreTokens()
    {
        Tenant.Clear();
        var id = await SeedAsync();
        Tenant.Set("tenant-a");
        var recorder = new UpdateRecorder();
        await using var context = NewContext(recorder);
        var row = await context.Rows.SingleAsync(value => value.Id == id);

        row.Value = "one";
        (await context.SaveChangesAsync()).Should().Be(1);
        row.Value = "two";
        (await context.SaveChangesAsync()).Should().Be(1);
        await using (var reload = NewContext(recorder))
        {
            var fresh = await reload.Rows.SingleAsync(value => value.Id == id);
            fresh.Value = "three";
            (await reload.SaveChangesAsync()).Should().Be(1);
        }

        recorder.Updates.Should().HaveCount(3);
        foreach (var update in recorder.Updates)
        {
            var predicate = update[update.IndexOf("WHERE", StringComparison.Ordinal)..];
            predicate.Should().Contain("tenant_id");
            predicate.Should().Contain("xmin");
        }

        await using var verify = NewContext(new UpdateRecorder());
        var stored = await verify.Rows.AsNoTracking().SingleAsync(value => value.Id == id);
        stored.Value.Should().Be("three");
        stored.TenantId.Should().Be("tenant-a");
    }

    private DbContextOptions<TenantXminContext> Options(params IInterceptor[] interceptors)
        => new DbContextOptionsBuilder<TenantXminContext>()
            .UseNpgsql(TestDb.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(interceptors)
            .Options;

    private TenantXminContext NewContext(UpdateRecorder recorder) => new(Options(new TenantStampInterceptor(Tenant), recorder));

    private async Task<Guid> SeedAsync()
    {
        var id = Guid.NewGuid();
        await using var context = new TenantXminContext(Options());
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TABLE IF NOT EXISTS tenant_xmin_rows (id uuid PRIMARY KEY, tenant_id text NOT NULL, value text NOT NULL)");
        context.Rows.Add(new TenantXminRow { Id = id, TenantId = "tenant-a", Value = "seed" });
        await context.SaveChangesAsync();
        return id;
    }

    private sealed class TenantXminRow : IEntityWithId<Guid>, IHasTenant<string>, IHasXmin
    {
        public Guid Id { get; set; }

        public string TenantId { get; set; } = string.Empty;

        public string Value { get; set; } = string.Empty;

        public uint Xmin { get; set; }
    }

    private sealed class TenantXminContext(DbContextOptions<TenantXminContext> options) : DbContext(options)
    {
        internal DbSet<TenantXminRow> Rows => Set<TenantXminRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<TenantXminRow>(entity =>
            {
                entity.ToTable("tenant_xmin_rows");
                entity.HasKey(value => value.Id);
                entity.Property(value => value.Xmin).IsRowVersion();
            });
            modelBuilder.ApplyTenantFilter(Tenant);
        }
    }

    private sealed class UpdateRecorder : DbCommandInterceptor
    {
        public List<string> Updates { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)) Updates.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
