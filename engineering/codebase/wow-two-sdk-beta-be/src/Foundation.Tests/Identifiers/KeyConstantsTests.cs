using System.Text.RegularExpressions;
using WoW.Two.Sdk.Beta.Be.Foundation.Guards;
using WoW.Two.Sdk.Beta.Be.Foundation.Identifiers;
using Ardalis.GuardClauses;
using Xunit;

namespace WoW.Two.Sdk.Beta.Be.Foundation.Tests.Identifiers;

public sealed class KeyConstantsTests
{
    [Theory]
    [InlineData("key_x", true)]
    [InlineData("key", true)]
    [InlineData("key\n", false)]
    [InlineData("key_x\n", false)]
    [InlineData("\nkey", false)]
    [InlineData("key__x", false)]
    public void SnakeCasePattern_AnchorsTheWholeString(string value, bool expected)
    {
        Assert.Equal(expected, Regex.IsMatch(value, KeyConstants.SnakeCasePattern, RegexOptions.CultureInvariant));
    }

    [Theory]
    [InlineData("key-x", true)]
    [InlineData("key", true)]
    [InlineData("key\n", false)]
    [InlineData("key-x\n", false)]
    [InlineData("key--x", false)]
    public void KebabCasePattern_AnchorsTheWholeString(string value, bool expected)
    {
        Assert.Equal(expected, Regex.IsMatch(value, KeyConstants.KebabCasePattern, RegexOptions.CultureInvariant));
    }

    [Theory]
    [InlineData("key\n")]
    [InlineData("key-x\n")]
    public void NotSlug_RefusesTrailingNewline(string value)
    {
        Assert.Throws<ArgumentException>(() => Guard.Against.NotSlug(value, "value"));
    }

    [Fact]
    public void NotSlug_AcceptsKebabKey()
    {
        Assert.Equal("key-x", Guard.Against.NotSlug("key-x", "value"));
    }
}
