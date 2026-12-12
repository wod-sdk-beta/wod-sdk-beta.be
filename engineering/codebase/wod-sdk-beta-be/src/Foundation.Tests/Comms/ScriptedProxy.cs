using System.Reflection;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Comms;

/// <summary>Stands in for a provider client interface, so a broker test scripts only the calls it cares about; every other call answers a completed default.</summary>
public class ScriptedProxy : DispatchProxy
{
    /// <summary>Gets or sets what each call answers; a null answer becomes the method's completed default.</summary>
    public Func<MethodInfo, object?[], object?> Handler { get; set; } = static (_, _) => null;

    /// <summary>Creates a proxy of <typeparamref name="T"/> that answers through <paramref name="handler"/>.</summary>
    public static T Create<T>(Func<MethodInfo, object?[], object?> handler)
        where T : class
    {
        var proxy = Create<T, ScriptedProxy>();
        ((ScriptedProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        return Handler(targetMethod, args ?? []) ?? Default(targetMethod.ReturnType);
    }

    private static object? Default(Type returnType)
    {
        if (returnType == typeof(Task))
            return Task.CompletedTask;

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var result = returnType.GetGenericArguments()[0];
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result).Invoke(null, [result.IsValueType ? Activator.CreateInstance(result) : null]);
        }

        return returnType.IsValueType && returnType != typeof(void) ? Activator.CreateInstance(returnType) : null;
    }
}
