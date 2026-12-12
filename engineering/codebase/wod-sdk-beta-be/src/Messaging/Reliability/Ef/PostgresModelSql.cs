using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>Quotes the schema, table and column names of an entity from the context's EF model, for hand-written PostgreSQL.</summary>
/// <remarks>Names come from the model, never from literals, so any naming convention or schema works.</remarks>
internal static class PostgresModelSql
{
    /// <summary>The schema-qualified, quoted table of <typeparamref name="TEntity"/>.</summary>
    /// <typeparam name="TEntity">The mapped entity.</typeparam>
    /// <param name="context">The context whose model maps it.</param>
    public static string Table<TEntity>(DbContext context)
        where TEntity : class
    {
        var (entityType, table, _) = Identify<TEntity>(context);
        return entityType.GetSchema() is { Length: > 0 } schema ? $"{Quote(schema)}.{Quote(table)}" : Quote(table);
    }

    /// <summary>The quoted column that <typeparamref name="TEntity"/>.<paramref name="property"/> maps to.</summary>
    /// <typeparam name="TEntity">The mapped entity.</typeparam>
    /// <param name="context">The context whose model maps it.</param>
    /// <param name="property">The CLR property name.</param>
    public static string Column<TEntity>(DbContext context, string property)
        where TEntity : class
    {
        var (entityType, _, store) = Identify<TEntity>(context);
        return Quote(
            entityType.FindProperty(property)?.GetColumnName(store)
            ?? throw new InvalidOperationException($"{typeof(TEntity).Name}.{property} is not mapped to a column."));
    }

    /// <summary>Double-quotes an identifier for Postgres, and doubles the braces so <c>FromSqlRaw</c>'s format pass leaves the name alone.</summary>
    /// <param name="identifier">The unquoted name.</param>
    public static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"").Replace("{", "{{").Replace("}", "}}") + "\"";

    private static (IEntityType EntityType, string Table, StoreObjectIdentifier Store) Identify<TEntity>(DbContext context)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(context);
        var entityType = context.Model.FindEntityType(typeof(TEntity))
            ?? throw new InvalidOperationException($"The context does not map {typeof(TEntity).Name}; call its Apply…Model() in OnModelCreating.");
        var table = entityType.GetTableName() ?? throw new InvalidOperationException($"{typeof(TEntity).Name} is not mapped to a table.");
        return (entityType, table, StoreObjectIdentifier.Table(table, entityType.GetSchema()));
    }
}
