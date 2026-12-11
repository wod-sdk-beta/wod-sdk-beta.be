using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Audit;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.SoftDelete;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Identity.CurrentUser;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>The time and actor traits as the interceptors stamp them — created once, updated on every update, deleted and restored together with the deleter.</summary>
[Collection(DataTestCollection.Name)]
public sealed class AuditTraitTests(DataTestDb testDb) : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.Parse("0f4f2f0e-6c1b-4a38-9d5e-3a1c7b8d2e11");

    [Fact]
    public async Task CreatedAt_is_stamped_on_insert_and_unchanged_by_an_update()
    {
        var clock = new ManualTimeProvider(Start);
        var id = Guid.NewGuid();

        await using (var insert = NewContext(clock))
        {
            insert.Widgets.Add(new Widget { Id = id, Name = "first" });
            await insert.SaveChangesAsync();
        }

        clock.Now = Start.AddHours(1);

        await using (var update = NewContext(clock))
        {
            var widget = await update.Widgets.SingleAsync(row => row.Id == id);
            widget.Name = "second";
            widget.CreatedAt = Start.AddDays(30); // a caller writing it must not reach the row
            await update.SaveChangesAsync();
        }

        await using var read = NewContext(clock);
        var stored = await read.Widgets.AsNoTracking().SingleAsync(row => row.Id == id);
        stored.Name.Should().Be("second");
        stored.CreatedAt.Should().Be(Start);              // stamped once on insert, never moved by the update
        stored.UpdatedAt.Should().Be(Start.AddHours(1));  // the update stamps its own time
    }

    [Fact]
    public async Task The_system_user_is_the_deleter_of_a_delete_no_person_made()
    {
        var clock = new ManualTimeProvider(Start);
        var id = await InsertSoftWidgetAsync(clock);

        clock.Now = Start.AddHours(1);
        await using (var delete = NewContext(clock, new SystemCurrentUserService()))
        {
            var widget = await delete.SoftWidgets.SingleAsync(row => row.Id == id);
            delete.SoftWidgets.Remove(widget);
            await delete.SaveChangesAsync();
        }

        await using var read = NewContext(clock, Actor);
        var stored = await read.SoftWidgets.IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.Id == id);
        SystemUser.Id.Should().NotBe(Guid.Empty).And.NotBe(Actor);
        stored.DeletedBy.Should().Be(SystemUser.Id); // never a label such as "system": the fixed id
    }

    [Fact]
    public async Task DeletedBy_is_null_on_a_live_row()
    {
        var clock = new ManualTimeProvider(Start);
        var id = Guid.NewGuid();

        await using (var insert = NewContext(clock, Actor))
        {
            insert.SoftWidgets.Add(new SoftWidget { Id = id, Name = "live" });
            await insert.SaveChangesAsync();
        }

        await using var read = NewContext(clock, Actor);
        var stored = await read.SoftWidgets.AsNoTracking().SingleAsync(row => row.Id == id);
        stored.DeletedAt.Should().BeNull();
        stored.DeletedBy.Should().BeNull(); // an insert by a known actor does not make that actor the deleter
    }

    [Fact]
    public async Task Soft_delete_sets_DeletedBy_together_with_DeletedAt()
    {
        var clock = new ManualTimeProvider(Start);
        var id = await InsertSoftWidgetAsync(clock);

        clock.Now = Start.AddHours(2);
        await using (var delete = NewContext(clock, Actor))
        {
            var widget = await delete.SoftWidgets.SingleAsync(row => row.Id == id);
            delete.SoftWidgets.Remove(widget);
            await delete.SaveChangesAsync();
        }

        await using var read = NewContext(clock, Actor);
        (await read.SoftWidgets.AsNoTracking().AnyAsync(row => row.Id == id)).Should().BeFalse(); // the query filter hides it
        var stored = await read.SoftWidgets.AsNoTracking().IgnoreQueryFilters().SingleAsync(row => row.Id == id);
        stored.DeletedAt.Should().Be(Start.AddHours(2));
        stored.DeletedBy.Should().Be(Actor);
    }

    [Fact]
    public async Task Soft_delete_without_a_known_actor_leaves_DeletedBy_null()
    {
        var clock = new ManualTimeProvider(Start);
        var id = await InsertSoftWidgetAsync(clock);

        await using (var delete = NewContext(clock))
        {
            var widget = await delete.SoftWidgets.SingleAsync(row => row.Id == id);
            delete.SoftWidgets.Remove(widget);
            await delete.SaveChangesAsync();
        }

        await using var read = NewContext(clock);
        var stored = await read.SoftWidgets.AsNoTracking().IgnoreQueryFilters().SingleAsync(row => row.Id == id);
        stored.DeletedAt.Should().Be(Start);
        stored.DeletedBy.Should().BeNull(); // no actor, no deleter — never a placeholder
    }

    [Fact]
    public async Task Restore_clears_DeletedBy_together_with_DeletedAt()
    {
        var clock = new ManualTimeProvider(Start);
        var id = await InsertSoftWidgetAsync(clock);

        await using (var delete = NewContext(clock, Actor))
        {
            var widget = await delete.SoftWidgets.SingleAsync(row => row.Id == id);
            delete.SoftWidgets.Remove(widget);
            await delete.SaveChangesAsync();
        }

        await using (var restore = NewContext(clock, Actor))
        {
            var widget = await restore.SoftWidgets.IgnoreQueryFilters().SingleAsync(row => row.Id == id);
            widget.DeletedBy.Should().Be(Actor); // the control: the row really carried a deleter before the restore
            widget.DeletedAt = null;
            await restore.SaveChangesAsync();
        }

        await using var read = NewContext(clock, Actor);
        var stored = await read.SoftWidgets.AsNoTracking().SingleAsync(row => row.Id == id); // visible again — no filter bypass needed
        stored.DeletedAt.Should().BeNull();
        stored.DeletedBy.Should().BeNull();
    }

    private async Task<Guid> InsertSoftWidgetAsync(ManualTimeProvider clock)
    {
        var id = Guid.NewGuid();
        await using var insert = NewContext(clock, Actor);
        insert.SoftWidgets.Add(new SoftWidget { Id = id, Name = "doomed" });
        await insert.SaveChangesAsync();
        return id;
    }

    private DataTestDbContext NewContext(TimeProvider clock, Guid? actor = null) => NewContext(clock, new FixedCurrentUser(actor));

    private DataTestDbContext NewContext(TimeProvider clock, ICurrentUserService user)
    {
        var builder = new DbContextOptionsBuilder<DataTestDbContext>();
        TestDb.ApplyProvider(builder);

        builder.AddInterceptors(new AuditInterceptor(clock, user), new SoftDeleteInterceptor(clock, user)); // audit first, as the DI registration order runs them
        return new DataTestDbContext(builder.Options);
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FixedCurrentUser(Guid? id) : ICurrentUserService
    {
        public Guid? Id { get; } = id;

        public UserKind Kind => Id is null ? UserKind.Anonymous : UserKind.User;
    }
}
