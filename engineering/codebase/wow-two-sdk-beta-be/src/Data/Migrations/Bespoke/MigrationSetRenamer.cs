using System.Data.Common;
using Microsoft.Extensions.Options;
using WoW.Two.Sdk.Beta.Be.Foundation.Errors;

namespace WoW.Two.Sdk.Beta.Be.Data.Migrations.Bespoke;

/// <summary>Moves a set's history, event and seed tables from a former set name to its own, so a renamed set keeps what it applied.</summary>
/// <remarks>
///   - a locked verb runs it under the set's advisory locks, before it reads history or the owner marker
///   - moves when one former name holds tables and the set holds none; refuses when both do, or when two former names do
///   - a rerun finds no former table and changes nothing
/// </remarks>
/// <param name="dialect">The set's dialect, which probes and renames the tables.</param>
/// <param name="options">The set's options: name, former names, schema and tables.</param>
/// <param name="clock">The clock stamping the <c>rename</c> event.</param>
/// <param name="audit">Who and which job runs the verb.</param>
internal sealed class MigrationSetRenamer(IMigrationDialect dialect, MigrationOptions options, TimeProvider clock, IOptions<MigrationAuditOptions>? audit)
{
    /// <summary>The history-table suffix of a named set, which a former name's tables derive from.</summary>
    private const string HistorySuffix = "_migration_history";

    private readonly MigrationSchemaOwnerStore _owners = new(dialect, options);
    private readonly MigrationEventStore _events = new(dialect, options, clock, audit);

    /// <summary>Moves a former name's tables to the set's own names when one former name holds them and the set holds none.</summary>
    /// <param name="connection">The open connection holding the set's advisory locks.</param>
    /// <param name="transaction">The verb's transaction, such as a dry run's, or null to commit the move in its own.</param>
    /// <param name="ct">Token to cancel the operation.</param>
    /// <returns>The conflict that refuses the move, or null, and the former name the tables moved from, or null when nothing moved.</returns>
    public async Task<(AppError? Conflict, string? RenamedFrom)> RenameAsync(DbConnection connection, DbTransaction? transaction, CancellationToken ct)
    {
        if (options.FormerSetNames.Count == 0)
            return (null, null);

        var own = TablesOf(options);
        var held = new List<(string Former, List<(string From, string To)> Moves)>();
        foreach (var former in options.FormerSetNames.Distinct(StringComparer.Ordinal))
        {
            var moves = new List<(string From, string To)>();
            foreach (var (from, to) in TablesOf(options with { TableName = former + HistorySuffix }).Zip(own))
            {
                if (await dialect.TableExistsAsync(connection, transaction, options.SchemaName, from, ct))
                    moves.Add((from, to));
            }

            if (moves.Count > 0)
                held.Add((former, moves));
        }

        if (held.Count == 0)
            return (null, null);

        if (held.Count > 1)
        {
            return (Conflict(
                $"tables under several former names: {string.Join("; ", held.Select(entry => $"'{entry.Former}' ({string.Join(", ", entry.Moves.Select(move => move.From))})"))}. " +
                "Keep one name's tables before it migrates."), null);
        }

        var (formerName, tableMoves) = held[0];
        var existing = new List<string>();
        foreach (var table in own)
        {
            if (await dialect.TableExistsAsync(connection, transaction, options.SchemaName, table, ct))
                existing.Add(table);
        }

        if (existing.Count > 0)
        {
            return (Conflict(
                $"tables under both its own name ({string.Join(", ", existing)}) and its former name '{formerName}' " +
                $"({string.Join(", ", tableMoves.Select(move => move.From))}). Merge or drop one side before it migrates."), null);
        }

        // The tables, the marker and the event commit together, so a failed move leaves the former name whole.
        await using var ownTransaction = transaction is null ? await connection.BeginTransactionAsync(ct) : null;
        var tx = transaction ?? ownTransaction;
        foreach (var (from, to) in tableMoves)
            await dialect.RenameTableAsync(connection, tx, options.SchemaName, from, to, ct);

        await _owners.RelabelAsync(connection, tx, formerName, ct);
        var detail = $"renamed from '{formerName}': {string.Join(", ", tableMoves.Select(move => $"{move.From} -> {move.To}"))}";
        await _events.RecordAsync(connection, tx, MigrationEventVerbs.Rename, [], detail, ct);

        if (ownTransaction is not null)
            await ownTransaction.CommitAsync(ct);
        return (null, formerName);
    }

    /// <summary>Lists a set's history, event and seed tables, in that order.</summary>
    /// <param name="set">The set's options, or a copy naming a former history table.</param>
    private static string[] TablesOf(MigrationOptions set) => [set.TableName, set.EventsTableName, set.SeedHistoryTableName];

    private AppError Conflict(string reason) => AppError.Of(
        AppErrorType.Conflict,
        $"Set '{options.SetName}' keeps {reason}",
        new Dictionary<string, object?> { ["formerSetNames"] = options.FormerSetNames.ToList() });
}
