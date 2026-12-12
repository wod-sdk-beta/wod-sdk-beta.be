using System.Text.RegularExpressions;

namespace WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;

/// <summary>Picks, among the database's invalid indexes, the ones a no-transaction script is responsible for.</summary>
/// <remarks>Matches identifiers in the script text, so another set's concurrent build, which is invalid while it runs, is never touched.</remarks>
internal static class MigrationInvalidIndexes
{
    /// <summary>Lists the invalid indexes whose name the script mentions.</summary>
    /// <param name="indexes">Every invalid index in the database.</param>
    /// <param name="script">The migration script.</param>
    public static IReadOnlyList<MigrationInvalidIndex> Named(IEnumerable<MigrationInvalidIndex> indexes, string script) =>
        indexes.Where(index => Mentions(script, index.Name)).ToList();

    /// <summary>Lists the invalid indexes a failed attempt left: the named ones, and any new one on a table the script mentions.</summary>
    /// <param name="now">Every invalid index after the attempt.</param>
    /// <param name="before">Every invalid index before the attempt.</param>
    /// <param name="script">The migration script.</param>
    public static IReadOnlyList<MigrationInvalidIndex> LeftBy(
        IEnumerable<MigrationInvalidIndex> now, IReadOnlyCollection<MigrationInvalidIndex> before, string script) =>
        now.Where(index => Mentions(script, index.Name) || (!before.Contains(index) && Mentions(script, index.Table))).ToList();

    private static bool Mentions(string script, string identifier) =>
        Regex.IsMatch(script, $@"(?<![\w$]){Regex.Escape(identifier)}(?![\w$])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
