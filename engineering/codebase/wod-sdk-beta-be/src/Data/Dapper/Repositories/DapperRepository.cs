using System.Data;
using System.Globalization;
using Dapper;
using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Extensions;
using WoD.Sdk.Beta.Be.Data.Sessions;
using WoD.Sdk.Beta.Be.Data.Specs;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Foundation.Validation;
using WoD.Sdk.Beta.Be.Tenancy.Core;

namespace WoD.Sdk.Beta.Be.Data.Dapper.Repositories;

/// <summary>Accesses straightforward entity tables through Dapper-generated CRUD SQL.</summary>
/// <remarks>
///   - every create and update runs the entity's <see cref="IValidator{T}"/> first and returns its failure without writing
///   - column set defaults to every public instance property with both a getter and a setter
///   - override <see cref="ExcludedOnInsert"/> / <see cref="ExcludedOnUpdate"/> to omit generated columns
///   - id column comes from the <c>Id</c> property name
///   - a registered <see cref="EntitySpec"/> renames the table and columns, ignores properties, leaves store-generated
///     columns out of writes, and declares the token, soft-delete and tenant properties; reads then alias every column
///   - concurrency tokens guard <see cref="UpdateAsync"/> and <see cref="DeleteAsync"/>: a counter is checked and
///     incremented, a stamp checked and replaced, PostgreSQL <c>xmin</c> and SQL Server rowversion checked and read back;
///     a stale token raises <see cref="ConcurrencyConflictException"/>; a nullable counter stored as NULL still matches (<c>IS NOT DISTINCT FROM</c>)
///     and counts as 0 on its first update
///   - when an <see cref="ITenantContext"/> is available, tenant-owned rows (a string tenant property) are stamped and
///     restricted to the current tenant; no tenant means an explicit unscoped system operation
///   - the insert column list, update assignments, token predicates and read columns are built once per repository, not per call; the two that follow
///     <see cref="ExcludedOnInsert"/> / <see cref="ExcludedOnUpdate"/> are built on first use, so an override may read state its own constructor sets
///   - <see cref="CreateRangeAsync"/> inserts in multi-row statements of at most 1,000 rows and 65,535 parameters, not one statement per row
///   - a soft-delete property turns deletes into <c>SET deleted_at</c> and keeps updates off deleted rows, as EF does;
///     <see cref="PurgeByIdAsync"/> removes physically
///   - an update or delete that finds no live row returns a <see cref="AppErrorType.NotFound"/> failure; a stale token
///     on an existing row still raises <see cref="ConcurrencyConflictException"/>
/// </remarks>
/// <typeparam name="TEntity">The entity type — must declare <see cref="IHasTableName"/>.</typeparam>
/// <typeparam name="TId">The primary-key type.</typeparam>
public class DapperRepository<TEntity, TId> : IRepository<TEntity, TId>
    where TEntity : class, IEntityWithId<TId>, IHasTableName
    where TId : notnull, IEquatable<TId>
{
    private const string IdProperty = nameof(IEntityWithId<TId>.Id);
    private const string SoftDeletedAtParameter = "SoftDeletedAt";

    /// <summary>The read half, shared with the read-only Dapper repository, so reads are written once.</summary>
    private readonly DapperReadRepository<TEntity, TId> _reads;
    private readonly DapperTableModel _map;
    private readonly Lazy<InsertPlan> _insert;
    private readonly Lazy<string> _updateAssignments;
    private readonly string _tokenPredicates;
    private readonly string _xminReturning;
    private readonly string _rowVersionOutput;

    /// <summary>The connection factory used for every operation.</summary>
    protected IDbConnectionFactory ConnectionFactory { get; }

    /// <summary>Gets the casing applied to every generated identifier.</summary>
    protected SqlNamingOptions Naming { get; }

    /// <summary>Gets the optional ambient tenant scope used by generated CRUD SQL.</summary>
    protected ITenantContext? TenantContext { get; }

    /// <summary>Gets the validator every create and update runs before writing.</summary>
    protected IValidator<TEntity> Validator { get; }

    /// <summary>Initializes the repository over <paramref name="connectionFactory"/> with the default casing.</summary>
    /// <param name="connectionFactory">The connection factory used for every operation.</param>
    /// <param name="validator">The entity's validator, which guards every create and update.</param>
    public DapperRepository(IDbConnectionFactory connectionFactory, IValidator<TEntity> validator)
        : this(connectionFactory, validator, new SqlNamingOptions())
    {
    }

    /// <summary>Initializes the repository over <paramref name="connectionFactory"/> with an explicit casing.</summary>
    /// <param name="connectionFactory">The connection factory used for every operation.</param>
    /// <param name="validator">The entity's validator, which guards every create and update.</param>
    /// <param name="naming">The casing applied to every generated identifier.</param>
    public DapperRepository(IDbConnectionFactory connectionFactory, IValidator<TEntity> validator, SqlNamingOptions naming)
        : this(connectionFactory, validator, naming, null)
    {
    }

    /// <summary>Initializes an autonomous repository with naming and an ambient tenant scope.</summary>
    /// <param name="connectionFactory">The connection factory used for every operation.</param>
    /// <param name="validator">The entity's validator, which guards every create and update.</param>
    /// <param name="naming">The casing applied to every generated identifier.</param>
    /// <param name="tenantContext">The ambient tenant scope for tenant-owned rows.</param>
    public DapperRepository(IDbConnectionFactory connectionFactory, IValidator<TEntity> validator, SqlNamingOptions naming, ITenantContext? tenantContext)
        : this(connectionFactory, validator, naming, tenantContext, null)
    {
    }

    /// <summary>Initializes the repository with explicit naming, an ambient tenant scope and the registered entity specs.</summary>
    /// <param name="connectionFactory">The connection factory used for every operation.</param>
    /// <param name="validator">The entity's validator, which guards every create and update.</param>
    /// <param name="naming">The casing applied to every generated identifier.</param>
    /// <param name="tenantContext">The ambient tenant scope; pass it for tenant-owned rows.</param>
    /// <param name="session">The optional transaction owner; registered repositories join its active unit.</param>
    /// <param name="specs">The entity specs; the one for <typeparamref name="TEntity"/> shapes the SQL when registered.</param>
    /// <param name="specOptions">What to do with spec features the repository cannot honour; the default throws.</param>
    /// <exception cref="UnsupportedSpecException">The spec asks for what the repository cannot do and the mode is Throw.</exception>
    public DapperRepository(
        IDbConnectionFactory connectionFactory,
        IValidator<TEntity> validator,
        SqlNamingOptions naming,
        ITenantContext? tenantContext = null,
        IDataSession? session = null,
        EntitySpecRegistry? specs = null,
        IOptions<EntitySpecOptions>? specOptions = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(naming);
        ConnectionFactory = connectionFactory;
        Validator = validator;
        Naming = naming;
        TenantContext = tenantContext;
        _reads = new DapperReadRepository<TEntity, TId>(connectionFactory, naming, tenantContext, session, specs, specOptions, () => IncludeSoftDeleted);
        _map = _reads.Map;
        _tokenPredicates = TokenPredicatesOf(_map);
        _xminReturning = _map.Token is { Kind: ConcurrencyTokenKind.Xmin } ? " RETURNING xmin::text::bigint" : string.Empty;
        _rowVersionOutput = _map.Token is { Kind: ConcurrencyTokenKind.RowVersion } token ? $" OUTPUT INSERTED.{token.Column.Column}" : string.Empty;
        _insert = new Lazy<InsertPlan>(BuildInsert, LazyThreadSafetyMode.ExecutionAndPublication);
        _updateAssignments = new Lazy<string>(BuildUpdateAssignments, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Property names omitted from <c>INSERT</c> column lists (identity / store-generated columns). Default: none.</summary>
    protected virtual IReadOnlyCollection<string> ExcludedOnInsert => [];

    /// <summary>Property names omitted from <c>UPDATE</c> SET lists (identity / immutable / computed columns). Default: <c>Id</c>.</summary>
    protected virtual IReadOnlyCollection<string> ExcludedOnUpdate => [IdProperty];

    /// <summary>Gets whether generated reads and updates include logically deleted rows. Defaults to false.</summary>
    protected virtual bool IncludeSoftDeleted => false;

    /// <summary>Gets the clock that stamps a soft delete.</summary>
    protected virtual TimeProvider Clock => TimeProvider.System;

    private string Table => _reads.Table;
    private string IdColumn => _reads.IdColumn;
    private string TenantIdColumn => _reads.TenantIdColumn;
    private string TenantIdParameterReference => _reads.TenantIdParameterReference;
    private string? CurrentTenantId => _reads.CurrentTenantId;

    /// <inheritdoc />
    public virtual Task<TEntity?> GetByIdAsync(TId id, CancellationToken cancellationToken = default)
        => _reads.GetByIdAsync(id, cancellationToken);

    /// <inheritdoc />
    public virtual Task<IReadOnlyList<TEntity>> GetAllAsync(CancellationToken cancellationToken = default)
        => _reads.GetAllAsync(cancellationToken);

    /// <inheritdoc />
    public virtual Task<bool> ExistsAsync(TId id, CancellationToken cancellationToken = default)
        => _reads.ExistsAsync(id, cancellationToken);

    /// <inheritdoc />
    public virtual Task<int> CountAsync(CancellationToken cancellationToken = default)
        => _reads.CountAsync(cancellationToken);

    /// <inheritdoc />
    public virtual async Task<Result<TEntity>> CreateAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (Validator.Validate(entity) is { } invalid)
            return Result<TEntity>.Fail(invalid);

        PrepareInsert(entity);
        await using var lease = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await lease.Connection.ExecuteAsync(
            new CommandDefinition(_insert.Value.Sql, WriteParameters(entity), transaction: lease.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return Result<TEntity>.Ok(entity);
    }

    /// <inheritdoc />
    public virtual async Task<Result> CreateRangeAsync(IEnumerable<TEntity> entities, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var list = entities as IReadOnlyList<TEntity> ?? [.. entities];
        if (Validator.ValidateEach(list) is { } invalid)
            return Result.Fail(invalid);

        if (list.Count == 0)
            return Result.Ok();

        foreach (var entity in list)
            PrepareInsert(entity);

        var plan = _insert.Value;
        await using var lease = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (offset, count) in DapperInsertBatcher.Chunk(list.Count, plan.Columns.Length))
        {
            var parameters = new DynamicParameters();
            for (var row = 0; row < count; row++)
            {
                for (var column = 0; column < plan.Columns.Length; column++)
                    parameters.Add(DapperInsertBatcher.ParameterName(row, column), Widen(plan.Columns[column].Property.GetValue(list[offset + row])));
            }

            await lease.Connection.ExecuteAsync(
                new CommandDefinition(
                    plan.Prefix + DapperInsertBatcher.ValueRows(count, plan.Columns.Length),
                    parameters,
                    transaction: lease.Transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        return Result.Ok();
    }

    /// <inheritdoc />
    public virtual async Task<Result> UpdateAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (Validator.Validate(entity) is { } invalid)
            return Result.Fail(invalid);

        var tenantId = CurrentTenantId;
        if (tenantId is not null)
            _map.Tenant!.Property.SetValue(entity, tenantId);

        var tenantPredicate = tenantId is null ? string.Empty : $" AND {TenantIdColumn} = @{_map.Tenant!.Property.Name}";
        var sql = $"UPDATE {Table} SET {_updateAssignments.Value}{_rowVersionOutput} WHERE {IdColumn} = @{IdProperty}{_tokenPredicates}{tenantPredicate}{LivePredicate}{_xminReturning}";
        var stamp = _map.Token is { Kind: ConcurrencyTokenKind.Stamp } ? Guid.NewGuid().ToString("N") : null;
        await using var lease = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var command = new CommandDefinition(sql, TokenParameters(entity, stamp), transaction: lease.Transaction, cancellationToken: cancellationToken);
        if (_map.Token is not { } token)
        {
            return await lease.Connection.ExecuteAsync(command).ConfigureAwait(false) == 0
                ? await NoLiveRowAsync(entity, tokenGuarded: false, cancellationToken).ConfigureAwait(false)
                : Result.Ok();
        }

        switch (token.Kind)
        {
            case ConcurrencyTokenKind.Xmin:
                if (await lease.Connection.ExecuteScalarAsync<long?>(command).ConfigureAwait(false) is not { } xmin)
                    return await NoLiveRowAsync(entity, tokenGuarded: true, cancellationToken).ConfigureAwait(false);

                token.Column.Property.SetValue(entity, (uint)xmin);
                break;
            case ConcurrencyTokenKind.RowVersion:
                if (await lease.Connection.ExecuteScalarAsync<byte[]?>(command).ConfigureAwait(false) is not { } rowVersion)
                    return await NoLiveRowAsync(entity, tokenGuarded: true, cancellationToken).ConfigureAwait(false);

                token.Column.Property.SetValue(entity, rowVersion);
                break;
            default:
                if (await lease.Connection.ExecuteAsync(command).ConfigureAwait(false) == 0)
                    return await NoLiveRowAsync(entity, tokenGuarded: true, cancellationToken).ConfigureAwait(false);

                token.Column.Property.SetValue(entity, token.Kind == ConcurrencyTokenKind.Stamp ? stamp : Increment(token.Column.Property.GetValue(entity), token.Column.Property.PropertyType));
                break;
        }

        return Result.Ok();
    }

    /// <inheritdoc />
    /// <remarks>An entity with a concurrency token is deleted only while the token still matches.</remarks>
    public virtual async Task<Result> DeleteAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (_map.Token is null)
        {
            var deleted = await DeleteByIdAsync(entity.Id, cancellationToken).ConfigureAwait(false);
            return await deleted.Match(
                found => found ? Task.FromResult<Result>(Result.Ok()) : NoLiveRowAsync(entity, tokenGuarded: false, cancellationToken),
                error => Task.FromResult<Result>(Result.Fail(error))).ConfigureAwait(false);
        }

        var tenantId = CurrentTenantId;
        var parameters = ColumnParameters(entity);
        AddXminToken(parameters, entity);
        var tenantPredicate = string.Empty;
        if (tenantId is not null)
        {
            parameters.Add("ScopeTenantId", tenantId);
            tenantPredicate = $" AND {TenantIdColumn} = @ScopeTenantId";
        }

        parameters.Add(SoftDeletedAtParameter, Clock.GetUtcNow());
        var sql = RemoveSql($"{IdColumn} = @{IdProperty}{_tokenPredicates}{tenantPredicate}", "@" + SoftDeletedAtParameter);
        await using var lease = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var affected = await lease.Connection.ExecuteAsync(
            new CommandDefinition(sql, parameters, transaction: lease.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return affected == 0 ? await NoLiveRowAsync(entity, tokenGuarded: true, cancellationToken).ConfigureAwait(false) : Result.Ok();
    }

    /// <inheritdoc />
    /// <remarks>A soft-delete entity is stamped deleted, not removed; <see cref="PurgeByIdAsync"/> removes it.</remarks>
    public virtual async Task<Result<bool>> DeleteByIdAsync(TId id, CancellationToken cancellationToken = default)
    {
        var parameters = _reads.ParamsForId(id, CurrentTenantId);
        if (_map.SoftDelete is not null)
            parameters.Add(SqlNamingMapper.Par(SoftDeletedAtParameter, Naming.ParameterCase), Clock.GetUtcNow());

        var sql = RemoveSql(
            RemoveWhere(),
            SqlNamingMapper.ParRef(SoftDeletedAtParameter, Naming.ParameterCase));
        await using var lease = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var affected = await lease.Connection.ExecuteAsync(
            new CommandDefinition(sql, parameters, transaction: lease.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return Result<bool>.Ok(affected > 0);
    }

    /// <summary>Physically removes the row <paramref name="id"/>, a soft-deleted one included.</summary>
    /// <param name="id">The primary key.</param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    /// <returns><see langword="true"/> when a row was removed.</returns>
    public virtual async Task<Result<bool>> PurgeByIdAsync(TId id, CancellationToken cancellationToken = default)
    {
        var sql = $"DELETE FROM {Table} WHERE {RemoveWhere()}";
        await using var lease = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var affected = await lease.Connection.ExecuteAsync(
            new CommandDefinition(sql, _reads.ParamsForId(id, CurrentTenantId), transaction: lease.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return Result<bool>.Ok(affected > 0);
    }

    private string RemoveWhere()
    {
        var where = $"{IdColumn} = {SqlNamingMapper.ParRef(IdProperty, Naming.ParameterCase)}";
        return CurrentTenantId is null ? where : $"{where} AND {TenantIdColumn} = {TenantIdParameterReference}";
    }

    /// <summary>A soft-delete table stamps the live row deleted; any other table loses it.</summary>
    private string RemoveSql(string where, string deletedAtReference) => _map.SoftDelete is { } softDelete
        ? $"UPDATE {Table} SET {softDelete.Column} = {deletedAtReference} WHERE {where} AND {softDelete.Column} IS NULL"
        : $"DELETE FROM {Table} WHERE {where}";

    /// <summary>Appended to an update so a soft-deleted row stays out of reach, as it does for reads.</summary>
    private string LivePredicate => _map.SoftDelete is { } softDelete && !IncludeSoftDeleted ? $" AND {softDelete.Column} IS NULL" : string.Empty;

    /// <summary>A write that changed no row: a conflict when the row is live and the token moved, else a missing row.</summary>
    private async Task<Result> NoLiveRowAsync(TEntity entity, bool tokenGuarded, CancellationToken cancellationToken)
    {
        if (tokenGuarded && await _reads.ExistsAsync(entity.Id, cancellationToken).ConfigureAwait(false))
            throw Conflict(entity);

        return Result.Fail(AppError.Of(AppErrorType.NotFound, $"{typeof(TEntity).Name} '{entity.Id}' was not found."));
    }

    private ValueTask<DataConnectionLease> OpenConnectionAsync(CancellationToken cancellationToken)
        => _reads.OpenConnectionAsync(cancellationToken);

    private DynamicParameters ParamsForId(TId id, string? tenantId) => _reads.ParamsForId(id, tenantId);

    /// <summary>Stamps the current tenant and, for a stamp token, a first stamp before an insert.</summary>
    private void PrepareInsert(TEntity entity)
    {
        var tenantId = CurrentTenantId;
        if (tenantId is not null)
            _map.Tenant!.Property.SetValue(entity, tenantId);

        if (_map.Token is { Kind: ConcurrencyTokenKind.Stamp } token && string.IsNullOrEmpty(token.Column.Property.GetValue(entity) as string))
            token.Column.Property.SetValue(entity, Guid.NewGuid().ToString("N"));
    }

    /// <summary>The insert statement shapes: the columns written, the single-row statement and the multi-row statement's head.</summary>
    private sealed record InsertPlan(DapperColumnModel[] Columns, string Sql, string Prefix);

    private InsertPlan BuildInsert()
    {
        var columns = _map.Columns.Where(column => !column.InsertExcluded && !ExcludedOnInsert.Contains(column.Property.Name)).ToArray();
        var prefix = $"INSERT INTO {Table} ({string.Join(", ", columns.Select(column => column.Column))}) VALUES ";
        var valueList = string.Join(", ", columns.Select(column => "@" + column.Property.Name)); // Dapper binds @PropertyName from the entity
        return new InsertPlan(columns, $"{prefix}({valueList})", prefix);
    }

    /// <summary>The <c>SET</c> list: every updatable column, with a counter incremented in place and a stamp replaced.</summary>
    private string BuildUpdateAssignments()
    {
        var token = _map.Token;
        var assignments = _map.Columns
            .Where(column => !column.UpdateExcluded
                && !ExcludedOnUpdate.Contains(column.Property.Name)
                && column.Property.Name != IdProperty
                && column != token?.Column)
            .Select(column => $"{column.Column} = @{column.Property.Name}");
        return string.Join(", ", token switch
        {
            { Kind: ConcurrencyTokenKind.Counter } counter when AllowsNull(counter.Column) => assignments.Append($"{counter.Column.Column} = COALESCE({counter.Column.Column}, 0) + 1"),
            { Kind: ConcurrencyTokenKind.Counter } counter => assignments.Append($"{counter.Column.Column} = {counter.Column.Column} + 1"),
            { Kind: ConcurrencyTokenKind.Stamp } stamp => assignments.Append($"{stamp.Column.Column} = @NewStamp"),
            _ => assignments,
        });
    }

    /// <summary>The <c>WHERE</c> condition the token adds: the row still carries the token the entity was read with.</summary>
    /// <remarks>A nullable counter compares with <c>IS NOT DISTINCT FROM</c>, so a row stored as NULL still matches the NULL the entity was read with; <c>= NULL</c> never does.</remarks>
    private static string TokenPredicatesOf(DapperTableModel map) => map.Token switch
    {
        { Kind: ConcurrencyTokenKind.Xmin } => " AND xmin::text::bigint = @XminToken",
        { Kind: ConcurrencyTokenKind.Counter } counter when AllowsNull(counter.Column) => $" AND {counter.Column.Column} IS NOT DISTINCT FROM @{counter.Column.Property.Name}",
        { } token => $" AND {token.Column.Column} = @{token.Column.Property.Name}",
        null => string.Empty,
    };

    /// <summary>Whether the column's property is a <see cref="Nullable{T}"/>, so the table may store NULL in it.</summary>
    private static bool AllowsNull(DapperColumnModel column) => Nullable.GetUnderlyingType(column.Property.PropertyType) is not null;

    /// <summary>The entity itself, or its values when a token or an unsigned column needs parameters of its own.</summary>
    private object TokenParameters(TEntity entity, string? newStamp)
    {
        if (newStamp is null && _map.Token is not { Kind: ConcurrencyTokenKind.Xmin } && !_map.HasUnsignedColumns)
            return entity;

        var parameters = ColumnParameters(entity);
        AddXminToken(parameters, entity);
        if (newStamp is not null)
            parameters.Add("NewStamp", newStamp);
        return parameters;
    }

    /// <summary>The entity itself, or its values with unsigned numbers widened, which every provider accepts.</summary>
    private object WriteParameters(TEntity entity) => _map.HasUnsignedColumns ? ColumnParameters(entity) : entity;

    private DynamicParameters ColumnParameters(TEntity entity)
    {
        var parameters = new DynamicParameters();
        foreach (var column in _map.Columns)
        {
            parameters.Add(column.Property.Name, Widen(column.Property.GetValue(entity)));
        }

        return parameters;
    }

    /// <summary>The value, with an unsigned number widened to a signed type every provider accepts.</summary>
    private static object? Widen(object? value) => value switch
    {
        uint number => (long)number,
        ushort number => (int)number,
        ulong number => (decimal)number,
        _ => value,
    };

    private void AddXminToken(DynamicParameters parameters, TEntity entity)
    {
        if (_map.Token is { Kind: ConcurrencyTokenKind.Xmin } xmin)
            parameters.Add("XminToken", (long)(uint)xmin.Column.Property.GetValue(entity)!);
    }

    /// <summary>The counter plus one, in the counter's own type (uint, int or long, nullable or not); a null counter becomes 1.</summary>
    private static object Increment(object? counter, Type type)
        => Convert.ChangeType(Convert.ToInt64(counter, CultureInfo.InvariantCulture) + 1, Nullable.GetUnderlyingType(type) ?? type, CultureInfo.InvariantCulture);

    private static ConcurrencyConflictException Conflict(TEntity entity) => new(typeof(TEntity), entity.Id);
}
