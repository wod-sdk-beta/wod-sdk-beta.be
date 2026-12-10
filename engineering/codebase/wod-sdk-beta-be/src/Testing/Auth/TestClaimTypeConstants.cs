namespace WoD.Sdk.Beta.Be.Testing.Auth;

/// <summary>
/// Holds the SDK's canonical <c>wod:*</c> claim types, mirrored here so the test-auth handler can stamp them without the
/// Testing package referencing the core lib (it is deliberately self-contained).
/// </summary>
/// <remarks>
/// Keep these string values in lock-step with <c>WoD.Sdk.Beta.Be.Identity.Claims.NormalizedClaimTypeConstants</c> (package <c>WoD.Sdk.Beta.Be.Identity.Providers</c>) —
/// they are the contract the SDK's <c>ClaimsPrincipalExtensions</c> read by. If those constants change, change these.
/// </remarks>
public static class TestClaimTypeConstants
{
    /// <summary>Holds auth scheme that signed the user in (e.g. <c>"GitHub"</c>). Mirrors <c>NormalizedClaimTypeConstants.Provider</c>.</summary>
    public const string Provider = "wod:provider";

    /// <summary>Holds provider-stable user identifier. Mirrors <c>NormalizedClaimTypeConstants.UserId</c>.</summary>
    public const string UserId = "wod:user_id";

    /// <summary>Holds verified email address. Mirrors <c>NormalizedClaimTypeConstants.Email</c>.</summary>
    public const string Email = "wod:email";

    /// <summary>Holds human-friendly display name. Mirrors <c>NormalizedClaimTypeConstants.DisplayName</c>.</summary>
    public const string DisplayName = "wod:display_name";

    /// <summary>Holds provider handle / login. Mirrors <c>NormalizedClaimTypeConstants.Username</c>.</summary>
    public const string Username = "wod:username";

    /// <summary>Holds absolute URL to the user's avatar. Mirrors <c>NormalizedClaimTypeConstants.Avatar</c>.</summary>
    public const string Avatar = "wod:avatar";
}
