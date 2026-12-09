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
/// Covers <c>AddModuleOptions&lt;TOptions, TSettings&gt;</c>: the settings bind raw, the module's code build creates the options
/// from them and has the final word, the host's configure runs after the build, and a reload runs the whole order again.
/// </summary>
public sealed class ModuleSettingsOptionsTests
{
    [Fact]
    public void Settings_ShouldBindRaw_WithAnUnsetMemberNull()
    {
        using var provider = Provider(new() { ["Gadget:Label"] = "from-config" });

        var settings = provider.GetRequiredService<GadgetSettings>();

        settings.Label.Should().Be("from-config");
        settings.Retries.Should().BeNull("a member the section leaves out stays unset, never defaulted");
        settings.Verbose.Should().BeNull();
        settings.Tags.Should().BeNull();
        provider.GetRequiredService<IOptionsMonitor<GadgetSettings>>().CurrentValue.Label.Should().Be("from-config");
    }

    [Fact]
    public void Build_ShouldReceiveTheRawSettings_AnUnsetMemberNull()
    {
        GadgetSettings? seen = null;
        using var provider = Provider(
            new() { ["Gadget:Label"] = "from-config", ["Gadget:Retries"] = "9", ["Gadget:Tags:0"] = "a" },
            build: settings =>
            {
                seen = settings;
                return GadgetBuild.From(settings);
            });

        _ = provider.GetRequiredService<GadgetOptions>();

        seen.Should().NotBeNull();
        seen!.Label.Should().Be("from-config");
        seen.Retries.Should().Be(9);
        seen.Tags.Should().Equal("a");
        seen.Verbose.Should().BeNull("the build sees what the section gave, never a default");
        seen.Should().BeSameAs(provider.GetRequiredService<IOptionsMonitor<GadgetSettings>>().CurrentValue);
    }

    [Fact]
    public void Build_ShouldOverrideTheConfiguredValue_WhereItSetsOne()
    {
        using var provider = Provider(
            new() { ["Gadget:Label"] = "from-config", ["Gadget:Retries"] = "9" },
            build: settings => GadgetBuild.From(settings, label: "from-code", retries: Math.Min(settings.Retries ?? 0, 5)));

        var options = provider.GetRequiredService<GadgetOptions>();

        options.Label.Should().Be("from-code", "a value the code sets is an override, not a default");
        options.Retries.Should().Be(5);
        provider.GetRequiredService<GadgetSettings>().Label.Should().Be("from-config", "the settings keep what the section gave");
    }

    [Fact]
    public void Build_ShouldYieldToConfig_WhereItWritesAFallbackWithTheCoalesce()
    {
        using var configured = Provider(new() { ["Gadget:Retries"] = "7" }, build: GadgetBuild.From);
        using var unset = Provider([], build: GadgetBuild.From);

        configured.GetRequiredService<GadgetOptions>().Retries.Should().Be(7, "settings.Retries ?? Fallback yields to config");
        unset.GetRequiredService<GadgetOptions>().Retries.Should().Be(GadgetBuild.FallbackRetries, "unset falls to the fallback");
    }

    [Fact]
    public void Configure_ShouldRunAfterTheBuild_AndWin()
    {
        var services = new ServiceCollection().AddSingleton<IConfiguration>(Configuration(new() { ["Gadget:Label"] = "from-config" }));
        services.AddModuleOptions<GadgetOptions, GadgetSettings>(
            "Gadget",
            settings => GadgetBuild.From(settings, label: "from-build"),
            configure: options => options.Label += "+host");
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<GadgetOptions>().Label.Should().Be("from-build+host", "the host's code runs after the module's build");
    }

    [Fact]
    public void RequiredMembers_ShouldBeBuiltThroughTheInitialiser_WithNoActivator()
    {
        var services = new ServiceCollection().AddSingleton<IConfiguration>(Configuration(new() { ["Sealed:Name"] = "from-config" }));
        services.AddModuleOptions<SealedOptions, SealedSettings>(
            "Sealed", settings => new SealedOptions("built") { Name = settings.Name ?? "fallback" });
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<SealedOptions>();

        options.Name.Should().Be("from-config");
        options.Origin.Should().Be("built", "the type has no parameterless constructor, so only the build could create it");
    }

    [Fact]
    public void WithoutAConfiguration_ShouldGiveEmptySettings_AndTheBuildsFallbacks()
    {
        var services = new ServiceCollection();
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", GadgetBuild.From);
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<GadgetSettings>().Label.Should().BeNull();
        provider.GetRequiredService<GadgetOptions>().Label.Should().Be(GadgetBuild.FallbackLabel);
    }

