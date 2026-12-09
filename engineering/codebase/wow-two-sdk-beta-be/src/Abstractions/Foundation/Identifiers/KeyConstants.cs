namespace WoW.Two.Sdk.Beta.Be.Foundation.Identifiers;

/// <summary>Holds common patterns for string keys.</summary>
public static class KeyConstants
{
    /// <summary>Holds the pattern for a lowercase snake_case key.</summary>
    public const string SnakeCasePattern = @"\A[a-z0-9]+(?:_[a-z0-9]+)*\z";

    /// <summary>Holds the pattern for a lowercase kebab-case key.</summary>
    public const string KebabCasePattern = @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z";
}
