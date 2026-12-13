using AwesomeAssertions;
using NetArchTest.Rules;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoD.Sdk.Beta.Be.Foundation.Errors;

namespace WoD.Sdk.Beta.Be.Architecture.Tests.Dependencies;

/// <summary>
/// Layer rules of the mono library: which area may reach which. Every rule first asserts its subject namespace holds
/// types, so a renamed or emptied area fails loudly instead of passing over nothing.
/// </summary>
public sealed class LayerRulesTests
{
    private const string Root = "WoD.Sdk.Beta.Be";

    private static readonly System.Reflection.Assembly Core = typeof(MigrationRunnerService).Assembly;

    // The forbidden namespaces of each rule, shared with the guard test below so a rename of one cannot leave a rule green over nothing.
    private static readonly string[] IdempotencyForbidden = [$"{Root}.Mediator", $"{Root}.Web"];

    private static readonly string[] WebForbidden = [$"{Root}.Mediator.Idempotency"];

    private static readonly string[] FoundationForbidden =
    [
        $"{Root}.Web",
        $"{Root}.Data",
        $"{Root}.Mediator",
        $"{Root}.Http",
        $"{Root}.Messaging",
        $"{Root}.Idempotency",
    ];

    [Fact]
    public void LayerRules_ForbiddenNamespacesShouldHoldTypes()
    {
        // NetArchTest matches a namespace by prefix and passes when nothing matches, so a misspelled or renamed forbidden
        // namespace would leave its rule green over nothing. Every one named by a rule must hold types, whole segments only.
        var namespaces = Types.InAssembly(Core).GetTypes()
            .Select(type => type.Namespace)
            .Where(name => name is not null)
            .Distinct()
            .ToList();

        var empty = IdempotencyForbidden.Concat(WebForbidden).Concat(FoundationForbidden)
            .Distinct()
            .Where(forbidden => !namespaces.Any(name => name == forbidden || name!.StartsWith(forbidden + ".", StringComparison.Ordinal)))
            .ToList();

        empty.Should().BeEmpty("a layer rule that forbids a namespace holding no types checks nothing; fix the name in the rule");
    }

    [Fact]
    public void Idempotency_ShouldNotDependOnMediatorOrWeb()
    {
        // The stores are a port other areas share; the Sql adapter may use Data.Abstractions, never the request pipeline or the host.
        var subject = Types.InAssembly(Core).That().ResideInNamespace($"{Root}.Idempotency");
        subject.GetTypes().Should().NotBeEmpty("the Idempotency area must hold the stores, or this rule checks nothing");

        var result = subject.ShouldNot().HaveDependencyOnAny(IdempotencyForbidden).GetResult();

        result.IsSuccessful.Should().BeTrue(
            "the idempotency stores sit below Mediator and Web; offending types: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void Web_ShouldNotUseMediatorIdempotency()
    {
        // Web reaches the store through the Idempotency area; it may still use Mediator.Result (AppResult).
        var subject = Types.InAssembly(Core).That().ResideInNamespace($"{Root}.Web");
        subject.GetTypes().Should().NotBeEmpty("the Web area must hold types, or this rule checks nothing");

        var result = subject.ShouldNot().HaveDependencyOnAny(WebForbidden).GetResult();

        result.IsSuccessful.Should().BeTrue(
            "Web must not import the mediator's idempotency namespace; offending types: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void Foundation_ShouldNotDependOnDomainAreas()
    {
        var subject = Types.InAssembly(Core).That().ResideInNamespace($"{Root}.Foundation");
        subject.GetTypes().Should().NotBeEmpty("the Foundation area must hold types, or this rule checks nothing");

        var result = subject.ShouldNot().HaveDependencyOnAny(FoundationForbidden).GetResult();

        result.IsSuccessful.Should().BeTrue(
            "Foundation is a leaf: it imports no domain area; offending types: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void Kernel_ShouldReferenceOnlyTheBcl()
    {
        var kernel = typeof(AppErrorType).Assembly;
        kernel.GetName().Name.Should().Be($"{Root}.Abstractions", "the rule must read the kernel, not the forwarding core");

        var references = kernel.GetReferencedAssemblies().Select(reference => reference.Name ?? string.Empty).ToList();
        references.Should().NotBeEmpty("a kernel always references the runtime assembly");

        var outsiders = references.Where(name =>
            !name.StartsWith("System.", StringComparison.Ordinal)
            && name is not ("System" or "netstandard" or "mscorlib"));
        outsiders.Should().BeEmpty("the kernel is BCL-only: no package and no framework reference");
    }
}
