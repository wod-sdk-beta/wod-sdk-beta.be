using System.Collections.Concurrent;
using System.Reflection;
using WoD.Sdk.Beta.Be.Foundation.Errors;

namespace WoD.Sdk.Beta.Be.Mediator.Logging;

/// <summary>Reads the error code of a failed result: the <see cref="AppErrorType"/> name of the <see cref="AppError"/> it carries.</summary>
internal static class FailureCode
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> ErrorProperties = new();

    /// <summary>Returns the code of <paramref name="failed"/>, or null when the failure carries no <see cref="AppError"/>.</summary>
    /// <param name="failed">A result whose <c>IsSuccess</c> is false.</param>
    public static string? Of(object failed) =>
        ErrorProperties.GetOrAdd(failed.GetType(), static type => type.GetProperty("Error", BindingFlags.Public | BindingFlags.Instance) is { } property
            && property.PropertyType == typeof(AppError) ? property : null)
            ?.GetValue(failed) is AppError error ? error.Type.ToString() : null;
}
