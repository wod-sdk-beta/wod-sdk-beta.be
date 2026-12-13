using System.CommandLine;
using WoD.Sdk.Beta.Be.Data.Migrations.Commands;
using WoD.Sdk.Beta.Be.Foundation.Results;

namespace WoD.Sdk.Beta.Be.Data.Migrations.Cli;

/// <summary>Runs the shared migrate tree over a provider the tool builds per invocation from its global options and manifest.</summary>
/// <param name="runner">Resolves the connection and the sets, and builds the provider.</param>
/// <param name="read">Reads the global options of a parse, with the tree's <c>--set</c>.</param>
/// <param name="environment">Reads a process environment variable, or null when it is unset.</param>
internal sealed class CliMigrateCommandHost(CliRunnerService runner, Func<ParseResult, string?, CliTarget> read, Func<string, string?> environment) : IMigrateCommandHost
{
    /// <inheritdoc />
    public Task<Result<IMigrateCommandScope>> OpenAsync(MigrateInvocation invocation, CancellationToken ct)
    {
        var target = read(invocation.Parse, invocation.Set);
        if (runner.ResolveSets(target).IsFailure(out var error, out var sets))
            return Task.FromResult(Result<IMigrateCommandScope>.Fail(error));

        // A refusal here is exit 1 like every unresolved input; nothing connects before a connection is named.
        return Task.FromResult(CliRunnerService.ResolveConnection(target.Connection, target.Local, environment).IsFailure(out var refused, out var connection)
            ? Result<IMigrateCommandScope>.Fail(refused)
            : Result<IMigrateCommandScope>.Ok(CliRunnerService.Open(connection, sets)));
    }
}
