using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Uniqueness.Extensions;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>Unique saves report constraint conflicts without breaking the transaction, on SQLite and PostgreSQL.</summary>
[Collection(DataTestCollection.Name)]
public sealed class UniqueSaveTests(DataTestDb testDb)
    : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    private const string KeyConstraint = "ix_keyed_items_key";

    [Fact]
    public async Task SqliteConflict_DetachesTheCandidateAndKeepsTheTransactionUsable()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var context = await OpenSqliteAsync(connection);
        await using var transaction = await context.Database.BeginTransactionAsync();
        var first = Item("taken");
        context.Add(first);
        Assert.True(await context.TrySaveChangesUniqueAsync(first));

        var duplicate = Item("taken");
        context.Add(duplicate);
        Assert.False(await context.TrySaveChangesUniqueAsync(duplicate));
        Assert.Equal(EntityState.Detached, context.Entry(duplicate).State);

        var free = Item("free");
        context.Add(free);
        Assert.True(await context.TrySaveChangesUniqueAsync(free));
        await transaction.CommitAsync();
        Assert.Equal(["free", "taken"], await context.Items.Select(item => item.Key).OrderBy(key => key).ToListAsync());
    }

    [Fact]
    public async Task SqliteConflictOfTheCandidate_KeepsOtherPendingInserts()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var context = await OpenSqliteAsync(connection);
        await using var transaction = await context.Database.BeginTransactionAsync();
        context.Add(Item("taken"));
        await context.SaveChangesAsync();
        var other = Item("other");
        var candidate = Item("taken");
        context.Add(other);
        context.Add(candidate);

        Assert.False(await context.TrySaveChangesUniqueAsync(candidate));
        Assert.Equal(EntityState.Detached, context.Entry(candidate).State);
        Assert.Equal(EntityState.Added, context.Entry(other).State);
        await context.SaveChangesAsync();

        Assert.Equal(["other", "taken"], await context.Items.Select(item => item.Key).OrderBy(key => key).ToListAsync());
    }

    [Fact]
    public async Task SqliteConflictOfAnotherEntity_ThrowsAndKeepsTheTransactionUsable()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var context = await OpenSqliteAsync(connection);
        await using var transaction = await context.Database.BeginTransactionAsync();
        context.Add(Item("taken"));
        await context.SaveChangesAsync();
        var duplicate = Item("taken");
        context.Add(duplicate);
        var candidate = Item("free");
        context.Add(candidate);

        await Assert.ThrowsAsync<DbUpdateException>(() => context.TrySaveChangesUniqueAsync(candidate));

        Assert.Equal(EntityState.Added, context.Entry(duplicate).State);
        context.Entry(duplicate).State = EntityState.Detached;
        await context.SaveChangesAsync();
        Assert.Equal(["free", "taken"], await context.Items.Select(item => item.Key).OrderBy(key => key).ToListAsync());
    }

    [Fact]
    public async Task GeneratedKeys_RetryPastCollisionsAndStopAtTheBound()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var context = await OpenSqliteAsync(connection);
        await using var transaction = await context.Database.BeginTransactionAsync();
        context.Add(Item("k1"));
        await context.SaveChangesAsync();

        var candidates = new Queue<string>(["k1", "k1", "k3"]);
        string? saved = await context.SaveWithGeneratedKeyAsync(Item("pending"), (item, key) => item.Key = key, candidates.Dequeue, maxAttempts: 3);
        string? exhausted = await context.SaveWithGeneratedKeyAsync(Item("pending"), (item, key) => item.Key = key, () => "k1", maxAttempts: 2);

        Assert.Equal("k3", saved);
        Assert.Null(exhausted);
        Assert.Equal(2, await context.Items.CountAsync());
    }

    [Fact]
    public async Task UniqueSave_RequiresATransaction()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var context = await OpenSqliteAsync(connection);

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.TrySaveChangesUniqueAsync(Item("untracked")));
    }

    [Fact]
    public async Task PostgresConflict_MatchesOnlyTheNamedConstraint()
    {
        await using var context = await OpenPostgresAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        context.Add(Item("taken"));
        await context.SaveChangesAsync();

        var candidate = Item("taken");
        context.Add(candidate);
        Assert.False(await context.TrySaveChangesUniqueAsync(candidate, KeyConstraint));

        var other = Item("taken");
        context.Add(other);
        await Assert.ThrowsAsync<DbUpdateException>(() => context.TrySaveChangesUniqueAsync(other, "ix_other"));
    }