    [Fact]
    public void Reload_ShouldRebuildThroughBuildAndConfigure_ReadThroughTheMonitor()
    {
        var root = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Gadget:Label"] = "first", ["Gadget:Retries"] = "2" })
            .Build();
        var services = new ServiceCollection().AddSingleton<IConfiguration>(root);
        services.AddModuleOptions<GadgetOptions, GadgetSettings>(
            "Gadget",
            settings => GadgetBuild.From(settings, doubled: (settings.Retries ?? 0) * 2),
            configure: options => options.Label += "!");
        using var provider = services.BuildServiceProvider();
        var monitor = provider.GetRequiredService<IOptionsMonitor<GadgetOptions>>();
        var settingsMonitor = provider.GetRequiredService<IOptionsMonitor<GadgetSettings>>();
        monitor.CurrentValue.Doubled.Should().Be(4);
        monitor.CurrentValue.Label.Should().Be("first!");

        root["Gadget:Label"] = "second";
        root["Gadget:Retries"] = "5";
        root.Reload();

        settingsMonitor.CurrentValue.Label.Should().Be("second");
        monitor.CurrentValue.Label.Should().Be("second!", "the build and then the configure run again on the reload");
        monitor.CurrentValue.Retries.Should().Be(5);
        monitor.CurrentValue.Doubled.Should().Be(10);
    }

    [Fact]
    public void TwoCalls_ShouldRunTheSecondConfigureAfterTheFirst_AndRegisterTheRulesOnce()
    {
        var services = new ServiceCollection().AddSingleton<IConfiguration>(Configuration(new() { ["Gadget:Retries"] = "1" }));
        Func<GadgetSettings, GadgetOptions> build = GadgetBuild.From;
        services.AddModuleOptions("Gadget", build, configure: options => options.Label = "first");
        services.AddModuleOptions("Gadget", build, configure: options => options.Label += "+second");
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<GadgetOptions>();

        options.Label.Should().Be("first+second");
        options.Retries.Should().Be(1);
        services.Count(descriptor => descriptor.ServiceType == typeof(IOptionsChangeTokenSource<GadgetOptions>)).Should().Be(1);
        services.Count(descriptor => descriptor.ServiceType == typeof(IOptionsChangeTokenSource<GadgetSettings>)).Should().Be(1);
        services.Count(descriptor => descriptor.ServiceType == typeof(IOptionsFactory<GadgetOptions>)).Should().Be(1);
    }

    [Fact]
    public void TwoCalls_ShouldUseTheFirstBuild_AndThrowForADifferentOne()
    {
        var services = new ServiceCollection();
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", settings => GadgetBuild.From(settings, label: "first"));

        var second = () => services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", settings => GadgetBuild.From(settings, label: "second"));

        second.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain(nameof(GadgetOptions));
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<GadgetOptions>().Label.Should().Be("first", "the first call's build is the one used");
    }

    [Fact]
    public void MixingWithTheOneTypeRecipe_ShouldThrow_NamingTheOptionsAndBothRecipes()
    {
        var services = new ServiceCollection();
        services.AddModuleOptions<GadgetOptions>("Gadget", configure: null);

        var mix = () => services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", GadgetBuild.From);

        var message = mix.Should().Throw<InvalidOperationException>().Which.Message;
        message.Should().Contain(nameof(GadgetOptions))
            .And.Contain("AddModuleOptions<GadgetOptions>")
            .And.Contain("AddModuleOptions<GadgetOptions, TSettings>");
    }

    [Fact]
    public void MixingWithTheSettingsRecipeFirst_ShouldThrow_NamingTheOptionsAndBothRecipes()
    {
        var services = new ServiceCollection();
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", GadgetBuild.From);

        var mix = () => services.AddModuleOptions<GadgetOptions>("Gadget", configure: null);

        var message = mix.Should().Throw<InvalidOperationException>().Which.Message;
        message.Should().Contain(nameof(GadgetOptions))
            .And.Contain("AddModuleOptions<GadgetOptions>")
            .And.Contain("AddModuleOptions<GadgetOptions, TSettings>");
    }

    [Fact]
    public void Validate_ShouldRunTheCallersRules_OnTheBuiltOptions()
    {
        var services = new ServiceCollection().AddSingleton<IConfiguration>(Configuration(new() { ["Gadget:Retries"] = "-1" }));
        services.AddModuleOptions<GadgetOptions, GadgetSettings>(
            "Gadget", GadgetBuild.From, validate: rules => rules.Validate(gadget => gadget.Retries >= 0, "Retries is negative."));
        using var provider = services.BuildServiceProvider();

        var read = () => provider.GetRequiredService<GadgetOptions>();

        read.Should().Throw<OptionsValidationException>().WithMessage("*Retries is negative.*");
    }

