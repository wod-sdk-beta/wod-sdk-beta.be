using AwesomeAssertions;
using NetArchTest.Rules;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;

namespace WoD.Sdk.Beta.Be.Architecture.Tests.Dependencies;

/// <summary>
/// Web-freedom guard: the bespoke migrator engine must stay runnable from any host (web startup, the web-free
/// <c>wod-migrate</c> CLI, a dev hosted service, tests), so its types may not depend on web / host / CLI
/// frameworks — even though the mono-lib assembly references ASP.NET for its other concerns.
/// </summary>
public sealed class EngineWebFreedomTests
{
    [Fact]
    public void BespokeEngine_ShouldNotDependOnWebHostOrCliFramework()
    {
        var result = Types.InAssembly(typeof(MigrationRunnerService).Assembly)
            .That().ResideInNamespace("WoD.Sdk.Beta.Be.Data.Migrations.Bespoke")
            .ShouldNot().HaveDependencyOnAny(
                "Microsoft.AspNetCore",
                "MediatR",
                "Microsoft.Extensions.Hosting",
                "System.CommandLine")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "the migrator engine must stay host-agnostic; offending types: "
            + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void VerbTree_ShouldNotDependOnWebHostEfOrDbUp()
    {
        // wod-migrate compiles the same tree, so it may use System.CommandLine and nothing a console tool lacks.
        var result = Types.InAssembly(typeof(MigrationRunnerService).Assembly)
            .That().ResideInNamespace("WoD.Sdk.Beta.Be.Data.Migrations.Commands")
            .ShouldNot().HaveDependencyOnAny(
                "Microsoft.AspNetCore",
                "Microsoft.Extensions.Hosting",
                "Microsoft.EntityFrameworkCore",
                "DbUp")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "the verb tree must stay web-free; offending types: " + string.Join(", ", result.FailingTypeNames ?? []));
    }
}
