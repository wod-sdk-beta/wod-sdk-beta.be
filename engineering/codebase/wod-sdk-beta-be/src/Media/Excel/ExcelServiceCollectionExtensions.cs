using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Foundation.Options;
using WoD.Sdk.Beta.Be.Media.Errors;
using WoD.Sdk.Beta.Be.Media.Tabular;
using WoD.Sdk.Beta.Be.Media.Excel.Exporters;
using WoD.Sdk.Beta.Be.Media.Excel.Parsers;
using WoD.Sdk.Beta.Be.Media.Tabular.Exporters;
using WoD.Sdk.Beta.Be.Media.Tabular.Parsers;

namespace WoD.Sdk.Beta.Be.Media.Excel;

/// <summary>Registration helpers for Excel export.</summary>
public static class ExcelServiceCollectionExtensions
{
    /// <summary>
    /// Registers XLSX support: <see cref="ExcelTabularExporter"/> and <see cref="ExcelDocumentParser"/>, each directly and
    /// as part of the <see cref="ITabularExporter"/> / <see cref="ITabularParser"/> sets, plus <see cref="IExcelParser"/>.
    /// A cell that does not convert, or a file over a limit, maps to a 400 through <see cref="MediaExceptionMappingRule"/>.
    /// Singletons; idempotent. Import limits come from <paramref name="configure"/>, then the host section <c>Media:Tabular</c>.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Import limits.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddExcelExport(this IServiceCollection services, Action<TabularOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTabularOptions(configure);

        services.TryAddSingleton<ExcelTabularExporter>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITabularExporter, ExcelTabularExporter>());
        services.TryAddSingleton<ExcelDocumentParser>();
        services.TryAddSingleton<IExcelParser>(provider => provider.GetRequiredService<ExcelDocumentParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITabularParser, ExcelDocumentParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExceptionMappingRule, MediaExceptionMappingRule>());
        return services;
    }
}
