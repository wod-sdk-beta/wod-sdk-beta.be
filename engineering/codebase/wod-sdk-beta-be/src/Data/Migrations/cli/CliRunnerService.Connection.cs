using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Foundation.Results;

namespace WoD.Sdk.Beta.Be.Data.Migrations.Cli;

/// <summary>Resolves the tool's connection; kept apart so the rule is testable without the tool's own dependencies.</summary>
internal sealed partial class CliRunnerService
{
    /// <summary>Holds the variable that names the connection string, the preferred way to pass it: <c>--connection</c> puts the password on argv.</summary>
    private const string ConnectionVariable = "WOD_MIGRATE_DB_CONNECTION";

    /// <summary>Holds the variable that turns on a local run the way <c>--local</c> does when set to <c>1</c>.</summary>
    private const string LocalVariable = "WOD_MIGRATE_LOCAL";

    private const string LocalDefaultConnection =
        "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=postgres";

    /// <summary>Resolves the connection string from the flag, then the environment, then the localhost default of a local run.</summary>
    /// <param name="connectionFlag">The value of the global <c>--connection</c> option, or null when absent.</param>
    /// <param name="local">Whether <c>--local</c> was passed.</param>
    /// <param name="environment">Reads a process environment variable, or null when it is unset.</param>
    /// <returns>The connection string, or a <c>Validation</c> failure naming the variable when nothing is given outside a local run.</returns>
    internal static Result<string> ResolveConnection(string? connectionFlag, bool local, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var given = connectionFlag ?? environment(ConnectionVariable);
        if (!string.IsNullOrWhiteSpace(given))
            return Result<string>.Ok(given);

        return local || environment(LocalVariable) == "1"
            ? Result<string>.Ok(LocalDefaultConnection)
            : Result<string>.Fail(AppErrorFactory.Validation(
                $"No connection: set {ConnectionVariable} (preferred: --connection puts the password on argv, where ps shows it). " +
                $"A local development run takes the localhost postgres/postgres default with --local or {LocalVariable}=1."));
    }
}
