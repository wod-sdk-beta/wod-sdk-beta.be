using System.Collections;
using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using MediatorImpl = WoD.Sdk.Beta.Be.Mediator.Mediator;

namespace WoD.Sdk.Beta.Be.Mediator.Tests;

/// <summary>
/// The mediator builds one typed dispatcher per request type and keeps it: interceptors and handlers still come from
/// the container on every send, exceptions leave unwrapped, and no call goes through <c>MethodInfo.Invoke</c>.
/// </summary>
public sealed class MediatorDispatcherTests
{
    private static readonly AsyncLocal<List<string>> Trace = new();

    private sealed record Ordered(string Input) : IRequest<string>;

    private sealed class OrderedHandler : IRequestHandler<Ordered, string>
    {
        public ValueTask<string> HandleAsync(Ordered request, CancellationToken cancellationToken)
        {
            Trace.Value!.Add("handler");
            return ValueTask.FromResult(request.Input);
        }
    }

    private abstract class Tracing<TRequest, TResponse>(string label) : IRequestInterceptor<TRequest, TResponse>
        where TRequest : notnull
    {
        public async ValueTask<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> nextStep, CancellationToken cancellationToken)
        {
            Trace.Value!.Add($"{label}:before");
            var response = await nextStep().ConfigureAwait(false);
            Trace.Value!.Add($"{label}:after");
            return response;
        }
    }

    private sealed class First<TRequest, TResponse>() : Tracing<TRequest, TResponse>("first") where TRequest : notnull;

    private sealed class Second<TRequest, TResponse>() : Tracing<TRequest, TResponse>("second") where TRequest : notnull;

    private sealed record Boom : IRequest<string>;

    private sealed class BoomHandler : IRequestHandler<Boom, string>
    {
        // Throws before it returns a task, so the dispatcher sees the exception synchronously.
        public ValueTask<string> HandleAsync(Boom request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("handler failed");
    }

    private sealed record Alarm : INotification;

    private sealed class AlarmHandler : INotificationHandler<Alarm>
    {
        public ValueTask HandleAsync(Alarm notification, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("notification handler failed");
    }

    private sealed record CacheProbe(int N) : IRequest<string>;

    private sealed class CacheProbeHandler : IRequestHandler<CacheProbe, string>
    {
        public ValueTask<string> HandleAsync(CacheProbe request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(request.N.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private sealed record CacheNote : INotification;

    private sealed class CacheNoteHandler : INotificationHandler<CacheNote>
    {
        public static int Handled;

        public ValueTask HandleAsync(CacheNote notification, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Handled);
            return ValueTask.CompletedTask;
        }
    }

    private static ServiceProvider Build(Action<IServiceCollection>? configure = null)
    {
        // The exception-mapping interceptor would re-shape a handler's exception; these tests look at the dispatcher alone.
        var services = new ServiceCollection().AddMediator(options => options.ExceptionToResult = false, typeof(MediatorDispatcherTests).Assembly);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Send_ShouldRunInterceptorsInRegistrationOrder()
    {
        Trace.Value = [];
        await using var provider = Build(s => s
            .AddMediatorInterceptor(typeof(First<,>))
            .AddMediatorInterceptor(typeof(Second<,>)));
        var sender = provider.GetRequiredService<ISender>();

        await sender.SendAsync(new Ordered("a"));
        await sender.SendAsync(new Ordered("b"));

        // Twice, so the second send runs through the dispatcher the first one cached.
        Trace.Value.Should().Equal(
            "first:before", "second:before", "handler", "second:after", "first:after",
            "first:before", "second:before", "handler", "second:after", "first:after");
    }

    [Fact]
    public async Task Send_ShouldResolveInterceptorsFromTheContainer_NotFromTheCachedDispatcher()
    {
        Trace.Value = [];
        await using var withInterceptor = Build(s => s.AddMediatorInterceptor(typeof(First<,>)));
        await using var without = Build();

        await withInterceptor.GetRequiredService<ISender>().SendAsync(new Ordered("a"));
        Trace.Value.Should().Equal("first:before", "handler", "first:after");

        Trace.Value = [];
        await without.GetRequiredService<ISender>().SendAsync(new Ordered("b"));
        Trace.Value.Should().Equal("handler");
    }

    [Fact]
    public async Task Send_ShouldThrowTheHandlersException_Unwrapped()
    {
        await using var provider = Build();
        var sender = provider.GetRequiredService<ISender>();

        var thrown = await Record.ExceptionAsync(async () => await sender.SendAsync(new Boom()));

        thrown.Should().BeOfType<InvalidOperationException>("the dispatcher adds no wrapper").Which.Message.Should().Be("handler failed");
    }

    [Fact]
    public async Task Publish_ShouldThrowTheHandlersException_Unwrapped()
    {
        await using var provider = Build();
        var publisher = provider.GetRequiredService<IPublisher>();

        var thrown = await Record.ExceptionAsync(async () => await publisher.PublishAsync(new Alarm()));

        thrown.Should().BeOfType<InvalidOperationException>("the dispatcher adds no wrapper").Which.Message.Should().Be("notification handler failed");
    }

    [Fact]
    public async Task Send_ShouldKeepOneTypedDispatcherPerRequestType()
    {
        Cached("RequestDispatchers").Contains(typeof(CacheProbe)).Should().BeFalse("nothing has sent a CacheProbe yet");

        foreach (var _ in Enumerable.Range(0, 3))
        {
            await using var provider = Build();
            var sender = provider.GetRequiredService<ISender>();
            foreach (var n in Enumerable.Range(0, 20))
                (await sender.SendAsync(new CacheProbe(n))).Should().Be(n.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        var cache = Cached("RequestDispatchers");
        cache.Keys.Cast<Type>().Count(type => type == typeof(CacheProbe)).Should().Be(1, "60 sends built one dispatcher");
        cache[typeof(CacheProbe)]!.GetType().GetGenericArguments().Should().Equal([typeof(CacheProbe), typeof(string)],
            "the cached wrapper is closed over the request pair, so a send is a virtual call, not MethodInfo.Invoke");
    }

    [Fact]
    public async Task Publish_ShouldKeepOneTypedDispatcherPerNotificationType()
    {
        Cached("NotificationDispatchers").Contains(typeof(CacheNote)).Should().BeFalse("nothing has published a CacheNote yet");
        var before = CacheNoteHandler.Handled;

        foreach (var _ in Enumerable.Range(0, 3))
        {
            await using var provider = Build();
            var publisher = provider.GetRequiredService<IPublisher>();
            foreach (var __ in Enumerable.Range(0, 20))
                await publisher.PublishAsync(new CacheNote());
        }

        CacheNoteHandler.Handled.Should().Be(before + 60);
        var cache = Cached("NotificationDispatchers");
        cache.Keys.Cast<Type>().Count(type => type == typeof(CacheNote)).Should().Be(1, "60 publishes built one dispatcher");
        cache[typeof(CacheNote)]!.GetType().GetGenericArguments().Should().Equal([typeof(CacheNote)]);
    }

    // The mediator's dispatcher caches are private statics; the proof reads them rather than timing a send.
    private static IDictionary Cached(string field) =>
        (IDictionary)typeof(MediatorImpl).GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
}
