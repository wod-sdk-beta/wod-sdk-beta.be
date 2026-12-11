namespace WoD.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Holds the fixed id of the system user, the actor stamped on a write no person made: a seed, a sync or a worker.</summary>
public static class SystemUser
{
    /// <summary>Gets the system user's id, stable across releases; stamp it instead of a label such as <c>setup</c> or <c>system</c>.</summary>
    public static Guid Id { get; } = new("1c2eb104-35f3-428e-9acf-6ba0fb29cfd1");
}
