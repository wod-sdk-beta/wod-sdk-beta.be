using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Data.Migrations.Cli;
using WoD.Sdk.Beta.Be.Foundation.Results;

namespace WoD.Sdk.Beta.Be.Migrations.Tests.Tests;

/// <summary>The migrate tool reaches a database only when told which one; the localhost default needs an explicit local run.</summary>
public sealed class CliConnectionTests
{
    [Fact]
    public void ResolveConnection_ShouldFail_WhenNothingIsGivenOutsideALocalRun()
    {
        var result = CliRunnerService.ResolveConnection(null, local: false, Environment());

        result.IsFailure(out var error, out _).Should().BeTrue();
        error!.Message.Should().Contain("WOD_MIGRATE_DB_CONNECTION").And.Contain("--local").And.Contain("argv");
    }

    [Fact]
    public void ResolveConnection_ShouldUseTheLocalDefault_WhenLocalIsSet()
    {
        CliRunnerService.ResolveConnection(null, local: true, Environment()).ValueOrThrow()
            .Should().Contain("Host=localhost").And.Contain("Username=postgres");
        CliRunnerService.ResolveConnection(null, local: false, Environment(("WOD_MIGRATE_LOCAL", "1"))).ValueOrThrow()
            .Should().Contain("Host=localhost");

        // The flag, then the variable, stay ahead of the default.
        CliRunnerService.ResolveConnection("Host=flag", local: true, Environment(("WOD_MIGRATE_DB_CONNECTION", "Host=env"))).ValueOrThrow()
            .Should().Be("Host=flag");
        CliRunnerService.ResolveConnection(null, local: true, Environment(("WOD_MIGRATE_DB_CONNECTION", "Host=env"))).ValueOrThrow()
            .Should().Be("Host=env");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("yes")]
    [InlineData("true")]
    [InlineData("")]
    public void ResolveConnection_ShouldRefuse_WhenLocalEnvIsNotOne(string local)
    {
        // Only WOD_MIGRATE_LOCAL=1 turns a local run on; a set variable that says otherwise does not.
        var result = CliRunnerService.ResolveConnection(null, local: false, Environment(("WOD_MIGRATE_LOCAL", local)));

        result.IsFailure(out var error, out _).Should().BeTrue();
        error!.Message.Should().Contain("WOD_MIGRATE_DB_CONNECTION");
    }

    /// <summary>Builds an environment lookup over fixed pairs.</summary>
    /// <param name="values">The variables that are set.</param>
    private static Func<string, string?> Environment(params (string Key, string Value)[] values) =>
        key => values.Where(pair => pair.Key == key).Select(pair => pair.Value).FirstOrDefault();
}
