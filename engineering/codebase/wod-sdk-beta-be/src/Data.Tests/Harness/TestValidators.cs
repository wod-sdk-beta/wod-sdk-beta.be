using WoD.Sdk.Beta.Be.Foundation.Validation;

namespace WoD.Sdk.Beta.Be.Data.Tests.Harness;

/// <summary>Builds <see cref="IValidator{T}"/> doubles for the repository write guard — the SDK contract, with no validation provider behind it.</summary>
public static class TestValidators
{
    /// <summary>The rule code every double's failure carries.</summary>
    public const string RuleCode = "TestRule";

    /// <summary>A validator that accepts every instance.</summary>
    /// <typeparam name="T">The validated type.</typeparam>
    public static IValidator<T> Accepting<T>() => new RuleValidator<T>(_ => null);

    /// <summary>A validator that rejects an instance with one field error on <paramref name="property"/> when <paramref name="isInvalid"/> holds.</summary>
    /// <typeparam name="T">The validated type.</typeparam>
    /// <param name="isInvalid">Whether an instance fails the rule.</param>
    /// <param name="property">The member path the failure reports.</param>
    public static IValidator<T> Rejecting<T>(Func<T, bool> isInvalid, string property)
    {
        ArgumentNullException.ThrowIfNull(isInvalid);
        ArgumentNullException.ThrowIfNull(property);

        return new RuleValidator<T>(instance => isInvalid(instance)
            ? new FieldError { Property = property, Message = $"{property} is invalid.", Code = RuleCode }
            : null);
    }

    private sealed class RuleValidator<T>(Func<T, FieldError?> rule) : IValidator<T>
    {
        public ValidationError? Validate(T instance) =>
            rule(instance) is { } failure ? ValidationError.From([failure]) : null;

        public void ValidateAndThrow(T instance)
        {
            if (Validate(instance) is { } error)
                throw new ValidationException(error);
        }

        public IReadOnlyList<FieldError> Inspect(T instance) =>
            rule(instance) is { } failure ? [failure] : [];
    }
}
