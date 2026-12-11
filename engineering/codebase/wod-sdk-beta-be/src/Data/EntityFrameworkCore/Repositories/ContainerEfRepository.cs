using Microsoft.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Extensions;

namespace WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Repositories;

/// <summary>Accesses entities through EF Core as the repository the open-generic registrations hand out, taking the entity's validator from the container.</summary>
/// <remarks>A container cannot run a factory for an open generic, so this type resolves <c>IValidator&lt;TEntity&gt;</c> itself and, when none is registered, fails with a message that names the entity and says to register its validator.</remarks>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TId">The primary-key type.</typeparam>
internal sealed class ContainerEfRepository<TEntity, TId>(DbContext context, IServiceProvider services)
    : EfRepository<TEntity, TId>(context, services.GetRequiredEntityValidator<TEntity>())
    where TEntity : class, IEntityWithId<TId>
    where TId : notnull, IEquatable<TId>;
