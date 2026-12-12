using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Sessions;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>A commit that throws leaves the outcome unknown, and a transaction swapped under the session is refused; neither claims a rollback or runs a hook.</summary>
[Collection(DataTestCollection.Name)]
public sealed class DataSessionFailurePathTests(DataTestDb testDb)
    : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    [Fact]
    public async Task Complete_ShouldFaultWithoutClaimingARollback_WhenTheCommitThrowsAfterReachingTheServer()
    {
        await using var provider = Build(new LostAcknowledgmentInterceptor());
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        bool committedHook = false;
        bool rolledBackHook = false;
        var unit = await session.BeginAsync();
        context.Widgets.Add(Widget("committed-on-the-server"));
        await session.OnCommittedAsync(_ => { committedHook = true; return ValueTask.CompletedTask; });
        session.OnRolledBack(_ => { rolledBackHook = true; return ValueTask.CompletedTask; });

        await Assert.ThrowsAsync<TimeoutException>(() => unit.CompleteAsync().AsTask());
        await unit.DisposeAsync();

        // The outcome is unknown: the session stays faulted, runs neither list and refuses new work.
        Assert.Equal(DataSessionState.Faulted, session.State);
        Assert.Equal(0, session.Depth);
        Assert.False(committedHook);
        Assert.False(rolledBackHook);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.BeginAsync().AsTask());
        await session.DisposeAsync();
        Assert.False(rolledBackHook);
        await using var observer = TestDb.NewContext();
        Assert.Equal("committed-on-the-server", (await observer.Widgets.SingleAsync()).Name);
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("nested-begin")]
    [InlineData("lease")]
    public async Task Session_ShouldRefuseAndFault_WhenAForeignTransactionReplacedItsOwn(string operation)
    {
        await using var provider = Build(null);
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        var factory = scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>();
        bool rolledBackHook = false;
        await using var unit = await session.BeginAsync();
        context.Widgets.Add(Widget("never-saved"));
        session.OnRolledBack(_ => { rolledBackHook = true; return ValueTask.CompletedTask; });
        await context.Database.RollbackTransactionAsync();
        await using var foreign = await context.Database.BeginTransactionAsync();

        Task attempt = operation switch
        {
            "complete" => unit.CompleteAsync().AsTask(),
            "nested-begin" => session.BeginAsync().AsTask(),
            _ => session.OpenConnectionAsync(factory).AsTask(),
        };
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => attempt);

        Assert.Contains("outside its owning unit", failure.Message);
        Assert.Equal(DataSessionState.Faulted, session.State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.BeginAsync().AsTask());
        await foreign.RollbackAsync();
        await unit.DisposeAsync();
        Assert.False(rolledBackHook, "an unknown transaction is never reported as rolled back");
        await using var observer = TestDb.NewContext();
        Assert.Empty(await observer.Widgets.ToListAsync());
    }

    private ServiceProvider Build(IInterceptor? interceptor)
    {
        var services = new ServiceCollection();
        services.AddDbContext<DataTestDbContext>(builder =>
        {
            TestDb.ApplyProvider(builder);
            if (interceptor is not null)
            {
                builder.AddInterceptors(interceptor);
            }
        });
        services.AddSingleton(_ => NpgsqlDataSource.Create(TestDb.ConnectionString));
        services.AddSingleton<IDbConnectionFactory>(provider =>
            new DataSourceConnectionFactory(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddDataSession<DataTestDbContext>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = false });
    }

    private static Widget Widget(string name)
    {
        return new Widget
        {
            Id = Guid.NewGuid(),
            Name = name,
            CreatedAt = DateTimeOffset.UnixEpoch,
            UpdatedAt = DateTimeOffset.UnixEpoch
        };
    }

    /// <summary>Throws once the server has committed, as a connection lost before the acknowledgment arrives would.</summary>
    private sealed class LostAcknowledgmentInterceptor : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
            throw new TimeoutException("the commit acknowledgment was lost");
    }
}
