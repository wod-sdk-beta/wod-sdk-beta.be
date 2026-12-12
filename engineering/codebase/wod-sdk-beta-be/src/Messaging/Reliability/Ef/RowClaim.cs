using Microsoft.EntityFrameworkCore.Storage;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>A batch of claimed rows and the transaction holding their locks when the claim took any.</summary>
/// <typeparam name="TEntity">The claimed entity.</typeparam>
/// <param name="rows">The claimed rows, tracked by the claiming context.</param>
/// <param name="transaction">The transaction holding the row locks; null when the claim is unlocked.</param>
internal sealed class RowClaim<TEntity>(IReadOnlyList<TEntity> rows, IDbContextTransaction? transaction = null) : IAsyncDisposable
{
    /// <summary>The claimed rows.</summary>
    public IReadOnlyList<TEntity> Rows => rows;

    /// <summary>Releases the row locks after the caller saved its changes.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task CommitAsync(CancellationToken cancellationToken) => transaction is null ? Task.CompletedTask : transaction.CommitAsync(cancellationToken);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => transaction is null ? ValueTask.CompletedTask : transaction.DisposeAsync();
}
