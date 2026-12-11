using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Identity.CurrentUser;

namespace WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Audit;

/// <summary>Resolves the system user as the current user, so a seed, a sync or a worker stamps its writes with <see cref="SystemUser.Id"/>.</summary>
public sealed class SystemCurrentUserService : ICurrentUserService
{
    /// <inheritdoc />
    public Guid? Id => SystemUser.Id;

    /// <inheritdoc />
    public UserKind Kind => UserKind.Service;
}
