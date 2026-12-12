using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Sessions;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>Hooks run outside the session gate; an idle or committed hook never fails its caller; a hook that outlives its timeout is still observed.</summary>
[Collection(DataTestCollection.Name)]
public sealed class DataSessionHookTests(DataTestDb testDb)
    : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    [Fact]
    public async Task IdleOnCommitted_ShouldRunTheActionAndLogItsFailureWithoutThrowing()
    {
        var log = new FaultLog();
        await using var provider = Build(log);
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        Func<Exception>[] failures =
        [
            () => new KeyNotFoundException("idle key missing"),
            () => new OperationCanceledException("idle export canceled"),
            () => new InvalidOperationException("idle export failed"),
        ];
        int ran = 0;

        foreach (Func<Exception> failure in failures)
        {
            await session.OnCommittedAsync(_ =>
            {
                ran++;
                throw failure();
            });
        }

        Assert.Equal(failures.Length, ran);
        Assert.Contains("idle key missing", log.Messages);
        Assert.Contains("idle export canceled", log.Messages);
        Assert.Contains("idle export failed", log.Messages);
    }

    [Fact]
    public async Task CommittedOnCommitted_ShouldLogTheFailureWithoutThrowing()
    {
        var log = new FaultLog();
        await using var provider = Build(log);
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        await using var unit = await session.BeginAsync();
        await unit.CompleteAsync();

        await session.OnCommittedAsync(_ => throw new KeyNotFoundException("committed key missing"));

        Assert.Contains("committed key missing", log.Messages);
    }

    [Fact]
    public async Task IdleOnCommitted_ShouldStopWaitingForAnActionThatIgnoresItsToken()
    {
        var log = new FaultLog();
        await using var provider = Build(log);
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var never = new TaskCompletionSource();

        await session.OnCommittedAsync(async _ => await never.Task).AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        never.SetException(new InvalidOperationException("idle late failure"));
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!log.Messages.Contains("idle late failure") && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
        Assert.Contains("idle late failure", log.Messages);
    }

    [Fact]
    public async Task DisposeAsync_ShouldRunRollbackHooksOutsideTheGate()
    {
        await using var provider = Build(new FaultLog());
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        bool reentered = false;
        await using var unit = await session.BeginAsync();
        session.OnRolledBack(async _ =>
        {
            await session.DisposeAsync(); // inside the gate this would throw "must be sequential"
            reentered = true;
        });

        await session.DisposeAsync();

        Assert.True(reentered);
    }

    [Fact]
    public async Task CommitHook_ShouldBeAbleToCallTheSession()
    {
        await using var provider = Build(new FaultLog());
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        bool innerRan = false;
        await using var unit = await session.BeginAsync();
        await session.OnCommittedAsync(async _ => await session.OnCommittedAsync(_ =>
        {
            innerRan = true;
            return ValueTask.CompletedTask;
        }));

        await unit.CompleteAsync();

        Assert.True(innerRan);
    }

    [Fact]
    public async Task HookIgnoringItsToken_ShouldHaveItsLateFailureLogged()
    {
        var log = new FaultLog();
        await using var provider = Build(log);
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var release = new TaskCompletionSource();
        await using var unit = await session.BeginAsync();
        await session.OnCommittedAsync(async _ => await release.Task);

        await unit.CompleteAsync();
        release.SetException(new InvalidOperationException("late hook failure"));

        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!log.Messages.Contains("late hook failure") && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
        Assert.Contains("late hook failure", log.Messages);
    }

    [Fact]
    public async Task CommitHook_ShouldBeCancelledAtItsTimeout_AndLaterHooksStillGetAFreshBudget()
    {
        var log = new FaultLog();
        await using var provider = Build(log);
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        bool firstCancelled = false;
        bool secondFinished = false;
        await using var unit = await session.BeginAsync();
        await session.OnCommittedAsync(async token =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
                firstCancelled = true;
                throw;
            }
        });
        await session.OnCommittedAsync(async token =>
        {
            // A budget shared with the first hook would already be spent; a fresh one lasts the whole delay.
            await Task.Delay(TimeSpan.FromMilliseconds(120), token);
            secondFinished = true;
        });

        await unit.CompleteAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(DataSessionState.Committed, session.State);
        Assert.True(secondFinished);
        Assert.Contains(3303, log.EventIds);
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!firstCancelled && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
        Assert.True(firstCancelled);
    }

    private ServiceProvider Build(FaultLog log)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(log));
        services.AddDbContext<DataTestDbContext>(TestDb.ApplyProvider);
        services.AddSingleton(_ => NpgsqlDataSource.Create(TestDb.ConnectionString));
        services.AddSingleton<IDbConnectionFactory>(provider => new DataSourceConnectionFactory(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddDataSession<DataTestDbContext>(options => options.HookTimeout = TimeSpan.FromMilliseconds(200));
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = false });
    }

    private sealed class FaultLog : ILoggerProvider, ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentBag<string> _messages = [];

        private readonly System.Collections.Concurrent.ConcurrentBag<int> _eventIds = [];

        public IReadOnlyCollection<string> Messages => _messages;

        public IReadOnlyCollection<int> EventIds => _eventIds;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
            {
                _messages.Add(exception.Message);
                _eventIds.Add(eventId.Id);
            }
        }

        public void Dispose()
        {
        }
    }
}
