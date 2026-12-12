using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Foundation.Options;
using WoD.Sdk.Beta.Be.Media.Errors;
using WoD.Sdk.Beta.Be.Media.Tabular;
using WoD.Sdk.Beta.Be.Media.Csv.Exporters;
using WoD.Sdk.Beta.Be.Media.Csv.Parsers;
using WoD.Sdk.Beta.Be.Media.Tabular.Exporters;
using WoD.Sdk.Beta.Be.Media.Tabular.Parsers;

namespace WoD.Sdk.Beta.Be.Media.Csv;

/// <summary>Registration helpers for CSV read/write.</summary>
public static class CsvServiceCollectionExtensions
{
    /// <summary>
    /// Registers CSV support: <see cref="ICsvParser"/> and <see cref="CsvTabularExporter"/>, each directly and as part
    /// of the <see cref="ITabularParser"/> / <see cref="ITabularExporter"/> sets. A refused file maps to a 400 through
    /// <see cref="MediaExceptionMappingRule"/>. Singletons; idempotent. Import limits come from <paramref name="configure"/>,
    /// then the host section <c>Media:Tabular</c>.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Import limits.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddCsvExport(this IServiceCollection services, Action<TabularOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTabularOptions(configure);

        services.TryAddSingleton<CsvDocumentParser>();
        services.TryAddSingleton<ICsvParser>(provider => provider.GetRequiredService<CsvDocumentParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITabularParser, CsvDocumentParser>());
        services.TryAddSingleton<CsvTabularExporter>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITabularExporter, CsvTabularExporter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExceptionMappingRule, MediaExceptionMappingRule>());
        return services;
    }
}
