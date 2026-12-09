using Microsoft.Extensions.Options;

namespace WoW.Two.Sdk.Beta.Be.Foundation.Options;

/// <summary>Creates a module's options through its code build over the raw settings, then lets the base factory run configure, post-configure and the rules.</summary>
/// <remarks>The build creates the record, so no <see cref="Activator"/> runs and the record may declare <c>required</c> members.</remarks>
/// <typeparam name="TOptions">The module's options record.</typeparam>
/// <typeparam name="TSettings">The module's raw settings record.</typeparam>
/// <param name="build">The module's code build: raw settings in, options out.</param>
/// <param name="settings">The monitor holding the current raw settings.</param>
/// <param name="setups">The configure actions, run after the build in registration order.</param>
/// <param name="postConfigures">The post-configure actions.</param>
/// <param name="validations">The rules the built record must satisfy.</param>
internal sealed class ModuleOptionsFactory<TOptions, TSettings>(
    Func<TSettings, TOptions> build,
    IOptionsMonitor<TSettings> settings,
    IEnumerable<IConfigureOptions<TOptions>> setups,
    IEnumerable<IPostConfigureOptions<TOptions>> postConfigures,
    IEnumerable<IValidateOptions<TOptions>> validations)
    : OptionsFactory<TOptions>(setups, postConfigures, validations)
    where TOptions : class
    where TSettings : class
{
    /// <summary>Creates the options by running the build over the current raw settings.</summary>
    /// <param name="name">The options name; the build serves every name.</param>
    protected override TOptions CreateInstance(string name) => build(settings.CurrentValue);
}
