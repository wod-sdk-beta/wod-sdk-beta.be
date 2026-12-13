using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Sessions;

/// <summary>Records which data session owns the open transaction of a context, so a library unit can tell a session's transaction from one begun by hand.</summary>
/// <remarks>Weak by context: an entry never keeps a context or a session alive, and a session removes its own entry when its root unit settles.</remarks>
internal static class DataSessionOwners
{
    private static readonly ConditionalWeakTable<DbContext, IDataSession> Owners = new();

    internal static void Register(DbContext context, IDataSession session)
    {
        Owners.AddOrUpdate(context, session);
    }

    internal static void Remove(DbContext context, IDataSession session)
    {
        if (Owners.TryGetValue(context, out IDataSession? current) && ReferenceEquals(current, session))
        {
            Owners.Remove(context);
        }
    }

    internal static bool TryGet(DbContext context, out IDataSession session)
    {
        return Owners.TryGetValue(context, out session!);
    }
}
