using System.Text.Json;
using WoD.Sdk.Beta.Be.Data.Sessions;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Idempotency;
using WoD.Sdk.Beta.Be.Identity.CurrentUser;
using WoD.Sdk.Beta.Be.Tenancy.Core;

namespace WoD.Sdk.Beta.Be.Mediator.Idempotency;

/// <summary>Deduplicates successful operations within request, tenant and principal scope.</summary>
/// <typeparam name="TRequest">The request contract.</typeparam>
/// <typeparam name="TResponse">The response contract.</typeparam>
/// <param name="store">The ownership and response store.</param>
/// <param name="session">An optional transaction owner delaying cached success until commit.</param>
/// <param name="tenant">Optional server-owned tenant context.</param>
/// <param name="currentUser">Optional server-owned principal context.</param>
/// <param name="options">Optional replay lifetime; null keeps the defaults.</param>
public sealed class DeduplicatingInterceptor<TRequest, TResponse>(
    IIdempotencyRepository store,
    IDataSession? session = null,
    ITenantContext? tenant = null,
    ICurrentUserService? currentUser = null,
    IdempotencyOptions? options = null) : IRequestInterceptor<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly TimeSpan _ttl = options?.Ttl ?? new IdempotencyOptions().Ttl;

    /// <inheritdoc />
    public async ValueTask<TResponse> HandleAsync(
        TRequest request,
        RequestHandlerDelegate<TResponse> nextStep,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(nextStep);
        if (request is not IIdempotent idempotent)
        {
            return await nextStep().ConfigureAwait(false);
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotent.IdempotencyKey);
        string key = JsonSerializer.Serialize(new[]
        {
            typeof(TRequest).FullName ?? typeof(TRequest).Name,
            tenant?.TenantId,
            currentUser?.Kind.ToString(),
            currentUser?.Id?.ToString(),
            idempotent.IdempotencyKey
        });
        var (acquired, cached, ownership) = await store.TryAcquireAsync(key, typeof(TResponse), cancellationToken).ConfigureAwait(false);
        if (!acquired)
        {
            if (cached is TResponse response)
            {
                return response;
            }
            if (cached is null && default(TResponse) is null)
            {
                return default!;
            }
            throw new InvalidOperationException("The cached idempotent response has an incompatible type.");
        }

        bool deferred = false;
        try
        {
            TResponse response = await nextStep().ConfigureAwait(false);
            if (response is IResult { IsSuccess: false }
                || session?.State is DataSessionState.RolledBack or DataSessionState.Faulted or DataSessionState.Disposed)
            {
                return response;
            }
            if (session?.State == DataSessionState.Active)
            {
                session.OnRolledBack(_ => new ValueTask(store.ReleaseAsync(key, ownership, CancellationToken.None)));
                await session.OnCommittedAsync(token =>
                    new ValueTask(store.StoreAsync(key, ownership, response, _ttl, token))).ConfigureAwait(false);
                deferred = true;
            }
            else
            {
                // A completed effect retains ownership if replay publication fails; retrying it could duplicate the effect.
                deferred = true;
                await store.StoreAsync(key, ownership, response, _ttl, CancellationToken.None).ConfigureAwait(false);
            }
            return response;
        }
        finally
        {
            if (!deferred)
            {
                await store.ReleaseAsync(key, ownership, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}
