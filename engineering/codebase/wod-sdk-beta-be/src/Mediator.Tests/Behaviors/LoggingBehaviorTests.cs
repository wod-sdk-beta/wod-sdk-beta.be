using AwesomeAssertions;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Mediator;
using WoD.Sdk.Beta.Be.Mediator.Logging;
using WoD.Sdk.Beta.Be.Mediator.Result;
using Xunit;
using PlainResult = WoD.Sdk.Beta.Be.Foundation.Results.Result;

namespace WoD.Sdk.Beta.Be.Mediator.Tests.Behaviors;

/// <summary>
/// <see cref="LoggingInterceptor{TRequest,TResponse}"/> — opens a module span and logs start + completion at Debug;
/// a thrown or failed outcome marks the span as an error, and the exception still reaches its handling boundary.
/// </summary>
public sealed class LoggingBehaviorTests
{
    private sealed record Req(string V) : IRequest<string>;

    private sealed record ResultReq : IRequest<Result<string>>;

    private sealed record AppReq : IRequest<AppResult<string>>;

    private enum StockFailure
    {
        OutOfStock,
    }

    private sealed record TypedReq : IRequest<Result<string, StockFailure>>;

    private sealed record PlainReq : IRequest<PlainResult>;

    // Minimal ILogger capturing (level, eventId) pairs — enough to assert what was logged.
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, int EventId)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, eventId.Id));

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    [Fact]
    public async Task HandleAsync_ShouldLogStartAndCompletionAndReturnResult_WhenSuccess()
    {
        var logger = new CapturingLogger<LoggingInterceptor<Req, string>>();
        var behavior = new LoggingInterceptor<Req, string>(logger);

        var result = await behavior.HandleAsync(new Req("x"), () => ValueTask.FromResult("ok"), CancellationToken.None);

        result.Should().Be("ok"); // behavior is transparent to the response
        logger.Entries.Should().Contain(e => e.EventId == 1001 && e.Level == LogLevel.Debug); // start
        logger.Entries.Should().Contain(e => e.EventId == 1002 && e.Level == LogLevel.Debug); // completed
        logger.Entries.Should().NotContain(e => e.EventId == 1003); // no failure log
    }

    [Fact]
    public async Task HandleAsync_ShouldRethrowWithoutAnErrorLog_WhenHandlerThrows()
    {
        var logger = new CapturingLogger<LoggingInterceptor<Req, string>>();
        var behavior = new LoggingInterceptor<Req, string>(logger);

        var act = async () => await behavior.HandleAsync(
            new Req("x"),
            () => throw new InvalidOperationException("kaboom"),
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("kaboom");
        logger.Entries.Should().Contain(e => e.EventId == 1001); // start
        logger.Entries.Should().NotContain(e => e.Level >= LogLevel.Information); // the handling boundary records once
        logger.Entries.Should().NotContain(e => e.EventId == 1002); // never completed
    }

    [Fact]
    public async Task HandleAsync_ShouldCreateMediatorActivity_WhenListenerIsEnabled()
    {
        Activity? stopped = null;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "WoD.Mediator",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => stopped = activity,
        };
        ActivitySource.AddActivityListener(listener);
        var behavior = new LoggingInterceptor<Req, string>(new CapturingLogger<LoggingInterceptor<Req, string>>());

        await behavior.HandleAsync(new Req("x"), () => ValueTask.FromResult("ok"), CancellationToken.None);

        stopped.Should().NotBeNull();
        stopped!.Source.Name.Should().Be("WoD.Mediator");
        stopped.Kind.Should().Be(ActivityKind.Internal);
        stopped.GetTagItem("request.type").Should().Be(typeof(Req).FullName);
    }

    [Fact]
    public async Task HandleAsync_ShouldThrow_WhenNextNull()
    {
        var logger = new CapturingLogger<LoggingInterceptor<Req, string>>();
        var behavior = new LoggingInterceptor<Req, string>(logger);

        var act = async () => await behavior.HandleAsync(new Req("x"), null!, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task Logging_ShouldMarkTheActivityAsError_WhenTheHandlerThrows()
    {
        var stopped = new List<Activity>();
        using var listener = Listen(stopped);
        var logger = new CapturingLogger<LoggingInterceptor<Req, string>>();
        var behavior = new LoggingInterceptor<Req, string>(logger);

        var act = async () => await behavior.HandleAsync(new Req("x"), () => throw new InvalidOperationException("kaboom"), CancellationToken.None);

        await act.Should().ThrowExactlyAsync<InvalidOperationException>();
        var activity = StoppedFor<Req>(stopped);
        activity.Status.Should().Be(ActivityStatusCode.Error);
        activity.GetTagItem("exception.type").Should().Be(typeof(InvalidOperationException).FullName);
        logger.Entries.Should().Contain((LogLevel.Debug, 1003));
        logger.Entries.Should().NotContain(e => e.EventId == 1002);
    }

    [Fact]
    public async Task Logging_ShouldMarkTheActivityAsError_WhenTheResultFailed()
    {
        var stopped = new List<Activity>();
        using var listener = Listen(stopped);
        var behavior = new LoggingInterceptor<ResultReq, Result<string>>(new CapturingLogger<LoggingInterceptor<ResultReq, Result<string>>>());

        var result = await behavior.HandleAsync(
            new ResultReq(), () => ValueTask.FromResult(Result<string>.Fail(AppError.Of(AppErrorType.NotFound, "missing"))), CancellationToken.None);

        result.IsSuccess.Should().BeFalse("the interceptor hands the failed result on untouched");
        var activity = StoppedFor<ResultReq>(stopped);
        activity.Status.Should().Be(ActivityStatusCode.Error);
        activity.GetTagItem("error.code").Should().Be(nameof(AppErrorType.NotFound));
    }

    [Fact]
    public async Task Logging_ShouldMarkTheActivityAsError_WhenAnAppResultFailed()
    {
        var stopped = new List<Activity>();
        using var listener = Listen(stopped);
        var behavior = new LoggingInterceptor<AppReq, AppResult<string>>(new CapturingLogger<LoggingInterceptor<AppReq, AppResult<string>>>());

        await behavior.HandleAsync(
            new AppReq(), () => ValueTask.FromResult(AppResult<string>.Fail(AppError.Of(AppErrorType.Conflict, "taken"))), CancellationToken.None);

        var activity = StoppedFor<AppReq>(stopped);
        activity.Status.Should().Be(ActivityStatusCode.Error);
        activity.GetTagItem("error.code").Should().Be(nameof(AppErrorType.Conflict));
    }

    [Fact]
    public async Task Logging_ShouldMarkTheActivityAsError_WhenATypedFailureResultFailed()
    {
        var stopped = new List<Activity>();
        using var listener = Listen(stopped);
        var behavior = new LoggingInterceptor<TypedReq, Result<string, StockFailure>>(new CapturingLogger<LoggingInterceptor<TypedReq, Result<string, StockFailure>>>());

        await behavior.HandleAsync(
            new TypedReq(), () => ValueTask.FromResult(Result<string, StockFailure>.Fail(StockFailure.OutOfStock)), CancellationToken.None);

        var activity = StoppedFor<TypedReq>(stopped);
        activity.Status.Should().Be(ActivityStatusCode.Error);
        activity.GetTagItem("error.code").Should().BeNull("a domain failure case is not an AppError code, and its name stays off the trace");
    }

    [Fact]
    public async Task Logging_ShouldMarkTheActivityAsError_WhenAPlainResultFailed()
    {
        var stopped = new List<Activity>();
        using var listener = Listen(stopped);
        var behavior = new LoggingInterceptor<PlainReq, PlainResult>(new CapturingLogger<LoggingInterceptor<PlainReq, PlainResult>>());

        await behavior.HandleAsync(
            new PlainReq(), () => ValueTask.FromResult(PlainResult.Fail(AppError.Of(AppErrorType.Forbidden, "denied"))), CancellationToken.None);

        var activity = StoppedFor<PlainReq>(stopped);
        activity.Status.Should().Be(ActivityStatusCode.Error);
        activity.GetTagItem("error.code").Should().Be(nameof(AppErrorType.Forbidden));
    }

    [Fact]
    public async Task Logging_ShouldLeaveTheActivityUnset_WhenTheResultSucceeded()
    {
        var stopped = new List<Activity>();
        using var listener = Listen(stopped);
        var behavior = new LoggingInterceptor<ResultReq, Result<string>>(new CapturingLogger<LoggingInterceptor<ResultReq, Result<string>>>());

        await behavior.HandleAsync(new ResultReq(), () => ValueTask.FromResult(Result<string>.Ok("fine")), CancellationToken.None);

        var activity = StoppedFor<ResultReq>(stopped);
        activity.Status.Should().Be(ActivityStatusCode.Unset);
        activity.GetTagItem("error.code").Should().BeNull();
    }

    [Fact]
    public async Task Logging_ShouldNotLogAtInformation()
    {
        var okLogger = new CapturingLogger<LoggingInterceptor<Req, string>>();
        var failLogger = new CapturingLogger<LoggingInterceptor<Req, string>>();

        await new LoggingInterceptor<Req, string>(okLogger).HandleAsync(new Req("x"), () => ValueTask.FromResult("ok"), CancellationToken.None);
        var act = async () => await new LoggingInterceptor<Req, string>(failLogger).HandleAsync(
            new Req("x"), () => throw new InvalidOperationException("kaboom"), CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>();

        okLogger.Entries.Should().Equal([(LogLevel.Debug, 1001), (LogLevel.Debug, 1002)]);
        failLogger.Entries.Should().Equal([(LogLevel.Debug, 1001), (LogLevel.Debug, 1003)]);
    }

    private static ActivityListener Listen(List<Activity> stopped)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "WoD.Mediator",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                lock (stopped)
                    stopped.Add(activity);
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static Activity StoppedFor<TRequest>(List<Activity> stopped)
    {
        lock (stopped)
            return stopped.Should().ContainSingle(a => (string?)a.GetTagItem("request.type") == typeof(TRequest).FullName).Subject;
    }
}
