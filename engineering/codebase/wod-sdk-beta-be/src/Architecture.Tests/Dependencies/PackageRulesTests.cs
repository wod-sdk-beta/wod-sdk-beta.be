using System.Text.Json;
using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using Xunit;

namespace WoD.Sdk.Beta.Be.Architecture.Tests.Dependencies;

/// <summary>Package rules of the mono library: the third-party wrappers it dropped must not come back.</summary>
public sealed class PackageRulesTests
{
    private static readonly System.Reflection.Assembly Core = typeof(MigrationRunnerService).Assembly;

    private static readonly string[] DroppedPackagePrefixes = ["Refit", "Microsoft.AspNetCore.HeaderPropagation"];

    [Fact]
    public void MonoLibrary_ShouldNotReferenceRefitOrHeaderPropagation()
    {
        Core.GetName().Name.Should().Be("WoD.Sdk.Beta.Be", "the rule must read the mono library");

        // What the compiled code binds to: a wrapper over either package would show up here.
        var referenced = Core.GetReferencedAssemblies().Select(reference => reference.Name ?? string.Empty).ToList();
        referenced.Should().NotBeEmpty("the mono library references at least the runtime assembly");
        referenced.Where(IsDropped).Should().BeEmpty("no wrapper over Refit or header propagation remains in the library");

        // What the package graph hands consumers, whether or not the code binds to it.
        var depsFile = Path.Combine(AppContext.BaseDirectory, "WoD.Sdk.Beta.Be.deps.json");
        File.Exists(depsFile).Should().BeTrue("the project reference copies the library's dependency manifest next to the tests");
        using var deps = JsonDocument.Parse(File.ReadAllText(depsFile));
        var libraries = deps.RootElement.GetProperty("libraries").EnumerateObject()
            .Select(library => library.Name.Split('/')[0])
            .ToList();
        libraries.Should().Contain("Microsoft.Extensions.Http.Resilience", "the resilience wrapper stays; this proves the manifest was read");
        libraries.Where(IsDropped).Should().BeEmpty("the package graph carries neither Refit nor header propagation");
    }

    [Fact]
    public void PackageRules_ShouldHaveDroppedPackagePrefixes()
    {
        // The rule above passes vacuously when the prefix list is empty; prove it can fail.
        DroppedPackagePrefixes.Should().BeEquivalentTo(["Refit", "Microsoft.AspNetCore.HeaderPropagation"]);

        IsDropped("Refit").Should().BeTrue();
        IsDropped("Refit.HttpClientFactory").Should().BeTrue();
        IsDropped("Microsoft.AspNetCore.HeaderPropagation").Should().BeTrue();
        IsDropped("Microsoft.Extensions.Http.Resilience").Should().BeFalse("the resilience wrapper stays");
    }

    private static bool IsDropped(string name) =>
        DroppedPackagePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal));
}