    [Fact]
    public void DataAnnotations_ShouldRunOnTheBuiltOptions_WhereOnlyTheBuildBreaksTheRule()
    {
        var services = new ServiceCollection();
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", settings => GadgetBuild.From(settings, limit: 500));
        using var provider = services.BuildServiceProvider();

        var read = () => provider.GetRequiredService<GadgetOptions>();

        read.Should().Throw<OptionsValidationException>().WithMessage("*Limit*");
    }

    [Fact]
    public async Task SettingsRecord_ShouldBeRecorded_SoConfigCheckWalksTheSectionAgainstTheRawSettings()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Gadget:Label"] = "x",
            ["Gadget:Retries"] = "2",
            ["Gadget:Doubled"] = "4",
        };
        var services = new ServiceCollection().AddSingleton<IConfiguration>(Configuration(settings));
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", GadgetBuild.From).AddSettingsRoot("Gadget");
        await using var provider = services.BuildServiceProvider();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await ConfigCheckCommand.RunAsync(provider, "gadget", ["config", "check"], output, error);

        exit.Should().Be(1, error.ToString());
        ConfigCheckResult.FromOutput(output.ToString())!.Unknown.Should().Equal("Gadget:Doubled");
    }

    private static ServiceProvider Provider(Dictionary<string, string?> values, Func<GadgetSettings, GadgetOptions>? build = null)
    {
        var services = new ServiceCollection().AddSingleton<IConfiguration>(Configuration(values));
        services.AddModuleOptions<GadgetOptions, GadgetSettings>("Gadget", build ?? GadgetBuild.From);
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

/// <summary>A module's options: every member required with no initialiser, so a build that misses one fails to compile.</summary>
public sealed class GadgetOptions
{
    /// <summary>Gets or sets the gadget's label.</summary>
    public required string Label { get; set; }

    /// <summary>Gets or sets how many times the gadget retries.</summary>
    public required int Retries { get; set; }

    /// <summary>Gets or sets whether the gadget logs verbosely.</summary>
    public required bool Verbose { get; set; }

    /// <summary>Gets or sets the gadget's tags.</summary>
    public required List<string> Tags { get; set; }

    /// <summary>Gets or sets the most work the gadget takes; no settings member sets it.</summary>
    [Range(1, 100)]
    public required int Limit { get; set; }

    /// <summary>Gets or sets a value the module's code derives from the settings.</summary>
    public required int Doubled { get; set; }
}

/// <summary>The gadget module's code build and the fallbacks it keeps beside it.</summary>
public static class GadgetBuild
{
    /// <summary>The label used when the section sets none.</summary>
    public const string FallbackLabel = "plain";

    /// <summary>The retry count used when the section sets none.</summary>
    public const int FallbackRetries = 3;

    /// <summary>Builds the options from the raw settings; a fallback is written as <c>settings.X ?? Fallback</c> so config wins.</summary>
    /// <param name="settings">The raw settings.</param>
    public static GadgetOptions From(GadgetSettings settings) => From(settings, label: null);

    /// <summary>Builds the options, with the named values set by code as overrides of the settings.</summary>
    /// <param name="settings">The raw settings.</param>
    /// <param name="label">A label the code sets, overriding the configured one; null takes the settings.</param>
    /// <param name="retries">A retry count the code sets, overriding the configured one; null takes the settings.</param>
    /// <param name="limit">A limit the code sets.</param>
    /// <param name="doubled">A derived value the code sets.</param>
    public static GadgetOptions From(GadgetSettings settings, string? label = null, int? retries = null, int? limit = null, int? doubled = null) => new()
    {
        Label = label ?? settings.Label ?? FallbackLabel,
        Retries = retries ?? settings.Retries ?? FallbackRetries,
        Verbose = settings.Verbose ?? true,
        Tags = settings.Tags ?? ["default"],
        Limit = limit ?? 10,
        Doubled = doubled ?? 0,
    };
}

/// <summary>Settings for an options record the build alone can create.</summary>
public sealed class SealedSettings
{
    /// <summary>Gets the name.</summary>
    public string? Name { get; init; }
}

/// <summary>Options with no parameterless constructor and a <c>required</c> member: only a build can create it.</summary>
/// <param name="origin">Where the record was created.</param>
public sealed class SealedOptions(string origin)
{
    /// <summary>Gets the name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets where the record was created.</summary>
    public string Origin { get; } = origin;
}
