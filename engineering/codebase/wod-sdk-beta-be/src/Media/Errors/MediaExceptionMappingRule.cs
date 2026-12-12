using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Media.BackgroundRemoval;
using WoD.Sdk.Beta.Be.Media.Images;
using WoD.Sdk.Beta.Be.Media.Pdf;
using WoD.Sdk.Beta.Be.Media.Tabular;
using WoD.Sdk.Beta.Be.Media.Word;

namespace WoD.Sdk.Beta.Be.Media.Errors;

/// <summary>Maps media refusals — an unreadable or oversized image, PDF, Word or tabular file, a bad import row, a background-removal fault — to validation errors, or to an unavailable dependency when the worker failed.</summary>
public sealed class MediaExceptionMappingRule : IExceptionMappingRule
{
    /// <inheritdoc />
    public AppError? TryMap(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            ImageRejectedException rejected => AppError.Of(AppErrorType.Validation, rejected.Message, MessageKey(rejected.Reason)),
            PdfRejectedException rejected => AppError.Of(AppErrorType.Validation, rejected.Message, MessageKey(rejected.Reason)),
            WordRejectedException rejected => AppError.Of(AppErrorType.Validation, rejected.Message, MessageKey(rejected.Reason)),
            TabularRowException row => AppError.Of(AppErrorType.Validation, row.Message, MessageKey(row.Reason)),
            BackgroundRemovalException removal when removal.Code == "invalid_image" => AppError.Of(AppErrorType.Validation, removal.Message, MessageKey(removal.Code)),
            BackgroundRemovalException removal => AppError.Of(AppErrorType.ExternalUnavailable, removal.Message, MessageKey(removal.Code)),
            _ => null,
        };
    }

    private static Dictionary<string, object?> MessageKey(string reason)
        => new(StringComparer.Ordinal) { ["messageKey"] = reason };
}
