using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Foundation.Options;
using WoD.Sdk.Beta.Be.Media.Errors;
using WoD.Sdk.Beta.Be.Media.Images;

namespace WoD.Sdk.Beta.Be.Media.Pdf;

/// <summary>PDF processing registration.</summary>
public static class PdfServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IPdfService"/> over PDFsharp and PdfPig, with image processing for image pages, and maps
    /// <see cref="PdfRejectedException"/> to a 400. Options come from <paramref name="configure"/>, then the host section
    /// <c>Media:Pdf</c>. The first service built installs the process's one PDFsharp font resolver; it refreshes when
    /// <c>Media:Pdf</c> changes (see <c>pdf.md</c>).
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Limits and fonts.</param>
    public static IServiceCollection AddPdfProcessing(this IServiceCollection services, Action<PdfOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddModuleOptions(
            PdfOptions.SectionName,
            configure,
            builder => builder.Validate(
                o => o.MaxInputBytes > 0 && o.MaxPages > 0 && o.MaxImagePixels > 0 && o.MaxTotalImagePixels > 0 && o.MaxTotalInputBytes > 0 && o.MaxSplitParts > 0 && o.MaxOutputBytes > 0,
                "PdfOptions limits must be positive."));
        services.AddImageProcessing();
        services.TryAddSingleton(static provider => PdfFontRepository.CreateInstalled(provider.GetRequiredService<IOptionsMonitor<PdfOptions>>()));
        services.TryAddSingleton<IPdfService>(static provider =>
        {
            // Resolving the font repository installs PDFsharp's fallback resolver before the first stamp is drawn.
            _ = provider.GetRequiredService<PdfFontRepository>();
            return new PdfSharpPdfService(provider.GetRequiredService<IOptionsMonitor<PdfOptions>>(), provider.GetRequiredService<IImageService>());
        });
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExceptionMappingRule, MediaExceptionMappingRule>());
        return services;
    }
}
