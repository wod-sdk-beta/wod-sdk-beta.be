using Dapper;
using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Sessions;
using WoD.Sdk.Beta.Be.Data.Specs;
using WoD.Sdk.Beta.Be.Tenancy.Core;

namespace WoD.Sdk.Beta.Be.Data.Dapper.Repositories;

/// <summary>Accesses entity tables through Dapper-generated SELECT SQL, reads only, so a CQRS read side needs no entity validator.</summary>
/// <remarks>
///   - implements <see cref="IReadRepository{TEntity, TId}"/> and nothing else: it has no write half and takes no <c>IValidator&lt;TEntity&gt;</c>
///   - <see cref="DapperRepository{TEntity, TId}"/> composes this type for its reads, so the select list, soft-delete filter,
///     tenant scope and session join are written once
///   - the table, column, tenant and soft-delete shape comes from the same <see cref="EntitySpec"/> rules as the full repository
/// </remarks>
/// <typeparam name="TEntity">The entity type — must declare <see cref="IHasTableName"/>.</typeparam>
/// <typeparam name="TId">The primary-key type.</typeparam>
internal sealed class DapperReadRepository<TEntity, TId> : IReadRepository<TEntity, TId>
    where TEntity : class, IEntityWithId<TId>, IHasTableName
    where TId : notnull, IEquatable<TId>
{
    private const string IdProperty = nameof(IEntityWithId<TId>.Id);

    /// <summary>The spec the marker interfaces imply, used when none is registered.</summary>
    private static readonly EntitySpec Conventional = new EntitySpecBuilder<TEntity>().Build();

    private readonly IDbConnectionFactory _connectionFactory;
    private readonly SqlNamingOptions _naming;
    private readonly ITenantContext? _tenantContext;
    private readonly IDataSession? _session;
    private readonly Func<bool> _includeSoftDeleted;
    private readonly string _readColumns;
    private readonly string _softDeleteClause;

    /// <summary>Initializes a read-only repository that excludes logically deleted rows.</summary>
    /// <param name="connectionFactory">The connection factory used for every read.</param>
    /// <param name="naming">The casing applied to every generated identifier.</param>
    /// <param name="tenantContext">The ambient tenant scope; reads of tenant-owned rows are restricted to it.</param>
    /// <param name="session">The optional transaction owner; reads join its active unit.</param>
    /// <param name="specs">The entity specs; the one for <typeparamref name="TEntity"/> shapes the SQL when registered.</param>
    /// <param name="specOptions">What to do with spec features the repository cannot honour; the default throws.</param>
    /// <exception cref="UnsupportedSpecException">The spec asks for what the repository cannot do and the mode is Throw.</exception>
    public DapperReadRepository(
        IDbConnectionFactory connectionFactory,
        SqlNamingOptions naming,
        ITenantContext? tenantContext = null,
        IDataSession? session = null,
        EntitySpecRegistry? specs = null,
        IOptions<EntitySpecOptions>? specOptions = null)
        : this(connectionFactory, naming, tenantContext, session, specs, specOptions, null)
    {
    }

    /// <summary>Initializes the read half a full repository composes, asking it per read whether logically deleted rows are included.</summary>
    /// <param name="connectionFactory">The connection factory used for every read.</param>
    /// <param name="naming">The casing applied to every generated identifier.</param>
    /// <param name="tenantContext">The ambient tenant scope; reads of tenant-owned rows are restricted to it.</param>
    /// <param name="session">The optional transaction owner; reads join its active unit.</param>
    /// <param name="specs">The entity specs; the one for <typeparamref name="TEntity"/> shapes the SQL when registered.</param>
    /// <param name="specOptions">What to do with spec features the repository cannot honour; the default throws.</param>
    /// <param name="includeSoftDeleted">Whether a read includes logically deleted rows; null means it never does.</param>
    /// <exception cref="UnsupportedSpecException">The spec asks for what the repository cannot do and the mode is Throw.</exception>
    internal DapperReadRepository(
        IDbConnectionFactory connectionFactory,
        SqlNamingOptions naming,
        ITenantContext? tenantContext,
        IDataSession? session,
        EntitySpecRegistry? specs,
        IOptions<EntitySpecOptions>? specOptions,
        Func<bool>? includeSoftDeleted)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(naming);
        _connectionFactory = connectionFactory;
        _naming = naming;
        _tenantContext = tenantContext;
        _session = session;
        _includeSoftDeleted = includeSoftDeleted ?? (() => false);
        Map = DapperTableMapper.Map(
            typeof(TEntity),
            Conventional,
            specs?.Find(typeof(TEntity)),
            naming,
            specOptions?.Value.Unsupported ?? UnsupportedSpecMode.Throw);
        _readColumns = BuildReadColumns(Map);
        _softDeleteClause = Map.SoftDelete is { } softDelete ? $" AND {softDelete.Column} IS NULL" : string.Empty;
    }

    /// <summary>Gets the table and column mapping every generated statement is built from.</summary>
    internal DapperTableModel Map { get; }

    internal string Table => Map.Table;

    internal string IdColumn => Map.Key.Column;

    internal string TenantIdColumn => Map.Tenant!.Column;

    internal string TenantIdParameterReference => SqlNamingMapper.ParRef(Map.Tenant!.Property.Name, _naming.ParameterCase);

    /// <summary>Gets the tenant the current scope restricts rows to, or null for a table with no tenant column or an unscoped system operation.</summary>
    internal string? CurrentTenantId => Map.Tenant is null ? null : _tenantContext?.TenantId;

    /// <summary>The select list, built once: <see cref="BuildReadColumns"/> of the mapping.</summary>
    private string ReadColumns => _readColumns;

    /// <summary>The live-rows condition, built once; empty for a table without soft delete or while the owner includes deleted rows.</summary>
    private string SoftDeletePredicate => _softDeleteClause.Length > 0 && !_includeSoftDeleted() ? _softDeleteClause : string.Empty;

    private string TenantIdParameter => SqlNamingMapper.Par(Map.Tenant!.Property.Name, _naming.ParameterCase);

    /// <inheritdoc />
    public async Task<TEntity?> GetByIdAsync(TId id, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {ReadColumns} FROM {Table} WHERE {IdColumn} = {SqlNamingMapper.ParRef(IdProperty, _naming.ParameterCase)}{SoftDeletePredicate}";
        var tenantId = CurrentTenantId;
        if (tenantId is not null)
            sql += $" AND {TenantIdColumn} = {TenantIdParameterReference}";

        await using var lease = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await lease.Connection.QuerySingleOrDefaultAsync<TEntity>(
            new CommandDefinition(sql, ParamsForId(id, tenantId), transaction: lease.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TEntity>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {ReadColumns} FROM {Table} WHERE 1 = 1{SoftDeletePredicate}";
        var tenantId = CurrentTenantId;
        if (tenantId is not null)
            sql += $" AND {TenantIdColumn} = {TenantIdParameterReference}";

        await using var lease = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await lease.Connection.QueryAsync<TEntity>(
            new CommandDefinition(sql, ParamsForTenant(tenantId), transaction: lease.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    /// <inheritdoc />
    public async Task<bool> ExistsAsync(TId id, CancellationToken cancellationToken = default)
    {
        var tenantId = CurrentTenantId;
        var tenantPredicate = tenantId is null ? string.Empty : $" AND {TenantIdColumn} = {TenantIdParameterReference}";
        var sql = $"SELECT EXISTS (SELECT 1 FROM {Table} WHERE {IdColumn} = {SqlNamingMapper.ParRef(IdProperty, _naming.ParameterCase)}{tenantPredicate}{SoftDeletePredicate})";
        await using var lease = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await lease.Connection.ExecuteScalarAsync<bool>(
            new CommandDefinition(sql, ParamsForId(id, tenantId), transaction: lease.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT COUNT(*) FROM {Table} WHERE 1 = 1{SoftDeletePredicate}";
        var tenantId = CurrentTenantId;
        if (tenantId is not null)
            sql += $" AND {TenantIdColumn} = {TenantIdParameterReference}";

        await using var lease = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await lease.Connection.ExecuteScalarAsync<int>(
            new CommandDefinition(sql, ParamsForTenant(tenantId), transaction: lease.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>
    /// The select list: every mapped column aliased to its property under a registered spec, else <c>*</c>, which the
    /// snake_case convention maps; PostgreSQL's <c>xmin</c> is selected explicitly either way.
    /// </summary>
    private static string BuildReadColumns(DapperTableModel map) => map.ExplicitReads
        ? string.Join(", ", map.Columns.Select(column => $"{column.Column} AS \"{column.Property.Name}\""))
        : map.Token is { Kind: ConcurrencyTokenKind.Xmin } xmin ? $"*, xmin AS \"{xmin.Column.Property.Name}\"" : "*";

    /// <summary>Opens the connection a statement runs on: the session's when one is registered, else a fresh one.</summary>
    internal async ValueTask<DataConnectionLease> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        if (_session is not null)
        {
            return await _session.OpenConnectionAsync(_connectionFactory, cancellationToken).ConfigureAwait(false);
        }
        return new DataConnectionLease(
            await _connectionFactory.CreateOpenAsync(cancellationToken).ConfigureAwait(false),
            null,
            null);
    }

    /// <summary>Builds the id parameter, plus the tenant parameter when a tenant scope applies.</summary>
    internal DynamicParameters ParamsForId(TId id, string? tenantId)
    {
        var parameters = new DynamicParameters();
        parameters.Add(SqlNamingMapper.Par(IdProperty, _naming.ParameterCase), id);
        AddTenantParameter(parameters, tenantId);
        return parameters;
    }

    private DynamicParameters? ParamsForTenant(string? tenantId)
    {
        if (tenantId is null)
            return null;

        var parameters = new DynamicParameters();
        AddTenantParameter(parameters, tenantId);
        return parameters;
    }

    private void AddTenantParameter(DynamicParameters parameters, string? tenantId)
    {
        if (tenantId is not null)
            parameters.Add(TenantIdParameter, tenantId);
    }
}
