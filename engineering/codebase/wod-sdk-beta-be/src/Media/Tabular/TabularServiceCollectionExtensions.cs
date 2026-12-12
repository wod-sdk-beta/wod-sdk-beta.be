using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Foundation.Options;

namespace WoD.Sdk.Beta.Be.Media.Tabular;

/// <summary>Registers the import limits both tabular formats share.</summary>
internal static class TabularServiceCollectionExtensions
{
    /// <summary>Registers <see cref="TabularOptions"/>; a second call from the other format adds only its <paramref name="configure"/>.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Import limits.</param>
    public static IServiceCollection AddTabularOptions(this IServiceCollection services, Action<TabularOptions>? configure)
        => services.AddModuleOptions(
            TabularOptions.SectionName,
            configure,
            builder => builder.Validate(
                o => o.MaxInputBytes > 0 && o.MaxUncompressedBytes > 0 && o.MaxZipEntries > 0 && o.MaxRows > 0 && o.MaxColumns > 0 && o.MaxFieldLength > 0,
                "TabularOptions limits must be positive."));
}
