using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Observability.Errors;
using WoD.Sdk.Beta.Be.Web.ErrorMapping;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling.Factories;

namespace WoD.Sdk.Beta.Be.Web.ExceptionHandling;

/// <summary>Provides registration for mapping thrown exceptions to ProblemDetails responses.</summary>
public static class ExceptionHandlingServiceCollectionExtensions
{
    /// <summary>Adds the handler mapping a <see cref="Foundation.Validation.ValidationException"/> to a 400 ProblemDetails response.</summary>
    /// <param name="services">The service collection to configure.</param>
    public static IServiceCollection AddValidationExceptionHandler(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddErrorHttpStatusMapping();
        services.TryAddSingleton<IAppErrorProblemDetailsFactory, AppErrorProblemDetailsFactory>();
        services.AddExceptionHandler<ValidationExceptionHandler>();

        return services;
    }

    /// <summary>Adds the SDK exception-handling chain without the HTTP boundary; superseded by <c>AddHttpProblemDetails</c>, which <c>AddApiDefaults</c> calls.</summary>
    /// <param name="services">The service collection to configure.</param>
    [Obsolete("Use AddHttpProblemDetails: it is the one error pipeline (bad requests answer 4xx, error statuses carry problem bodies).")]
    public static IServiceCollection AddAppExceptionHandling(this IServiceCollection services) => services.AddAppExceptionHandlingCore();

    /// <summary>Adds the full SDK exception-handling chain — a client's bad request, validation, any <see cref="Foundation.Errors.AppException"/>, and a safe 500 fallback — plus the mapping and observability seams.</summary>
    /// <param name="services">The service collection to configure.</param>
    internal static IServiceCollection AddAppExceptionHandlingCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddErrorHttpStatusMapping();
        services.TryAddSingleton<IAppErrorProblemDetailsFactory, AppErrorProblemDetailsFactory>();
        services.AddErrorRecordingService();
        services.AddExceptionMapping();

        services.AddExceptionHandler<BadHttpRequestExceptionHandler>();
        services.AddExceptionHandler<ValidationExceptionHandler>();
        services.AddExceptionHandler<AppExceptionHandler>();
        services.AddExceptionHandler<UnhandledExceptionHandler>();

        return services;
    }
}
