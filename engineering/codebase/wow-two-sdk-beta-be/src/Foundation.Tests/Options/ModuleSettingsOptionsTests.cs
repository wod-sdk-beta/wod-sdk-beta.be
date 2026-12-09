using System.ComponentModel.DataAnnotations;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WoW.Two.Sdk.Beta.Be.Foundation.Configuration.ConfigCheck;
using WoW.Two.Sdk.Beta.Be.Foundation.Options;
using Xunit;

namespace WoW.Two.Sdk.Beta.Be.Foundation.Tests.Options;

/// <summary>
/// Covers <c>AddModuleOptions&lt;TOptions, TSettings&gt;</c>: the settings bind raw, set members overlay the options, the code
/// build has the final word, the initialisers are the defaults, and a reload runs the whole order again.
/// </summary>
public sealed class ModuleSettingsOptionsTests
{
    [Fact]
    public void Settings_ShouldBindRaw_WithAnUnsetMemberNull()
    {
        using var provider = Provider(new() { ["Gadget:Label"] = "from-config" }, build: null);

        var settings = provider.GetRequiredService<GadgetSettings>();

        settings.Label.Should().Be("from-config");
        settings.Retries.Should().BeNull("a member the section leaves out stays unset, never defaulted");
        settings.Verbose.Should().BeNull();
        settings.Tags.Should().BeNull();
        provider.GetRequiredService<IOptionsMonitor<GadgetSettings>>().CurrentValue.Label.Should().Be("from-config");
    }

    [Fact]
    public void Overlay_ShouldCopyTheSetMembersOnly_AssigningCollectionsWhole()
    {
        using var provider = Provider(
            new()
            {
                ["Gadget:Label"] = "from-config",
                ["Gadget:Retries"] = "7",
                ["Gadget:Verbose"] = "false",
                ["Gadget:Tags:0"] = "a",
                ["Gadget:Tags:1"] = "b",
            },
            build: null);

        var options = provider.GetRequiredService<GadgetOptions>();

        options.Label.Should().Be("from-config");
        options.Retries.Should().Be(7, "a nullable settings member is unwrapped");
        options.Verbose.Should().BeFalse("a set false beats the default true");
        options.Tags.Should().Equal("a", "b");
        options.Limit.Should().Be(10, "no settings member exists for it");
    }

    [Fact]
    public void Build_ShouldSeeTheRawSettings_AndWinOverThem()
    {
        int? sawRetries = -1;
        string? sawLabel = null;
        using var provider = Provider(
            new() { ["Gadget:Label"] = "from-config", ["Gadget:Retries"] = "9" },
            (options, settings) =>
            {
                sawRetries = settings.Retries;
                sawLabel = settings.Label;
                options.Label = settings.Label!.ToUpperInvariant();
                options.Retries = Math.Min(settings.Retries ?? 0, 5);
                options.Doubled = (settings.Retries ?? 0) * 2;
            });

        var options = provider.GetRequiredService<GadgetOptions>();

        sawLabel.Should().Be("from-config");
        sawRetries.Should().Be(9);
        options.Label.Should().Be("FROM-CONFIG", "the build runs after the overlay");
        options.Retries.Should().Be(5);
        options.Doubled.Should().Be(18);
    }

    [Fact]
    public void Build_ShouldSeeAnUnsetMemberAsNull_NotAsTheOptionsDefault()
    {
        int? sawRetries = -1;
        using var provider = Provider([], (_, settings) => sawRetries = settings.Retries);

        _ = provider.GetRequiredService<GadgetOptions>();

        sawRetries.Should().BeNull("the options default is 3, the raw settings hold nothing");
    }

    [Fact]
    public void Defaults_ShouldSurvive_WhereNothingSetAMember()
    {
        using var provider = Provider([], build: null);

        var options = provider.GetRequiredService<GadgetOptions>();

        options.Label.Should().Be("plain");
        options.Retries.Should().Be(3);
        options.Limit.Should().Be(10);
        options.Verbose.Should().BeTrue();
        options.Tags.Should().Equal("default");
        options.Doubled.Should().Be(0);
    }

