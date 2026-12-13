using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Migrations.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.Migrations;

namespace WoD.Sdk.Beta.Be.Migrations.Tests.Tests;

/// <summary>A stamp or version longer than its history column is refused before any script runs or row is written, so no script is applied yet unrecorded.</summary>
[Collection(PostgresMigrationCollection.Name)]
public sealed class MigrationAppliedStampTests(MigratorPostgresFixture fixture) : EngineTestBase(fixture)
{
    // A bare script commits on its own, so a record that fails afterwards leaves the table behind: the very harm to prevent.
    private const string BareItems = "-- @no-transaction\ncreate table items(id integer primary key);";

    [Fact]
    public async Task Apply_ShouldRefuseAnAppliedByOver60Chars_BeforeAnyScriptRuns()
    {
        Workspace.Write("001-items", BareItems, "drop table items;");
        await using var host = CreateDefaultHost();

        var result = await host.Services.GetRequiredService<IMigrationRunnerService>().ApplyAsync(new string('a', 61));

        result.IsFailure(out var error, out _).Should().BeTrue();
        error!.Type.Should().Be(AppErrorType.Validation);
        (await TableExistsAsync("public", "items")).Should().BeFalse();
    }

    [Fact]
    public async Task Apply_ShouldRefuseAVersionOver20Chars_BeforeAnyScriptRuns()
    {
        Workspace.Write("001-items", BareItems, "drop table items;");
        await using var host = CreateDefaultHost(configure: options => options.Version = new string('v', 21));

        var result = await host.Services.GetRequiredService<IMigrationRunnerService>().ApplyAsync("test");

        result.IsFailure(out var error, out _).Should().BeTrue();
        error!.Type.Should().Be(AppErrorType.Validation);
        (await TableExistsAsync("public", "items")).Should().BeFalse();
    }

    [Fact]
    public async Task Baseline_ShouldRefuseAVersionOver20Chars()
    {
        Workspace.Write("001-items", BareItems, "drop table items;");
        await using var host = CreateDefaultHost(configure: options => options.Version = new string('v', 21));

        var result = await host.Services.GetRequiredService<IMigrationRunnerService>().BaselineToAsync();

        result.IsFailure(out var error, out _).Should().BeTrue();
        error!.Type.Should().Be(AppErrorType.Validation);
        (await TableExistsAsync("public", "migration_history")).Should().BeFalse();
    }
}
