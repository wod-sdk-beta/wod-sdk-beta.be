using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Mediator.ExceptionHandling;

namespace WoD.Sdk.Beta.Be.Mediator;

/// <summary>Provides DI registration for the mediator and handler scanning.</summary>
public static class MediatorServiceCollectionExtensions
{
    /// <summary>Registers <see cref="IMediator"/> and scans the calling assembly for handlers.</summary>
    /// <param name="services">The service collection to configure.</param>
    [MethodImpl(MethodImplOptions.NoInlining)] // GetCallingAssembly names the caller only while this frame stays its own
    public static IServiceCollection AddMediator(this IServiceCollection services)
        => services.AddMediator(Assembly.GetCallingAssembly());

    /// <summary>Registers <see cref="IMediator"/> and scans the supplied assemblies for closed <see cref="IRequestHandler{TRequest,TResponse}"/> and <see cref="INotificationHandler{TNotification}"/> implementations.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="assemblies">Assemblies scanned for handlers.</param>
    public static IServiceCollection AddMediator(this IServiceCollection services, params Assembly[] assemblies)
        => services.AddMediator(configure: null, assemblies);

    /// <summary>Adds the mediator, its handlers from <paramref name="assemblies"/>, and the wiring <paramref name="configure"/> leaves on.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Fills <see cref="MediatorOptions"/>; null keeps every default.</param>
    /// <param name="assemblies">The assemblies scanned for handlers.</param>
    public static IServiceCollection AddMediator(
        this IServiceCollection services, Action<MediatorOptions>? configure, params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(assemblies);

        // Options and wiring are registered once per container; a later call's configure runs after an earlier one.
        var optionsBuilder = services.AddOptions<MediatorOptions>();
        if (configure is not null)
            optionsBuilder.Configure(configure);
        services.TryAddSingleton(sp => sp.GetRequiredService<IOptions<MediatorOptions>>().Value);

        // First registration is outermost, so the converter wraps every behavior an app adds afterwards; it passes through when the option is off.
        services.AddMediatorExceptionMappingInterceptor();

        services.TryAddTransient<IMediator, Mediator>();
        services.TryAddTransient<ISender>(sp => sp.GetRequiredService<IMediator>());
        services.TryAddTransient<IPublisher>(sp => sp.GetRequiredService<IMediator>());

        foreach (var assembly in assemblies)
            ScanHandlers(services, assembly);

        return services;
    }

    private static void ScanHandlers(IServiceCollection services, Assembly assembly)
    {
        var openHandlerTypes = new[]
        {
            typeof(IRequestHandler<,>),
            typeof(INotificationHandler<>),
        };

        foreach (var type in LoadableTypes(assembly))
        {
            if (type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition) continue;

            foreach (var iface in type.GetInterfaces().Where(i => i.IsGenericType))
            {
                var def = iface.GetGenericTypeDefinition();
                if (Array.IndexOf(openHandlerTypes, def) >= 0)
                {
                    services.TryAddEnumerable(ServiceDescriptor.Transient(iface, type));
                }
            }
        }
    }

    // A type whose dependency is missing fails the whole GetTypes call; the types that did load still register.
    private static Type[] LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return [.. exception.Types.OfType<Type>()];
        }
    }

    /// <summary>Registers an open-generic pipeline behavior. Distinct behaviors stack in registration order; registering the same behavior again is a no-op.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="openGenericBehavior">The open-generic behavior type to register (e.g. <c>typeof(LoggingInterceptor&lt;,&gt;)</c>).</param>
    public static IServiceCollection AddMediatorInterceptor(this IServiceCollection services, Type openGenericBehavior)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(openGenericBehavior);

        if (!openGenericBehavior.IsGenericTypeDefinition)
            throw new ArgumentException("Behavior must be an open generic type (e.g. typeof(LoggingInterceptor<,>))", nameof(openGenericBehavior));

        services.TryAddEnumerable(ServiceDescriptor.Transient(typeof(IRequestInterceptor<,>), openGenericBehavior));
        return services;
    }
}