#pragma warning disable CS0618 // the next tests exercise the obsolete overload without a candidate
    [Fact]
    public async Task LegacyOverload_DetachesTheOnlyPendingInsertTheViolationNames()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var context = await OpenSqliteAsync(connection);
        await using var transaction = await context.Database.BeginTransactionAsync();
        context.Add(Item("taken"));
        Assert.True(await context.TrySaveChangesUniqueAsync());

        var duplicate = Item("taken");
        context.Add(duplicate);
        Assert.False(await context.TrySaveChangesUniqueAsync());
        Assert.Equal(EntityState.Detached, context.Entry(duplicate).State);

        context.Add(Item("free"));
        Assert.True(await context.TrySaveChangesUniqueAsync());
        await transaction.CommitAsync();
        Assert.Equal(["free", "taken"], await context.Items.Select(item => item.Key).OrderBy(key => key).ToListAsync());
    }

    [Fact]
    public async Task LegacyOverload_ShouldRethrowAndKeepEveryPendingInsert_WhenTheViolationNamesSeveral()
    {
        await using var context = await OpenPostgresAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        context.Add(Item("taken"));
        await context.SaveChangesAsync();
        var innocent = Item("other");
        var duplicate = Item("taken");
        context.Add(innocent);
        context.Add(duplicate);

        await Assert.ThrowsAsync<DbUpdateException>(() => context.TrySaveChangesUniqueAsync(KeyConstraint));

        Assert.Equal(EntityState.Added, context.Entry(innocent).State);
        Assert.Equal(EntityState.Added, context.Entry(duplicate).State);
        context.Entry(duplicate).State = EntityState.Detached;
        await context.SaveChangesAsync();
        Assert.Equal(["other", "taken"], await context.Items.Select(item => item.Key).OrderBy(key => key).ToListAsync());
    }

    [Fact]
    public async Task LegacyOverload_ShouldDetachTheOnlyPendingInsert_OnPostgres()
    {
        await using var context = await OpenPostgresAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        context.Add(Item("taken"));
        await context.SaveChangesAsync();
        var duplicate = Item("taken");
        context.Add(duplicate);

        Assert.False(await context.TrySaveChangesUniqueAsync(KeyConstraint));

        Assert.Equal(EntityState.Detached, context.Entry(duplicate).State);
    }
#pragma warning restore CS0618

    private static KeyedItem Item(string key) => new() { Id = Guid.NewGuid(), Key = key };

    private static async Task<KeyedItemContext> OpenSqliteAsync(SqliteConnection connection)
    {
        await connection.OpenAsync();
        var context = new KeyedItemContext(new DbContextOptionsBuilder<KeyedItemContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        return context;
    }

    private async Task<KeyedItemContext> OpenPostgresAsync()
    {
        var context = new KeyedItemContext(new DbContextOptionsBuilder<KeyedItemContext>().UseNpgsql(TestDb.ConnectionString).Options);
        await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS keyed_items");
        await context.Database.ExecuteSqlRawAsync(context.Database.GenerateCreateScript());
        return context;
    }

    private sealed class KeyedItem
    {
        public required Guid Id { get; set; }

        public required string Key { get; set; }
    }

    private sealed class KeyedItemContext(DbContextOptions<KeyedItemContext> options) : DbContext(options)
    {
        public DbSet<KeyedItem> Items => Set<KeyedItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<KeyedItem>(entity =>
            {
                entity.ToTable("keyed_items");
                entity.HasKey(item => item.Id);
                entity.Property(item => item.Id).HasColumnName("id");
                entity.Property(item => item.Key).HasColumnName("key");
                entity.HasIndex(item => item.Key).IsUnique().HasDatabaseName(KeyConstraint);
            });
    }
}
