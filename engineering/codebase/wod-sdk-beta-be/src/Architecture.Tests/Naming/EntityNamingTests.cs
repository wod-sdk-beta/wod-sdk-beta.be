using System.Reflection;
using WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;
using WoD.Sdk.Beta.Be.Testing.Architecture;

namespace WoD.Sdk.Beta.Be.Architecture.Tests.Naming;

/// <summary>
/// Entity rule over the core mono-lib: every entity it ships (the outbox and inbox rows, the webhook rows) ends with
/// <c>Entity</c> (entity convention § Type name). The core declares no concrete <c>DbContext</c> — consumers own
/// those — so there is no mapped-entity counterpart here.
/// </summary>
public sealed class EntityNamingTests : EntityNamingTestBase
{
    protected override IEnumerable<Assembly> Assemblies => [typeof(OutboxMessageEntity).Assembly];
}
