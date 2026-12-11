using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Dapper.Repositories;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Repositories;

namespace WoD.Sdk.Beta.Be.Data;

/// <summary>
/// Registers the CQRS repository split — reads via Dapper (<see cref="IReadRepository{TEntity, TId}"/>),
/// writes via EF Core (<see cref="IWriteRepository{TEntity, TId}"/>). Additive and non-enforcing: apps may
/// still use the unified <see cref="IRepository{TEntity, TId}"/> via <c>AddEfRepositories</c> / <c>AddDapperRepository</c>.
/// </summary>
public static class CqrsRepositoryServiceCollectionExtensions
{
    /// <summary>
    /// Wire the read/write split for a single entity: <see cref="IReadRepository{TEntity, TId}"/> → Dapper,
    /// <see cref="IWriteRepository{TEntity, TId}"/> → EF Core over <typeparamref name="TContext"/>.
    /// </summary>
    /// <remarks>Every write validates first, so resolving <see cref="IWriteRepository{TEntity, TId}"/> needs an <see cref="Foundation.Validation.IValidator{T}"/> registered for <typeparamref name="TEntity"/>; without one resolution fails with an <see cref="InvalidOperationException"/> naming the entity. The read side is read-only and resolves without a validator.</remarks>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <typeparam name="TId">The primary-key type.</typeparam>
    /// <typeparam name="TContext">The DbContext backing the write side.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="lifetime">The service lifetime. Default scoped.</param>
    public static IServiceCollection AddCqrsRepository<TEntity, TId, TContext>(
        this IServiceCollection services,
        ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TEntity : class, IEntityWithId<TId>, IHasTableName
        where TId : notnull, IEquatable<TId>
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddEfWriteRepositories<TContext>(lifetime);
        services.AddDapperReadRepository<TEntity, TId>(lifetime);
        return services;
    }
}
