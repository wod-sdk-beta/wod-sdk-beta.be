using WoD.Sdk.Beta.Be.Data.Dapper.Repositories;
using WoD.Sdk.Beta.Be.Data.Specs;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>Which property types may carry which concurrency token.</summary>
public sealed class DapperTableMapperTests
{
    [Fact]
    public void Fits_ShouldRejectANullableXmin()
    {
        Assert.True(DapperTableMapper.Fits(ConcurrencyTokenKind.Xmin, typeof(uint)));
        Assert.False(DapperTableMapper.Fits(ConcurrencyTokenKind.Xmin, typeof(uint?)));
    }

    [Fact]
    public void Fits_ShouldAcceptACounterOfAnyIntegerType_NullableOrNot()
    {
        Assert.All([typeof(uint), typeof(int), typeof(long), typeof(uint?), typeof(int?), typeof(long?)],
            type => Assert.True(DapperTableMapper.Fits(ConcurrencyTokenKind.Counter, type), type.Name));
        Assert.All([typeof(short?), typeof(byte?), typeof(decimal?), typeof(string)],
            type => Assert.False(DapperTableMapper.Fits(ConcurrencyTokenKind.Counter, type), type.Name));
    }
}
