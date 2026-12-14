using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Repositories;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Foundation.Validation;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

public sealed class EfRepositoryTrackedWriteTests
{
    private sealed record TrackedEntity : IEntityWithId<Guid>, IVersioned
    {
        public required Guid Id { get; init; }
        public required string Name { get; set; }
        public uint Version { get; set; }
        public TrackedEntity? Parent { get; init; }
        public ICollection<TrackedEntity> Children { get; } = [];
    }

    private sealed class TrackingContext : DbContext
    {
        public TrackingContext()
            : base(new DbContextOptionsBuilder<TrackingContext>()
                .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused")
                .Options)
        {
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<TrackedEntity>(entity =>
            {
                entity.HasKey(value => value.Id);
                entity.Property(value => value.Version).IsConcurrencyToken();
            });
        }

        public override Task<int> SaveChangesAsync(
            bool acceptAllChangesOnSuccess,
            CancellationToken cancellationToken = default)
        {
            ChangeTracker.DetectChanges();
            return Task.FromResult(0);
        }
    }

    [Fact]
    public async Task DetachedGraphShouldFailBeforeTrackingAnyRow()
    {
        await using var context = new TrackingContext();
        var repository = new EfRepository<TrackedEntity, Guid>(context, TestValidators.Accepting<TrackedEntity>());
        var valid = new TrackedEntity { Id = Guid.NewGuid(), Name = "valid" };
        var invalid = new TrackedEntity { Id = Guid.NewGuid(), Name = "related", Parent = valid };

        (await repository.CreateAsync(invalid)).Should().BeOfType<Result<TrackedEntity>.Failure>();
        (await repository.UpdateAsync(invalid)).Should().BeOfType<Result.Failure>();
        (await repository.DeleteAsync(invalid)).Should().BeOfType<Result.Failure>();
        var batch = await repository.CreateRangeAsync([valid, invalid]);
        batch.Should().BeOfType<Result.Failure>().Which.Error.Should().BeOfType<ValidationError>()
            .Which.Failures.Should().ContainSingle().Which.Property.Should().Be("[1].Parent");
        valid.Children.Add(invalid);
        (await repository.CreateAsync(valid)).Should().BeOfType<Result<TrackedEntity>.Failure>();
        context.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task RejectedUpdateShouldRestoreScalarsWithAutomaticDetectionDisabled()
    {
        await using var context = new TrackingContext();
        var entity = new TrackedEntity { Id = Guid.NewGuid(), Name = "original", Version = 12 };
        context.Attach(entity);
        context.ChangeTracker.AutoDetectChangesEnabled = false;
        entity.Name = "";
        var repository = new EfRepository<TrackedEntity, Guid>(context,
            TestValidators.Rejecting<TrackedEntity>(row => row.Name.Length == 0, nameof(TrackedEntity.Name)));

        (await repository.UpdateAsync(entity)).Should().BeOfType<Result.Failure>();

        context.ChangeTracker.DetectChanges();
        entity.Name.Should().Be("original");
        context.Entry(entity).State.Should().Be(EntityState.Unchanged);
        context.Entry(entity).Property(row => row.Version).OriginalValue.Should().Be(12U);
    }

    [Fact]
    public async Task UpdateAsync_ShouldPreserveTrackedOriginalsAndPropertyChanges()
    {
        await using var context = new TrackingContext();
        var entity = new TrackedEntity { Id = Guid.NewGuid(), Name = "before", Version = 7 };
        context.Attach(entity);
        entity.Name = "after";
        var repository = new EfRepository<TrackedEntity, Guid>(context, TestValidators.Accepting<TrackedEntity>());

        await repository.UpdateAsync(entity);

        var entry = context.Entry(entity);
        entry.Property(value => value.Name).IsModified.Should().BeTrue();
        entry.Property(value => value.Id).IsModified.Should().BeFalse();
        entry.Property(value => value.Version).OriginalValue.Should().Be(7U);
    }

    [Fact]
    public async Task UpdateAsync_ShouldRejectAReplacementWhileItsOriginalIsTracked()
    {
        await using var context = new TrackingContext();
        var original = new TrackedEntity { Id = Guid.NewGuid(), Name = "before", Version = 7 };
        context.Attach(original);
        var replacement = original with { Name = "after" };
        var repository = new EfRepository<TrackedEntity, Guid>(context, TestValidators.Accepting<TrackedEntity>());

        var act = () => repository.UpdateAsync(replacement);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Apply accepted changes to the tracked instance*");
        context.Entry(original).State.Should().Be(EntityState.Unchanged);
        context.Entry(replacement).State.Should().Be(EntityState.Detached);
    }

    [Fact]
    public async Task UpdateAsync_ShouldSupportAnExplicitDetachedFullStateWrite()
    {
        await using var context = new TrackingContext();
        var detached = new TrackedEntity { Id = Guid.NewGuid(), Name = "after", Version = 7 };
        var repository = new EfRepository<TrackedEntity, Guid>(context, TestValidators.Accepting<TrackedEntity>());

        await repository.UpdateAsync(detached);

        var entry = context.Entry(detached);
        entry.State.Should().Be(EntityState.Modified);
        entry.Property(value => value.Name).IsModified.Should().BeTrue();
        entry.Property(value => value.Version).OriginalValue.Should().Be(7U);
    }
}
