using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace WoW.Two.Sdk.Beta.Be.Web.Json;

/// <summary>Refuses a comma-combined or numeric value for an enum, and binds any other value through the wrapped binder.</summary>
/// <param name="inner">The default enum binder.</param>
internal sealed class StrictEnumModelBinder(IModelBinder inner) : IModelBinder
{
    /// <inheritdoc />
    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        ArgumentNullException.ThrowIfNull(bindingContext);

        var provided = bindingContext.ValueProvider.GetValue(bindingContext.ModelName);
        if (provided.FirstValue is not { } value || !IsCombinedOrNumeric(value))
        {
            return inner.BindModelAsync(bindingContext);
        }

        bindingContext.ModelState.SetModelValue(bindingContext.ModelName, provided);
        bindingContext.ModelState.TryAddModelError(
            bindingContext.ModelName,
            bindingContext.ModelMetadata.ModelBindingMessageProvider.ValueIsInvalidAccessor(provided.ToString()));
        return Task.CompletedTask;
    }

    // the default binder parses a leading digit or sign as a number, and no member name starts with one
    private static bool IsCombinedOrNumeric(string value)
    {
        var start = value.AsSpan().TrimStart();

        return value.Contains(',', StringComparison.Ordinal)
            || (!start.IsEmpty && (char.IsDigit(start[0]) || start[0] is '-' or '+'));
    }
}