    [Fact]
    public void WithoutAConfiguration_ShouldGiveEmptySettings_AndDefaultOptions()
    {
        var services = new ServiceCollection();
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", (options, settings) => options.Doubled = settings.Retries ?? -1);
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<GadgetSettings>().Label.Should().BeNull();
        var options = provider.GetRequiredService<GadgetOptions>();
        options.Label.Should().Be("plain");
        options.Doubled.Should().Be(-1);
    }

    [Fact]
    public void UnmatchedSettingsMembers_ShouldThrowAtRegistration_NamingEveryOne()
    {
        var services = new ServiceCollection();

        var register = () => services.AddModuleOptions<MismatchedOptions, MismatchedSettings>("Mismatch", build: null);

        var message = register.Should().Throw<InvalidOperationException>().Which.Message;
        message.Should().Contain("Orphan", "no options member has the name")
            .And.Contain("Locked", "the options member has no setter")
            .And.Contain("Typed", "the options member takes another type")
            .And.NotContain("Label", "a matched member is not reported");
    }

    [Fact]
    public void Reload_ShouldRebuildTheOptions_ReadThroughTheMonitor()
    {
        var root = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Gadget:Label"] = "first", ["Gadget:Retries"] = "2" })
            .Build();
        var services = new ServiceCollection().AddSingleton<IConfiguration>(root);
        services.AddModuleOptions<GadgetOptions, GadgetSettings>(
            "Gadget", (options, settings) => options.Doubled = (settings.Retries ?? 0) * 2);
        using var provider = services.BuildServiceProvider();
        var monitor = provider.GetRequiredService<IOptionsMonitor<GadgetOptions>>();
        var settingsMonitor = provider.GetRequiredService<IOptionsMonitor<GadgetSettings>>();
        monitor.CurrentValue.Doubled.Should().Be(4);

        root["Gadget:Label"] = "second";
        root["Gadget:Retries"] = "5";
        root.Reload();

        monitor.CurrentValue.Label.Should().Be("second");
        monitor.CurrentValue.Retries.Should().Be(5);
        monitor.CurrentValue.Doubled.Should().Be(10, "the code build runs again on the reload");
        monitor.CurrentValue.Limit.Should().Be(10, "an initialiser default survives the rebuild");
        settingsMonitor.CurrentValue.Label.Should().Be("second");
    }

