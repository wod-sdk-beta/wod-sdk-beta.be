using WoD.Sdk.Beta.Be.Data.Dapper.Repositories;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>A range insert splits into statements under the row and the bound-parameter limits.</summary>
public sealed class DapperInsertBatcherTests
{
    [Fact]
    public void Chunk_ShouldSplitByRowAndParameterLimits()
    {
        var narrow = DapperInsertBatcher.Chunk(7000, 10).ToList();
        Assert.Equal(7, narrow.Count);
        Assert.All(narrow, chunk => Assert.Equal(1000, chunk.Count));

        var wide = DapperInsertBatcher.Chunk(2000, 100).ToList();
        Assert.Equal([655, 655, 655, 35], wide.Select(chunk => chunk.Count));
        Assert.Equal([0, 655, 1310, 1965], wide.Select(chunk => chunk.Offset));
        Assert.All(wide, chunk => Assert.True(chunk.Count * 100 <= 65_535));

        Assert.Empty(DapperInsertBatcher.Chunk(0, 10));
        Assert.Equal([(0, 1)], DapperInsertBatcher.Chunk(1, 70_000).Select(chunk => (chunk.Offset, chunk.Count)));
    }

    [Fact]
    public void InsertBatch_ShouldSplitAt65535Parameters()
    {
        // 255 columns: 257 rows bind exactly 65,535 parameters, the most one statement may carry, so the batch lands on the limit.
        var onTheLimit = DapperInsertBatcher.Chunk(600, 255).ToList();
        Assert.Equal([257, 257, 86], onTheLimit.Select(chunk => chunk.Count));
        Assert.Equal(65_535, onTheLimit[0].Count * 255);
        Assert.Equal(65_535, DapperInsertBatcher.ValueRows(257, 255).Count(character => character == '@'));

        // 128 columns: 512 rows would bind 65,536, one past the limit, so a statement stops at 511.
        var onePast = DapperInsertBatcher.Chunk(1000, 128).ToList();
        Assert.Equal([511, 489], onePast.Select(chunk => chunk.Count));
        Assert.Equal(65_408, onePast[0].Count * 128);
        Assert.Equal(65_536, 512 * 128);

        // Below the parameter limit the row cap rules: 65 columns would fit 1,008 rows, a statement still takes 1,000.
        Assert.Equal([1000, 8], DapperInsertBatcher.Chunk(1008, 65).Select(chunk => chunk.Count));
    }
}
