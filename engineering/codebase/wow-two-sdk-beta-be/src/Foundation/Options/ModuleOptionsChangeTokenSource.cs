using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace WoW.Two.Sdk.Beta.Be.Foundation.Options;

/// <summary>Signals a module's options to rebuild once its settings have reloaded, so the build never reads settings a reload has not reached.</summary>
/// <remarks>
/// A source on the configuration section itself would race the settings' own source: both fire on one section token, and
/// the options may rebuild first and read the stale settings. This source fires from the settings monitor's change callback,
/// which runs after the monitor holds the reloaded settings.
/// </remarks>
/// <typeparam name="TOptions">The module's options record.</typeparam>
/// <typeparam name="TSettings">The module's raw settings record.</typeparam>
internal sealed class ModuleOptionsChangeTokenSource<TOptions, TSettings> : IOptionsChangeTokenSource<TOptions>, IDisposable
    where TOptions : class
    where TSettings : class
{
    private readonly IDisposable? _subscription;
    private CancellationTokenSource _changed = new();

    /// <summary>Creates the source over the monitor of the settings the options are built from.</summary>
    /// <param name="settings">The monitor that reloads the settings with their section.</param>
    public ModuleOptionsChangeTokenSource(IOptionsMonitor<TSettings> settings)
        => _subscription = settings.OnChange((_, _) => Interlocked.Exchange(ref _changed, new CancellationTokenSource()).Cancel());

    /// <summary>Gets the options name the source serves: the default one.</summary>
    public string? Name => Microsoft.Extensions.Options.Options.DefaultName;

    /// <summary>Gets a token that fires when the settings next reload.</summary>
    public IChangeToken GetChangeToken() => new CancellationChangeToken(Volatile.Read(ref _changed).Token);

    /// <summary>Stops listening to the settings monitor.</summary>
    public void Dispose() => _subscription?.Dispose();
}
