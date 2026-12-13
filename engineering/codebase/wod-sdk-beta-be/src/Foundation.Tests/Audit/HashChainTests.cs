using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Foundation.Audit;
using WoD.Sdk.Beta.Be.Foundation.Audit.Validators;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Audit;

/// <summary>Guards the hash chain end to end: a chain the sealer wrote validates, and every kind of edit to it is named at the first broken entry.</summary>
public sealed class HashChainTests
{
    private static (IHashChainSealer<AuditLine> Sealer, IHashChainValidator<AuditLine> Validator) Build()
    {
        var provider = new ServiceCollection().AddHashChain<AuditLine, AuditLineCanonicalizer>().BuildServiceProvider();
        return (provider.GetRequiredService<IHashChainSealer<AuditLine>>(), provider.GetRequiredService<IHashChainValidator<AuditLine>>());
    }

    private static List<AuditLine> SealedChain(IHashChainSealer<AuditLine> sealer, int length)
    {
        var chain = new List<AuditLine>();
        for (var i = 1; i <= length; i++)
        {
            var line = new AuditLine { Action = $"action-{i}" };
            sealer.Seal(line, chain.Count == 0 ? null : chain[^1]);
            chain.Add(line);
        }

        return chain;
    }

    [Fact]
    public void HashChain_ShouldVerifyASealedChain()
    {
        var (sealer, validator) = Build();
        var chain = SealedChain(sealer, 5);

        var result = validator.Validate(chain);

        result.IsIntact.Should().BeTrue();
        result.Reason.Should().Be(HashChainBreakReason.None);
        chain.Select(line => line.Sequence).Should().Equal(1, 2, 3, 4, 5);
        chain[0].PreviousHash.Should().BeEmpty();
        chain[3].PreviousHash.Should().Equal(chain[2].Hash);
        validator.Validate([]).IsIntact.Should().BeTrue("an empty chain has nothing to break");
    }

    [Theory]
    [InlineData("domain-field", HashChainBreakReason.HashMismatch)]
    [InlineData("stored-hash", HashChainBreakReason.HashMismatch)]
    [InlineData("previous-hash", HashChainBreakReason.BrokenLink)]
    [InlineData("removed-link", HashChainBreakReason.SequenceGap)]
    [InlineData("reordered", HashChainBreakReason.SequenceGap)]
    public void HashChain_ShouldRejectATamperedLink(string tamper, HashChainBreakReason expected)
    {
        var (sealer, validator) = Build();
        var chain = SealedChain(sealer, 5);
        switch (tamper)
        {
            case "domain-field":
                chain[2].Action = "rewritten";
                break;
            case "stored-hash":
                chain[2].Hash = [.. chain[2].Hash.Select(b => (byte)(b ^ 1))];
                break;
            case "previous-hash":
                chain[2].PreviousHash = [.. chain[2].PreviousHash.Select(b => (byte)(b ^ 1))];
                break;
            case "removed-link":
                chain.RemoveAt(2);
                break;
            case "reordered":
                (chain[1], chain[2]) = (chain[2], chain[1]);
                break;
        }

        var result = validator.Validate(chain);

        result.IsIntact.Should().BeFalse();
        result.Reason.Should().Be(expected);
        result.BrokenIndex.Should().Be(tamper == "reordered" ? 1 : 2, "the first broken entry is named");
    }

    private sealed class AuditLine : IHashChainedEntry
    {
        public long Sequence { get; set; }

        public byte[] PreviousHash { get; set; } = [];

        public byte[] Hash { get; set; } = [];

        public string Action { get; set; } = "";
    }

    private sealed class AuditLineCanonicalizer : IChainedEntryCanonicalizer<AuditLine>
    {
        public int SchemeVersion => 1;

        public void Write(AuditLine entry, ICanonicalPayloadBuilder builder) => builder.Append(entry.Action);
    }
}
