using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Data.Migrations.Cli;

namespace WoD.Sdk.Beta.Be.Migrations.Tests.Tests;

/// <summary>The tool's command builder and runner, driven in process with args and an environment function: the refusal and <c>--local</c> are wired end to end.</summary>
/// <remarks>In process, because the builder takes the writers and the environment; a real process adds nothing the seam does not reach (the process-level exits stay in <see cref="CliExitCodeTests"/>).</remarks>
public sealed class CliInProcessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wod-migration-cli-inproc", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Cli_ShouldExitOneWithTheVariableName_WhenNoConnectionIsGiven()
    {
        WriteSet();

        var (exit, output, error) = await RunAsync(Environment(), "sets", "--sql-dir", _root);

        exit.Should().Be(1, error);
        error.Should().Contain("WOD_MIGRATE_DB_CONNECTION").And.Contain("--local").And.Contain("argv");
        output.Should().StartWith("migrate-result ").And.Contain("refused");
    }

    [Fact]
    public async Task Cli_ShouldAcceptLocal_ForASetsRun()
    {
        WriteSet();

        var (exit, output, error) = await RunAsync(Environment(), "sets", "--json", "--sql-dir", _root, "--local");

        exit.Should().Be(0, error);
        output.Should().StartWith("{\"sets\":[{\"name\":\"default\"");
    }

    [Fact]
    public async Task Cli_ShouldAcceptLocalFromTheEnvironment_ForASetsRun()
    {
        WriteSet();

        var (exit, output, error) = await RunAsync(Environment(("WOD_MIGRATE_LOCAL", "1")), "sets", "--json", "--sql-dir", _root);

        exit.Should().Be(0, error);
        output.Should().StartWith("{\"sets\":[{\"name\":\"default\"");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    /// <summary>Builds the tool's command tree over in-memory writers and runs one parse of it.</summary>
    /// <param name="environment">The environment the tool reads.</param>
    /// <param name="args">The command-line arguments.</param>
    private static async Task<(int Exit, string Output, string Error)> RunAsync(Func<string, string?> environment, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var (root, tree) = new CliCommandBuilder(output, error, environment).Build();

        var exit = await tree.InvokeAsync(root.Parse(args), handleTermination: false, CancellationToken.None);

        return (exit, output.ToString(), error.ToString());
    }

    private void WriteSet()
    {
        Directory.CreateDirectory(Path.Combine(_root, "001-users"));
        File.WriteAllText(Path.Combine(_root, "001-users", "Apply.sql"), "create table users(id integer);");
        File.WriteAllText(Path.Combine(_root, "001-users", "Rollback.sql"), "drop table users;");
    }

    /// <summary>Builds an environment lookup over fixed pairs.</summary>
    /// <param name="values">The variables that are set.</param>
    private static Func<string, string?> Environment(params (string Key, string Value)[] values) =>
        key => values.Where(pair => pair.Key == key).Select(pair => pair.Value).FirstOrDefault();
}
