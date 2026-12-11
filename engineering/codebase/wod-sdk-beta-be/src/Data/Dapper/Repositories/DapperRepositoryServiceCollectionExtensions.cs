using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Extensions;

namespace WoD.Sdk.Beta.Be.Data.Dapper.Repositories;

/// <summary>Registration helpers for the Dapper thin repository.</summary>
public static class DapperRepositoryServiceCollectionExtensions
{
    /// <summary>Registers <see cref="DapperRepository{TEntity, TId}"/> as both <see cref="IRepository{TEntity, TId}"/> and <see cref="IReadRepository{TEntity, TId}"/> for a single entity. Requires an <see cref="IDbConnectionFactory"/> to be registered.</summary>
    /// <remarks>Applies <see cref="DapperServiceCollectionExtensions.AddDapperConventions"/> (idempotent) so the snake_case-column → PascalCase-property mapping the repo's <c>SELECT *</c> relies on is guaranteed — without it, multi-word columns (e.g. <c>price_usd</c>) silently bind as default values. Every write validates first, so resolving the repository needs an <see cref="Foundation.Validation.IValidator{T}"/> registered for <typeparamref name="TEntity"/>; without one resolution fails with an <see cref="InvalidOperationException"/> naming the entity.</remarks>
    /// <typeparam name="TEntity">The entity type the repository serves.</typeparam>
    /// <typeparam name="TId">The primary-key type.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="lifetime">The service lifetime for the registered repository. Default scoped.</param>
    public static IServiceCollection AddDapperRepository<TEntity, TId>(
        this IServiceCollection services,
        ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TEntity : class, IEntityWithId<TId>, IHasTableName
        where TId : notnull, IEquatable<TId>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDapperConventions();
        services.Add(new ServiceDescriptor(typeof(IRepository<TEntity, TId>), typeof(ContainerDapperRepository<TEntity, TId>), lifetime));
        services.Add(new ServiceDescriptor(typeof(IReadRepository<TEntity, TId>), typeof(ContainerDapperRepository<TEntity, TId>), lifetime));
        return services;
    }

    /// <summary>Registers a read-only Dapper repository for the read side of a CQRS split — binds <see cref="IReadRepository{TEntity, TId}"/> only (not <see cref="IWriteRepository{TEntity, TId}"/>/<see cref="IRepository{TEntity, TId}"/>). Pair with <c>AddEfWriteRepositories&lt;TContext&gt;()</c>. Requires an <see cref="IDbConnectionFactory"/>. Idempotent per entity.</summary>
    /// <remarks>The registered type has no write half, so it needs no <see cref="Foundation.Validation.IValidator{T}"/>: a read side can map projection models that have no entity validator. Only the write registrations — <c>AddDapperRepository</c>, <c>AddEfRepositories</c>, <c>AddEfWriteRepositories</c> — require one.</remarks>
    /// <typeparam name="TEntity">The entity type the read repository serves.</typeparam>
    /// <typeparam name="TId">The primary-key type.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="lifetime">The service lifetime. Default scoped.</param>
    public static IServiceCollection AddDapperReadRepository<TEntity, TId>(
        this IServiceCollection services,
        ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TEntity : class, IEntityWithId<TId>, IHasTableName
        where TId : notnull, IEquatable<TId>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDapperConventions();
        services.TryAdd(new ServiceDescriptor(typeof(IReadRepository<TEntity, TId>), typeof(DapperReadRepository<TEntity, TId>), lifetime));
        return services;
    }

    /// <summary>Registers a concrete repository <typeparamref name="TRepository"/> (a subclass of <see cref="DapperRepository{TEntity, TId}"/>) under its repository interfaces. Use when an entity needs custom queries or excluded-column overrides beyond the generic surface.</summary>
    /// <remarks>Resolving the repository needs an <see cref="Foundation.Validation.IValidator{T}"/> registered for <typeparamref name="TEntity"/>; without one resolution fails with an <see cref="InvalidOperationException"/> naming the entity. The repository is built by the container, so its constructor may take any registered service beside the validator.</remarks>
    /// <typeparam name="TRepository">The concrete repository subclass to register.</typeparam>
    /// <typeparam name="TEntity">The entity type the repository serves.</typeparam>
    /// <typeparam name="TId">The primary-key type.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="lifetime">The service lifetime for the registered repository. Default scoped.</param>
    public static IServiceCollection AddDapperRepository<TRepository, TEntity, TId>(
        this IServiceCollection services,
        ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TRepository : DapperRepository<TEntity, TId>
        where TEntity : class, IEntityWithId<TId>, IHasTableName
        where TId : notnull, IEquatable<TId>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDapperConventions();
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
