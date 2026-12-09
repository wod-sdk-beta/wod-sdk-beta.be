using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace WoW.Two.Sdk.Beta.Be.Foundation.Options;

/// <summary>Registers an options, settings or module-options record through one recipe: fill it, validate it, project it.</summary>
/// <remarks>
///   - validation runs at boot, so a bad value fails the host rather than the first request
///   - the record is projected, so a consumer takes <c>T</c> and never <c>IOptions&lt;T&gt;</c>
///   - the one-type recipes build through <c>Activator.CreateInstance</c>, so <c>required</c> enforces nothing there;
///     <c>AddModuleOptions&lt;TOptions, TSettings&gt;</c> builds through the module's code, so <c>TOptions</c> may declare <c>required</c> members
///   - every recipe records the record and its section, so <c>config check</c> runs the same validation and walks the
///     section's keys (<c>ConfigCheckCommand</c>)
/// </remarks>
public static class OptionsRegistrationExtensions
{
    /// <summary>Registers <typeparamref name="TOptions"/> filled by a delegate.</summary>
    /// <typeparam name="TOptions">The options record.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Fills the record; null keeps every default.</param>
    /// <param name="validate">States the rules the filled record must satisfy.</param>
    public static IServiceCollection AddValidatedOptions<TOptions>(
        this IServiceCollection services,
        Action<TOptions>? configure,
        Action<OptionsBuilder<TOptions>> validate)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(validate);

        var builder = services.AddOptions<TOptions>();
        if (configure is not null)
        {
            builder.Configure(configure);
        }

