using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.ML.Tokenizers;
using WoD.Sdk.Beta.Be.Ai.Tokenizers;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Ai;

/// <summary>The tiktoken counter: real encodings from the data packages, built on first use, one model per container.</summary>
public sealed class TiktokenTokenCounterTests
{
    private const string Sample = "The quick brown fox jumps over the lazy dog. Привет, мир! 日本語のテキスト 🙂 1234567890 and some_snake_case + CamelCase.";

    [Theory]
    [InlineData("gpt-4o", "o200k_base")]
    [InlineData("gpt-4", "cl100k_base")]
    public void CountsTheTokensTheEncodingOfTheModelCounts(string model, string encoding)
    {
        var expected = TiktokenTokenizer.CreateForEncoding(encoding).CountTokens(Sample);
        using var provider = new ServiceCollection().AddTiktokenTokenCounter(model).BuildServiceProvider();

        var counted = provider.GetRequiredService<ITokenCounter>().Count(Sample);

        counted.Should().Be(expected);
        counted.Should().BeGreaterThan(10);
    }

    [Fact]
    public void TheTwoEncodingsCountTheSampleDifferentlySoTheModelMatters()
    {
        TiktokenTokenizer.CreateForEncoding("o200k_base").CountTokens(Sample)
            .Should().NotBe(TiktokenTokenizer.CreateForEncoding("cl100k_base").CountTokens(Sample));
    }

    [Fact]
    public void ABadModelNameFailsAtFirstUseWithAMessageThatNamesTheModel()
    {
        var services = new ServiceCollection();
        var register = () => services.AddTiktokenTokenCounter("no-such-model");
        register.Should().NotThrow("the tokenizer is built when the counter is first resolved, not at registration");
        using var provider = services.BuildServiceProvider();

        var resolve = () => provider.GetRequiredService<ITokenCounter>();

        resolve.Should().Throw<InvalidOperationException>().WithMessage("*no-such-model*");
    }

    [Fact]
    public void TheCounterIsOneSingletonBuiltOnce()
    {
        using var provider = new ServiceCollection().AddTiktokenTokenCounter("gpt-4o").BuildServiceProvider();

        provider.GetRequiredService<ITokenCounter>().Should().BeSameAs(provider.GetRequiredService<ITokenCounter>());
    }

    [Fact]
    public void RegisteringTheSameModelAgainIsANoOp()
    {
        var services = new ServiceCollection().AddTiktokenTokenCounter("gpt-4o").AddTiktokenTokenCounter("gpt-4o");

        services.Count(descriptor => descriptor.ServiceType == typeof(ITokenCounter)).Should().Be(1);
    }

    [Fact]
    public void RegisteringAnotherModelIsRefusedWithAMessageThatNamesBothModels()
    {
        var services = new ServiceCollection().AddTiktokenTokenCounter("gpt-4o");

        var second = () => services.AddTiktokenTokenCounter("gpt-4");

        second.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("\"gpt-4\"").And.Contain("\"gpt-4o\"");
        services.Count(descriptor => descriptor.ServiceType == typeof(ITokenCounter)).Should().Be(1);
    }

    [Fact]
    public void ARegistrationWithoutAModelOrWithoutTextIsRefused()
    {
        var noModel = () => new ServiceCollection().AddTiktokenTokenCounter(" ");
        noModel.Should().Throw<ArgumentException>();
        var counter = new TiktokenTokenCounter(TiktokenTokenizer.CreateForModel("gpt-4o"));
        counter.Count(string.Empty).Should().Be(0);
        var noText = () => counter.Count(null!);
        noText.Should().Throw<ArgumentNullException>();
    }
}
