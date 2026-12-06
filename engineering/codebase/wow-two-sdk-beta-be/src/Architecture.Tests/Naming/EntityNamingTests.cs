using System.Reflection;
using WoW.Two.Sdk.Beta.Be.Messaging.Reliability.Ef;
using WoW.Two.Sdk.Beta.Be.Testing.Architecture;

namespace WoW.Two.Sdk.Beta.Be.Architecture.Tests.Naming;

/// <summary>
/// Entity rule over the core mono-lib: every entity it ships (the outbox and inbox rows, the webhook rows) ends with
/// <c>Entity</c> (entity convention § Type name). The core declares no concrete <c>DbContext</c> — consumers own
/// those — so there is no mapped-entity counterpart here.
/// </summary>
public sealed class EntityNamingTests : EntityNamingTestBase
{
    protected override IEnumerable<Assembly> Assemblies => [typeof(OutboxMessageEntity).Assembly];
}
