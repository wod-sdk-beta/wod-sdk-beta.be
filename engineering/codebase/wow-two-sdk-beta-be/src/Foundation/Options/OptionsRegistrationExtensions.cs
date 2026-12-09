using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace WoW.Two.Sdk.Beta.Be.Foundation.Options;

/// <summary>Registers an options, settings or module-options record through one recipe: fill it, validate it, project it.</summary>
/// <remarks>
///   - validation runs at boot, so a bad value fails the host rather than the first request
///   - the record is projected, so a consumer takes <c>T</c> and never <c>IOptions&lt;T&gt;</c>
///   - <c>required</c> enforces nothing here: the pipeline builds through <c>Activator.CreateInstance</c>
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
    /// Registers a module's <typeparamref name="TOptions"/> built from its raw <typeparamref name="TSettings"/>, in this order:
    /// the settings bind from the host configuration section <paramref name="sectionPath"/>, every set settings member
    /// overlays the same-named options member, then <paramref name="build"/> runs the module's code logic over the options and
    /// the raw settings; the options' property initialisers are the defaults for whatever is still unset. The code build sees
    /// the raw settings and has the final word; configuration wins over the defaults. Every build of the options runs the
    /// whole order again, including the rebuild after a configuration reload. Safe to call once per caller: every call adds its
    /// <paramref name="build"/> in call order, the first also binds the section and states the rules.
    /// </summary>
    /// <remarks>
    ///   - the settings stay raw: a member the section leaves out stays null, so the code build can tell "unset" from a value
    ///   - defaults need no step of their own: a default never beats a set value, so the initialisers equal "defaults for
    ///     whatever neither the section nor the build set"
    ///   - the overlay copies a member whose value is not null, unwrapping <c>Nullable&lt;T&gt;</c>; a collection or complex member is
    ///     assigned whole, never merged; a non-nullable value-type member is always set, so declare an omittable one nullable
    ///   - a settings member with no settable, assignable options member of the same name throws from the first call, naming
    ///     every such member
    ///   - consumers take <typeparamref name="TOptions"/> for the built record, or <typeparamref name="TSettings"/> when they need
    ///     the original value; <see cref="IOptionsMonitor{TOptions}"/> reloads either with the section
    ///   - each call's <paramref name="build"/> receives the settings freshly bound for that build
    ///   - <c>config check</c> walks the section against <typeparamref name="TSettings"/>, the raw shape
    /// </remarks>
    /// <typeparam name="TOptions">The module's options record, built from the settings and code.</typeparam>
    /// <typeparam name="TSettings">The module's settings record, as the section gives it.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="sectionPath">The host configuration section, such as <c>Validation</c> or <c>Identity:TwoFactor</c>.</param>
    /// <param name="build">Recalculates and derives options values from the raw settings; null skips the step.</param>
    /// <param name="validate">States the rules the built record must satisfy; applied once.</param>
    /// <exception cref="InvalidOperationException">A <typeparamref name="TSettings"/> member has no same-named, settable, assignable <typeparamref name="TOptions"/> member.</exception>
    public static IServiceCollection AddModuleOptions<TOptions, TSettings>(
        this IServiceCollection services,
        string sectionPath,
        Action<TOptions, TSettings>? build,
        Action<OptionsBuilder<TOptions>>? validate = null)
        where TOptions : class, new()
        where TSettings : class, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionPath);

        bool first = !services.Any(descriptor => descriptor.ServiceType == typeof(IOptionsChangeTokenSource<TOptions>));
        if (first)
            SettingsOverlayMapper<TOptions, TSettings>.EnsureMatched();

        var builder = services.AddOptions<TOptions>();
        builder.PostConfigure<IServiceProvider>((options, provider) =>
        {
            TSettings settings = BindSettings<TSettings>(provider, sectionPath);
            if (first)
                SettingsOverlayMapper<TOptions, TSettings>.Apply(settings, options);
            build?.Invoke(options, settings);
        });

        if (!first)
            return services;

        services.AddOptions<TSettings>().PostConfigure<IServiceProvider>((settings, provider) =>
            provider.GetService<IConfiguration>()?.GetSection(sectionPath).Bind(settings));
        services.AddSingleton<IOptionsChangeTokenSource<TSettings>>(provider => SectionChangeTokenSource<TSettings>(provider, sectionPath));
        services.TryAddSingleton(serviceProvider => serviceProvider.GetRequiredService<IOptions<TSettings>>().Value);

        services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(provider => SectionChangeTokenSource<TOptions>(provider, sectionPath));
        validate?.Invoke(builder);
        builder.ValidateDataAnnotations().ValidateOnStart();
        services.TryAddSingleton(serviceProvider => serviceProvider.GetRequiredService<IOptions<TOptions>>().Value);
        services.AddSingleton(SettingsRecord.For<TSettings>(sectionPath, SettingsRecordKind.Module));
        return services;
    }

    /// <summary>Binds a new <typeparamref name="TSettings"/> from the host configuration section; empty without a configuration.</summary>
    /// <typeparam name="TSettings">The settings record.</typeparam>
    /// <param name="provider">The provider the host configuration is read from.</param>
    /// <param name="sectionPath">The section the record binds to.</param>
    private static TSettings BindSettings<TSettings>(IServiceProvider provider, string sectionPath)
        where TSettings : class, new()
    {
        var settings = new TSettings();
        provider.GetService<IConfiguration>()?.GetSection(sectionPath).Bind(settings);
        return settings;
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
