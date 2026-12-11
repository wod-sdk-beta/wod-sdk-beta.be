using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Extensions;
using WoD.Sdk.Beta.Be.Data.Sessions;
using WoD.Sdk.Beta.Be.Data.Specs;
using WoD.Sdk.Beta.Be.Tenancy.Core;

namespace WoD.Sdk.Beta.Be.Data.Dapper.Repositories;

/// <summary>Accesses entity tables through Dapper as the repository the open-generic registrations hand out, taking the entity's validator from the container.</summary>
/// <remarks>A container cannot run a factory for an open generic, so this type resolves <c>IValidator&lt;TEntity&gt;</c> itself and, when none is registered, fails with a message that names the entity and says to register its validator.</remarks>
/// <typeparam name="TEntity">The entity type — must declare <see cref="IHasTableName"/>.</typeparam>
/// <typeparam name="TId">The primary-key type.</typeparam>
internal sealed class ContainerDapperRepository<TEntity, TId>(
    IDbConnectionFactory connectionFactory,
    IServiceProvider services,
    SqlNamingOptions naming,
    ITenantContext? tenantContext = null,
    IDataSession? session = null,
    EntitySpecRegistry? specs = null,
    IOptions<EntitySpecOptions>? specOptions = null)
    : DapperRepository<TEntity, TId>(connectionFactory, services.GetRequiredEntityValidator<TEntity>(), naming, tenantContext, session, specs, specOptions)
    where TEntity : class, IEntityWithId<TId>, IHasTableName
    where TId : notnull, IEquatable<TId>;
