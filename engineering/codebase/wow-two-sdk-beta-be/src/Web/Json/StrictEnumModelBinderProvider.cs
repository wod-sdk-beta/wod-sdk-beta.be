using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace WoW.Two.Sdk.Beta.Be.Web.Json;

/// <summary>Creates a <see cref="StrictEnumModelBinder"/> for an enum without <see cref="FlagsAttribute"/>, and the wrapped provider's binder otherwise.</summary>
/// <param name="inner">The default enum binder provider, whose position this one takes.</param>
internal sealed class StrictEnumModelBinderProvider(IModelBinderProvider inner) : IModelBinderProvider
{
    /// <inheritdoc />
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var binder = inner.GetBinder(context);

        return binder is null || context.Metadata.IsFlagsEnum
            ? binder
            : new StrictEnumModelBinder(binder);
    }
}
