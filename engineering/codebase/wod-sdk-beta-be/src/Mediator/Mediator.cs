using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace WoD.Sdk.Beta.Be.Mediator;

/// <summary>Provides the default <see cref="IMediator"/> — resolves handlers and pipeline behaviors via DI, caching one typed dispatcher per request type.</summary>
/// <param name="serviceProvider">The provider that resolves handlers and pipeline behaviors.</param>
public sealed class Mediator(IServiceProvider serviceProvider) : IMediator
{
    private static readonly ConcurrentDictionary<Type, object> RequestDispatchers = new();
    private static readonly ConcurrentDictionary<Type, object> NotificationDispatchers = new();

    /// <inheritdoc />
    /// <param name="request">The request to dispatch.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    public ValueTask<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var dispatcher = (RequestDispatcher<TResponse>)RequestDispatchers.GetOrAdd(request.GetType(), BuildRequestDispatcher<TResponse>);
        return dispatcher.DispatchAsync(serviceProvider, request, cancellationToken);
    }

    /// <inheritdoc />
    /// <param name="request">The request to dispatch.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    public ValueTask<Unit> SendAsync(IRequest request, CancellationToken cancellationToken = default)
        => SendAsync<Unit>(request, cancellationToken);

    /// <inheritdoc />
    /// <param name="notification">The notification to dispatch.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    public ValueTask PublishAsync<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
        where TNotification : INotification
    {
        ArgumentNullException.ThrowIfNull(notification);
        var dispatcher = (NotificationDispatcher)NotificationDispatchers.GetOrAdd(notification.GetType(), BuildNotificationDispatcher);
        return dispatcher.DispatchAsync(serviceProvider, notification, cancellationToken);
    }

    private static object BuildRequestDispatcher<TResponse>(Type requestType) =>
        Activator.CreateInstance(typeof(RequestDispatcher<,>).MakeGenericType(requestType, typeof(TResponse)))!;

    private static object BuildNotificationDispatcher(Type notificationType) =>
        Activator.CreateInstance(typeof(NotificationDispatcher<>).MakeGenericType(notificationType))!;

    private abstract class RequestDispatcher<TResponse>
    {
        public abstract ValueTask<TResponse> DispatchAsync(IServiceProvider sp, IRequest<TResponse> request, CancellationToken ct);
    }

    private sealed class RequestDispatcher<TRequest, TResponse> : RequestDispatcher<TResponse>
        where TRequest : notnull, IRequest<TResponse>
    {
        public override ValueTask<TResponse> DispatchAsync(IServiceProvider sp, IRequest<TResponse> request, CancellationToken ct)
        {
            var typed = (TRequest)request;
            var handler = sp.GetRequiredService<IRequestHandler<TRequest, TResponse>>();
            var services = sp.GetServices<IRequestInterceptor<TRequest, TResponse>>();
            var interceptors = services as IRequestInterceptor<TRequest, TResponse>[] ?? [.. services];

            RequestHandlerDelegate<TResponse> pipeline = () => handler.HandleAsync(typed, ct);
            // Last registered sits next to the handler, the first one outermost.
            for (var i = interceptors.Length - 1; i >= 0; i--)
            {
                var interceptor = interceptors[i];
                var next = pipeline;
                pipeline = () => interceptor.HandleAsync(typed, next, ct);
            }

            // Return the pipeline head directly (no await) so a sync-completing chain stays sync; each step awaits nextStep() once.
            return pipeline();
        }
    }

    private abstract class NotificationDispatcher
    {
        public abstract ValueTask DispatchAsync(IServiceProvider sp, INotification notification, CancellationToken ct);
    }

    private sealed class NotificationDispatcher<TNotification> : NotificationDispatcher
        where TNotification : INotification
    {
        public override async ValueTask DispatchAsync(IServiceProvider sp, INotification notification, CancellationToken ct)
        {
            var typed = (TNotification)notification;
            // Sequential by default; a throwing handler aborts the rest.
            foreach (var handler in sp.GetServices<INotificationHandler<TNotification>>())
                await handler.HandleAsync(typed, ct).ConfigureAwait(false);
        }
    }
}