    [Fact]
    public void TwoCalls_ShouldRunBothBuildsInCallOrder_AndRegisterTheRulesOnce()
    {
        var order = new List<string>();
        var services = new ServiceCollection().AddSingleton<IConfiguration>(Configuration(new() { ["Gadget:Retries"] = "1" }));
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", (options, _) =>
        {
            order.Add("first");
            options.Doubled = 1;
        });
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", (options, settings) =>
        {
            order.Add("second");
            options.Doubled += 10 + (settings.Retries ?? 0);
        });
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<GadgetOptions>();

        order.Should().Equal("first", "second");
        options.Doubled.Should().Be(12);
        options.Retries.Should().Be(1, "the first call's overlay ran once");
        services.Count(descriptor => descriptor.ServiceType == typeof(IOptionsChangeTokenSource<GadgetOptions>)).Should().Be(1);
        services.Count(descriptor => descriptor.ServiceType == typeof(IOptionsChangeTokenSource<GadgetSettings>)).Should().Be(1);
    }

    [Fact]
    public void Validate_ShouldRunTheCallersRules_OnTheBuiltOptions()
    {
        var services = new ServiceCollection().AddSingleton<IConfiguration>(Configuration(new() { ["Gadget:Retries"] = "-1" }));
        services.AddModuleOptions<GadgetOptions, GadgetSettings>(
            "Gadget", build: null, validate: rules => rules.Validate(gadget => gadget.Retries >= 0, "Retries is negative."));
        using var provider = services.BuildServiceProvider();

        var read = () => provider.GetRequiredService<GadgetOptions>();

        read.Should().Throw<OptionsValidationException>().WithMessage("*Retries is negative.*");
    }

    [Fact]
    public void DataAnnotations_ShouldRunOnTheBuiltOptions_WhereOnlyTheBuildBreaksTheRule()
    {
        var services = new ServiceCollection();
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", (options, _) => options.Limit = 500);
        using var provider = services.BuildServiceProvider();

        var read = () => provider.GetRequiredService<GadgetOptions>();

        read.Should().Throw<OptionsValidationException>().WithMessage("*Limit*");
    }

    [Fact]
    public async Task ConfigCheck_ShouldWalkTheSectionAgainstTheRawSettings()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Gadget:Label"] = "x",
            ["Gadget:Retries"] = "2",
            ["Gadget:Doubled"] = "4",
        };
        var services = new ServiceCollection().AddSingleton<IConfiguration>(Configuration(settings));
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", build: null).AddSettingsRoot("Gadget");
        await using var provider = services.BuildServiceProvider();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await ConfigCheckCommand.RunAsync(provider, "gadget", ["config", "check"], output, error);

        exit.Should().Be(1, error.ToString());
        ConfigCheckResult.FromOutput(output.ToString())!.Unknown.Should().Equal("Gadget:Doubled");
    }

    private static ServiceProvider Provider(Dictionary<string, string?> values, Action<GadgetOptions, GadgetSettings>? build)
    {
        var services = new ServiceCollection().AddSingleton<IConfiguration>(Configuration(values));
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", build);
        return services.BuildServiceProvider();
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}

/// <summary>A module's settings, as the section gives them: every member omittable and unset by default.</summary>
public sealed class GadgetSettings
{
    /// <summary>Gets the gadget's label.</summary>
    public string? Label { get; init; }

    /// <summary>Gets how many times the gadget retries.</summary>
    public int? Retries { get; init; }

    /// <summary>Gets whether the gadget logs verbosely.</summary>
    public bool? Verbose { get; init; }

    /// <summary>Gets the gadget's tags.</summary>
    public List<string>? Tags { get; init; }
}

/// <summary>A module's options, built from <see cref="GadgetSettings"/> and code.</summary>
public sealed class GadgetOptions
{
    /// <summary>Gets or sets the gadget's label.</summary>
    public string Label { get; set; } = "plain";

    /// <summary>Gets or sets how many times the gadget retries.</summary>
    public int Retries { get; set; } = 3;

    /// <summary>Gets or sets whether the gadget logs verbosely.</summary>
    public bool Verbose { get; set; } = true;

    /// <summary>Gets or sets the gadget's tags.</summary>
    public List<string> Tags { get; set; } = ["default"];

    /// <summary>Gets or sets the most work the gadget takes; no settings member sets it.</summary>
    [Range(1, 100)]
    public int Limit { get; set; } = 10;

    /// <summary>Gets or sets a value the module's code derives from the settings.</summary>
    public int Doubled { get; set; }
}

/// <summary>Settings with members the options cannot take.</summary>
public sealed class MismatchedSettings
{
    /// <summary>Gets the label, which the options take.</summary>
    public string? Label { get; init; }

    /// <summary>Gets a member no options member is named after.</summary>
    public int? Orphan { get; init; }

    /// <summary>Gets a member whose options partner has no setter.</summary>
    public string? Locked { get; init; }

    /// <summary>Gets a member whose options partner takes another type.</summary>
    public string? Typed { get; init; }
}

/// <summary>Options that take only <see cref="MismatchedSettings.Label"/> from <see cref="MismatchedSettings"/>.</summary>
public sealed class MismatchedOptions
{
    /// <summary>Gets or sets the label.</summary>
    public string Label { get; set; } = "";

    /// <summary>Gets the locked value, with no setter.</summary>
    public string Locked { get; } = "";

    /// <summary>Gets or sets the typed value as a number.</summary>
    public int Typed { get; set; }
}
