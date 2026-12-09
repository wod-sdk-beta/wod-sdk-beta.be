namespace WoW.Two.Sdk.Beta.Be.Foundation.Options;

/// <summary>Records the build delegate the first <c>AddModuleOptions&lt;TOptions, TSettings&gt;</c> call used, so a later call can be checked against it.</summary>
/// <typeparam name="TOptions">The module's options record.</typeparam>
/// <param name="build">The build delegate the first call passed.</param>
internal sealed class ModuleOptionsBuild<TOptions>(Delegate build)
    where TOptions : class
{
    /// <summary>Gets the build delegate the first call passed.</summary>
    public Delegate Build { get; } = build;
}
