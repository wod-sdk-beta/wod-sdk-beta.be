using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Extensions;

namespace WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Repositories;

/// <summary>Registration helpers for the EF Core thin repository.</summary>
public static class RepositoryServiceCollectionExtensions
{
    /// <summary>Registers the open-generic <see cref="EfRepository{TEntity, TId}"/> as both <see cref="IRepository{TEntity, TId}"/> and <see cref="IReadRepository{TEntity, TId}"/>, resolving the base <see cref="DbContext"/> from <typeparamref name="TContext"/>; resolve <c>IRepository&lt;MyEntity, Guid&gt;</c> directly for any mapped entity.</summary>
    /// <remarks>Registers a <see cref="DbContext"/> → <typeparamref name="TContext"/> forwarder so the repository's base-typed constructor binds to the app's concrete context; in a multi-context app, call this for the primary context and use <see cref="AddEfRepository{TRepository, TEntity, TId}"/> (concrete subclass) for others. Every write validates first, so resolving a repository needs an <see cref="Foundation.Validation.IValidator{T}"/> registered for its entity; without one resolution fails with an <see cref="InvalidOperationException"/> naming the entity.</remarks>
    /// <typeparam name="TContext">The DbContext type backing the repositories.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="lifetime">The service lifetime for the registered repositories. Default scoped.</param>
    public static IServiceCollection AddEfRepositories<TContext>(
        this IServiceCollection services,
        ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);

        // EfRepository takes a base DbContext — forward it to the concrete TContext.
        services.TryAdd(new ServiceDescriptor(typeof(DbContext), static sp => sp.GetRequiredService<TContext>(), lifetime));

        services.Add(new ServiceDescriptor(typeof(IRepository<,>), typeof(ContainerEfRepository<,>), lifetime));
        services.Add(new ServiceDescriptor(typeof(IReadRepository<,>), typeof(ContainerEfRepository<,>), lifetime));

        return services;
    }

    /// <summary>Registers the EF Core repository for the write side of a CQRS split — binds the open-generic <see cref="IWriteRepository{TEntity, TId}"/> to <see cref="EfRepository{TEntity, TId}"/>. Pair with <c>AddDapperReadRepository&lt;TEntity, TId&gt;()</c> for the read side. Idempotent (safe to call per entity).</summary>
    /// <remarks>Every write validates first, so resolving a write repository needs an <see cref="Foundation.Validation.IValidator{T}"/> registered for its entity; without one resolution fails with an <see cref="InvalidOperationException"/> naming the entity.</remarks>
    /// <typeparam name="TContext">The DbContext type backing the write repositories.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="lifetime">The service lifetime. Default scoped.</param>
    public static IServiceCollection AddEfWriteRepositories<TContext>(
        this IServiceCollection services,
        ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAdd(new ServiceDescriptor(typeof(DbContext), static sp => sp.GetRequiredService<TContext>(), lifetime));
        services.TryAdd(new ServiceDescriptor(typeof(IWriteRepository<,>), typeof(ContainerEfRepository<,>), lifetime));

        return services;
    }

    /// <summary>Registers a concrete repository <typeparamref name="TRepository"/> (a subclass of <see cref="EfRepository{TEntity, TId}"/>) under its repository interfaces — use when an entity needs custom query methods beyond the generic CRUD surface.</summary>
    /// <remarks>Resolving the repository needs an <see cref="Foundation.Validation.IValidator{T}"/> registered for <typeparamref name="TEntity"/>; without one resolution fails with an <see cref="InvalidOperationException"/> naming the entity. The repository is built by the container, so its constructor may take any registered service beside the validator.</remarks>
    /// <typeparam name="TRepository">The concrete repository subclass to register.</typeparam>
    /// <typeparam name="TEntity">The entity type the repository serves.</typeparam>
    /// <typeparam name="TId">The primary-key type.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="lifetime">The service lifetime for the registered repository. Default scoped.</param>
    public static IServiceCollection AddEfRepository<TRepository, TEntity, TId>(
        this IServiceCollection services,
        ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TRepository : EfRepository<TEntity, TId>
        where TEntity : class, IEntityWithId<TId>
        where TId : notnull, IEquatable<TId>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Add(new ServiceDescriptor(typeof(TRepository), static sp =>
        {
            _ = sp.GetRequiredEntityValidator<TEntity>();
            return ActivatorUtilities.CreateInstance<TRepository>(sp);
        }, lifetime));
        services.Add(new ServiceDescriptor(typeof(IRepository<TEntity, TId>), static sp => sp.GetRequiredService<TRepository>(), lifetime));
        services.Add(new ServiceDescriptor(typeof(IReadRepository<TEntity, TId>), static sp => sp.GetRequiredService<TRepository>(), lifetime));
        return services;
    }
}
