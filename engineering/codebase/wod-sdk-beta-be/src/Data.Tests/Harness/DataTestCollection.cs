using Microsoft.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Harness;

/// <summary>The collection sharing one <see cref="DataTestDb"/> container across every test class in this suite.</summary>
[CollectionDefinition(Name)]
public sealed class DataTestCollection : ICollectionFixture<DataTestDb>
{
    /// <summary>Holds the collection name test classes attach to.</summary>
    public const string Name = "data";
}