        return Seal(services, builder, validate, SettingsRecord.For<TOptions>(section: null, SettingsRecordKind.Options));
    }

    /// <summary>Registers <typeparamref name="TSettings"/> bound from <paramref name="section"/>.</summary>
    /// <typeparam name="TSettings">The settings record.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configuration">The configuration the section is read from.</param>
    /// <param name="section">The section name the record binds to.</param>
    /// <param name="validate">States the rules the bound record must satisfy.</param>
    public static IServiceCollection AddValidatedSettings<TSettings>(
        this IServiceCollection services,
        IConfiguration configuration,
        string section,
        Action<OptionsBuilder<TSettings>> validate)
        where TSettings : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(section);
        ArgumentNullException.ThrowIfNull(validate);

        var builder = services.AddOptions<TSettings>().Bind(configuration.GetSection(section));

        return Seal(services, builder, validate, SettingsRecord.For<TSettings>(section, SettingsRecordKind.Settings));
    }

    /// <summary>
    /// Registers a module's <typeparamref name="TOptions"/> from three layers, later ones winning: the record's defaults,
    /// <paramref name="configure"/> from code, then the host configuration section <paramref name="sectionPath"/>. Host
    /// configuration comes last so an environment can change a module without a rebuild; the section reloads live
    /// through <see cref="IOptionsMonitor{TOptions}"/>. Safe to call once per caller: every call adds its
    /// <paramref name="configure"/>, the first also binds the section and states the rules.
    /// </summary>
    /// <typeparam name="TOptions">The module's options record.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="sectionPath">The host configuration section, such as <c>Validation</c> or <c>Identity:TwoFactor</c>.</param>
    /// <param name="configure">Code configuration; null keeps the defaults.</param>
    /// <param name="validate">States the rules the final record must satisfy; applied once.</param>
    public static IServiceCollection AddModuleOptions<TOptions>(
        this IServiceCollection services,
        string sectionPath,
        Action<TOptions>? configure,
        Action<OptionsBuilder<TOptions>>? validate = null)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionPath);
        EnsureNotSettingsRecipe<TOptions>(services);

        var builder = services.AddOptions<TOptions>();
        if (configure is not null)
            builder.Configure(configure);

        if (services.Any(descriptor => descriptor.ServiceType == typeof(IOptionsChangeTokenSource<TOptions>)))
            return services;

        builder.PostConfigure<IServiceProvider>((options, provider) =>
            provider.GetService<IConfiguration>()?.GetSection(sectionPath).Bind(options));
        services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(provider =>
            new ConfigurationChangeTokenSource<TOptions>(
                (IConfiguration?)provider.GetService<IConfiguration>()?.GetSection(sectionPath) ?? new ConfigurationBuilder().Build()));
        validate?.Invoke(builder);
        builder.ValidateDataAnnotations().ValidateOnStart();
        services.TryAddSingleton(serviceProvider => serviceProvider.GetRequiredService<IOptions<TOptions>>().Value);
        services.AddSingleton(SettingsRecord.For<TOptions>(sectionPath, SettingsRecordKind.Module));
        return services;
    }

    /// <summary>
    /// Registers a module's <typeparamref name="TOptions"/> through one pipeline: the host configuration section
    /// <paramref name="sectionPath"/> binds into the raw <typeparamref name="TSettings"/>, <paramref name="build"/> (the module's
    /// code) creates the options from it, then <paramref name="configure"/> (the host's code) runs. Every value the code sets
    /// overrides the one before it, and the later code wins; there is no default layer beneath the settings. A fallback that
    /// should yield to configuration is written in <paramref name="build"/> as <c>settings.X ?? Constants.X</c>.
    /// </summary>
    /// <remarks>
    ///   - the settings stay raw: a member the section leaves out is null, so the build tells "unset" from a value
    ///   - the options are created by <paramref name="build"/> and never by <see cref="Activator"/>, so the options record declares
    ///     its members <c>required</c> and a build that misses one fails to compile
    ///   - order for every build of the options: settings, <paramref name="build"/>, <paramref name="configure"/>, then the rules;
    ///     a section reload reloads the settings first, then runs the whole order again through <see cref="IOptionsMonitor{TOptions}"/>
    ///   - consumers take <typeparamref name="TOptions"/> for the built record, or <typeparamref name="TSettings"/> for the value the
    ///     section gave; neither is derived back from the other
    ///   - safe to call once per caller: the first call's <paramref name="build"/> is the one used and the first call states the
    ///     rules; a later call adds only its <paramref name="configure"/>, in call order
    ///   - <c>config check</c> walks the section against <typeparamref name="TSettings"/>, the raw shape
    /// </remarks>
    /// <typeparam name="TOptions">The module's options record, created by <paramref name="build"/>.</typeparam>
    /// <typeparam name="TSettings">The module's settings record, as the section gives it.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="sectionPath">The host configuration section, such as <c>Validation</c> or <c>Identity:TwoFactor</c>.</param>
    /// <param name="build">Creates the options from the raw settings; every value it sets overrides the configured one.</param>
    /// <param name="configure">The host's code configuration, run after <paramref name="build"/>; null adds none.</param>
    /// <param name="validate">States the rules the built record must satisfy; applied once.</param>
    /// <exception cref="InvalidOperationException">
    /// The one-type <c>AddModuleOptions&lt;TOptions&gt;</c> already registered <typeparamref name="TOptions"/>, or an earlier call
    /// passed a different <paramref name="build"/> for it.
    /// </exception>
    public static IServiceCollection AddModuleOptions<TOptions, TSettings>(
        this IServiceCollection services,
        string sectionPath,
        Func<TSettings, TOptions> build,
        Action<TOptions>? configure = null,
        Action<OptionsBuilder<TOptions>>? validate = null)
        where TOptions : class
        where TSettings : class, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionPath);
        ArgumentNullException.ThrowIfNull(build);

        var recorded = services.Select(descriptor => descriptor.ImplementationInstance).OfType<ModuleOptionsBuild<TOptions>>().FirstOrDefault();
        if (recorded is null)
            EnsureNotOneTypeRecipe<TOptions>(services);
        else if (!ReferenceEquals(recorded.Build, build))
            throw new InvalidOperationException(
                $"{typeof(TOptions).Name} already has a build from an earlier AddModuleOptions<{typeof(TOptions).Name}, {typeof(TSettings).Name}> call, "
                + "and the first call's build is the one used. Pass the same build delegate again, or pass only the configure to a later call.");

        var builder = services.AddOptions<TOptions>();
        if (configure is not null)
            builder.Configure(configure);

        if (recorded is not null)
            return services;

        services.AddSingleton(new ModuleOptionsBuild<TOptions>(build));

        services.AddOptions<TSettings>().PostConfigure<IServiceProvider>((settings, provider) =>
            provider.GetService<IConfiguration>()?.GetSection(sectionPath).Bind(settings));
        services.AddSingleton<IOptionsChangeTokenSource<TSettings>>(provider => SectionChangeTokenSource<TSettings>(provider, sectionPath));
        services.TryAddSingleton(serviceProvider => serviceProvider.GetRequiredService<IOptions<TSettings>>().Value);

        services.AddTransient<IOptionsFactory<TOptions>>(provider => new ModuleOptionsFactory<TOptions, TSettings>(
            build,
            provider.GetRequiredService<IOptionsMonitor<TSettings>>(),
            provider.GetServices<IConfigureOptions<TOptions>>(),
            provider.GetServices<IPostConfigureOptions<TOptions>>(),
            provider.GetServices<IValidateOptions<TOptions>>()));
        services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(provider =>
            new ModuleOptionsChangeTokenSource<TOptions, TSettings>(provider.GetRequiredService<IOptionsMonitor<TSettings>>()));
        validate?.Invoke(builder);
        builder.ValidateDataAnnotations().ValidateOnStart();
        services.TryAddSingleton(serviceProvider => serviceProvider.GetRequiredService<IOptions<TOptions>>().Value);
        services.AddSingleton(SettingsRecord.For<TSettings>(sectionPath, SettingsRecordKind.Module));
        return services;
    }

    /// <summary>Throws when the one-type <c>AddModuleOptions&lt;TOptions&gt;</c> already registered <typeparamref name="TOptions"/>.</summary>
    /// <typeparam name="TOptions">The options record about to be registered through the settings recipe.</typeparam>
    /// <param name="services">The service collection to inspect.</param>
    /// <exception cref="InvalidOperationException">The one-type recipe already registered <typeparamref name="TOptions"/>.</exception>
    private static void EnsureNotOneTypeRecipe<TOptions>(IServiceCollection services)
        where TOptions : class
    {
        var oneType = services.Select(descriptor => descriptor.ImplementationInstance)
            .OfType<SettingsRecord>()
            .FirstOrDefault(record => record.Type == typeof(TOptions) && record.Kind == SettingsRecordKind.Module);
        if (oneType is null)
            return;

        throw new InvalidOperationException(
            $"{typeof(TOptions).Name} is already registered through AddModuleOptions<{typeof(TOptions).Name}>(section \"{oneType.Section}\"), "
            + $"which fills it from defaults, configure and the section. AddModuleOptions<{typeof(TOptions).Name}, TSettings> builds it from the settings "
            + "and the two cannot share one options record, so mixing them would skip the settings step. Register it through one recipe.");
    }

    /// <summary>Throws when <c>AddModuleOptions&lt;TOptions, TSettings&gt;</c> already registered <typeparamref name="TOptions"/>.</summary>
    /// <typeparam name="TOptions">The options record about to be registered through the one-type recipe.</typeparam>
    /// <param name="services">The service collection to inspect.</param>
    /// <exception cref="InvalidOperationException">The settings recipe already registered <typeparamref name="TOptions"/>.</exception>
    private static void EnsureNotSettingsRecipe<TOptions>(IServiceCollection services)
        where TOptions : class
    {
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(IOptionsFactory<TOptions>)))
            return;

        throw new InvalidOperationException(
            $"{typeof(TOptions).Name} is already registered through AddModuleOptions<{typeof(TOptions).Name}, TSettings>, "
            + "which builds it from the settings. "
            + $"AddModuleOptions<{typeof(TOptions).Name}> fills it from defaults, configure and the section "
            + "and the two cannot share one options record, so mixing them would skip the settings step. Register it through one recipe.");
    }

    /// <summary>Creates the source that reloads <typeparamref name="T"/> when the section changes; never fires without a configuration.</summary>
    /// <typeparam name="T">The record the source reloads.</typeparam>
    /// <param name="provider">The provider the host configuration is read from.</param>
    /// <param name="sectionPath">The section whose change reloads the record.</param>
    private static ConfigurationChangeTokenSource<T> SectionChangeTokenSource<T>(IServiceProvider provider, string sectionPath)
        where T : class
        => new((IConfiguration?)provider.GetService<IConfiguration>()?.GetSection(sectionPath) ?? new ConfigurationBuilder().Build());

    /// <summary>Applies the caller's rules, the data annotations, the boot check, and the projection.</summary>
    /// <typeparam name="T">The record being registered.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="builder">The builder the record was filled or bound through.</param>
    /// <param name="validate">States the rules the record must satisfy.</param>
    /// <param name="record">The record <c>config check</c> validates and walks.</param>
    private static IServiceCollection Seal<T>(
        IServiceCollection services, OptionsBuilder<T> builder, Action<OptionsBuilder<T>> validate, SettingsRecord record)
        where T : class
    {
        validate(builder);
        builder.ValidateDataAnnotations().ValidateOnStart();

        services.AddSingleton(serviceProvider => serviceProvider.GetRequiredService<IOptions<T>>().Value);
        services.AddSingleton(record);

        return services;
    }
}
