using System.Globalization;
using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Localization;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Localization;

/// <summary>CLDR cardinal plural categories by language: every sample CLDR lists, plus the cases that go wrong without real rules.</summary>
public sealed class PluralCategoryTests
{
    [Theory]
    [InlineData("en", "one other")]
    [InlineData("de", "one other")]
    [InlineData("fr", "one many other")]
    [InlineData("ru", "one few many other")]
    [InlineData("uk", "one few many other")]
    [InlineData("pl", "one few many other")]
    [InlineData("cs", "one few many other")]
    [InlineData("lt", "one few many other")]
    [InlineData("lv", "zero one other")]
    [InlineData("ro", "one few other")]
    [InlineData("ar", "zero one two few many other")]
    [InlineData("he", "one two other")]
    [InlineData("hr", "one few other")]
    [InlineData("sr", "one few other")]
    [InlineData("bs", "one few other")]
    [InlineData("sl", "one two few other")]
    [InlineData("ja", "other")]
    [InlineData("zh", "other")]
    [InlineData("ko", "other")]
    [InlineData("vi", "one other")]
    [InlineData("th", "other")]
    [InlineData("tr", "one other")]
    [InlineData("uz", "one other")]
    [InlineData("es", "one many other")]
    [InlineData("it", "one many other")]
    [InlineData("hi", "one other")]
    [InlineData("ga", "one two few many other")]
    [InlineData("cy", "zero one two few many other")]
    public void EverySampleCldrListsForALanguageMapsToItsCategory(string language, string categories)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        var failures = new List<string>();
        var seen = new SortedSet<string>(StringComparer.Ordinal);
        var integers = 0;
        var decimals = 0;

        foreach (var row in CldrPluralSampleData.Rows.Where(row => row.Locales.Split(' ').Contains(language)))
        {
            foreach (var (sample, isInteger) in Samples(row))
            {
                var actual = MessageTemplateMapper.PluralCategory(decimal.Parse(sample, CultureInfo.InvariantCulture), culture);
                seen.Add(row.Category);
                _ = isInteger ? integers++ : decimals++;
                if (actual != row.Category)
                    failures.Add($"{sample}: got {actual}, CLDR says {row.Category}");
            }
        }

        failures.Should().BeEmpty();
        seen.Should().BeEquivalentTo(categories.Split(' '));
        integers.Should().BeGreaterThan(0);
        decimals.Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData("0", "one")]
    [InlineData("1", "one")]
    [InlineData("0.5", "one")]
    [InlineData("1.5", "one")]
    [InlineData("1.99", "one")]
    [InlineData("2", "other")]
    [InlineData("2.5", "other")]
    [InlineData("1000000", "many")]
    [InlineData("2000000", "many")]
    [InlineData("1000001", "other")]
    public void FrenchCountsEverythingBelowTwoAsOne(string number, string expected)
        => Category(number, "fr").Should().Be(expected);

    [Theory]
    [InlineData("1", "one")]
    [InlineData("2", "few")]
    [InlineData("3", "few")]
    [InlineData("4", "few")]
    [InlineData("22", "few")]
    [InlineData("24", "few")]
    [InlineData("102", "few")]
    [InlineData("0", "many")]
    [InlineData("5", "many")]
    [InlineData("11", "many")]
    [InlineData("12", "many")]
    [InlineData("14", "many")]
    [InlineData("21", "many")]
    [InlineData("25", "many")]
    [InlineData("100", "many")]
    [InlineData("1.5", "other")]
    [InlineData("2.0", "other")]
    public void PolishHasFewForTwoToFourExceptTheTeens(string number, string expected)
        => Category(number, "pl").Should().Be(expected);

    [Theory]
    [InlineData("cs", "1", "one")]
    [InlineData("cs", "3", "few")]
    [InlineData("cs", "5", "other")]
    [InlineData("cs", "1.5", "many")]
    [InlineData("sk", "1.5", "many")]
    [InlineData("lt", "21", "one")]
    [InlineData("lt", "2", "few")]
    [InlineData("lt", "11", "other")]
    [InlineData("lt", "0.5", "many")]
    [InlineData("lv", "0", "zero")]
    [InlineData("lv", "11", "zero")]
    [InlineData("lv", "21", "one")]
    [InlineData("lv", "2", "other")]
    [InlineData("ro", "1", "one")]
    [InlineData("ro", "0", "few")]
    [InlineData("ro", "19", "few")]
    [InlineData("ro", "20", "other")]
    [InlineData("ro", "101", "few")]
    [InlineData("ar", "0", "zero")]
    [InlineData("ar", "2", "two")]
    [InlineData("ar", "3", "few")]
    [InlineData("ar", "11", "many")]
    [InlineData("ar", "100", "other")]
    [InlineData("ar", "103", "few")]
    [InlineData("he", "1", "one")]
    [InlineData("he", "2", "two")]
    [InlineData("he", "0.5", "one")]
    [InlineData("he", "3", "other")]
    [InlineData("hr", "21", "one")]
    [InlineData("hr", "11", "other")]
    [InlineData("hr", "3", "few")]
    [InlineData("hr", "13", "other")]
    [InlineData("hr", "1.1", "one")]
    [InlineData("hr", "0.2", "few")]
    [InlineData("sr", "21", "one")]
    [InlineData("bs", "22", "few")]
    public void SlavicBalticSemiticAndBalkanLanguagesFollowTheirOwnRules(string language, string number, string expected)
        => Category(number, language).Should().Be(expected);

    [Theory]
    [InlineData("ja")]
    [InlineData("zh")]
    [InlineData("ko")]
    [InlineData("id")]
    [InlineData("th")]
    public void LanguagesWithoutPluralFormsAlwaysSayOther(string language)
    {
        foreach (var number in new[] { "0", "1", "2", "1.5", "100" })
            Category(number, language).Should().Be("other");
    }

    [Theory]
    [InlineData("en", "1", "one")]
    [InlineData("en", "1.0", "other")]
    [InlineData("en", "0", "other")]
    [InlineData("en", "2", "other")]
    [InlineData("de", "1", "one")]
    [InlineData("ru", "21", "one")]
    [InlineData("ru", "11", "many")]
    [InlineData("ru", "1.5", "other")]
    [InlineData("uk", "3", "few")]
    [InlineData("pt-BR", "0", "one")]
    [InlineData("pt-PT", "0", "other")]
    [InlineData("pt-PT", "1", "one")]
    [InlineData("ru-RU", "2", "few")]
    [InlineData("pl-PL", "5", "many")]
    [InlineData("sr-Latn-RS", "21", "one")]
    [InlineData("zh-Hant-TW", "1", "other")]
    public void RegionAndScriptVariantsUseTheirLanguageRules(string culture, string number, string expected)
        => Category(number, culture).Should().Be(expected);

    [Fact]
    public void ALanguageWithoutADeclaredRuleKeepsOneAndOther()
    {
        var invariant = CultureInfo.InvariantCulture;

        MessageTemplateMapper.PluralCategory(1m, invariant).Should().Be("one");
        MessageTemplateMapper.PluralCategory(2m, invariant).Should().Be("other");
        MessageTemplateMapper.PluralCategory(0m, invariant).Should().Be("other");
        MessageTemplateMapper.PluralCategory(1.5m, invariant).Should().Be("other");
        MessageTemplateMapper.PluralCategory(-1m, invariant).Should().Be("one");
    }

    [Fact]
    public void ANegativeNumberFollowsItsAbsoluteValue()
    {
        MessageTemplateMapper.PluralCategory(-22m, CultureInfo.GetCultureInfo("pl")).Should().Be("few");
        MessageTemplateMapper.PluralCategory(-1.5m, CultureInfo.GetCultureInfo("fr")).Should().Be("one");
    }

    [Fact]
    public void ANullCultureIsRefused()
    {
        var act = () => MessageTemplateMapper.PluralCategory(1m, null!);

        act.Should().Throw<ArgumentNullException>();
    }

    private static string Category(string number, string culture)
        => MessageTemplateMapper.PluralCategory(decimal.Parse(number, CultureInfo.InvariantCulture), CultureInfo.GetCultureInfo(culture));

    private static IEnumerable<(string Sample, bool IsInteger)> Samples((string Locales, string Category, string Integers, string Decimals) row)
    {
        foreach (var sample in row.Integers.Split(", ", StringSplitOptions.RemoveEmptyEntries))
            yield return (sample, true);

        foreach (var sample in row.Decimals.Split(", ", StringSplitOptions.RemoveEmptyEntries))
            yield return (sample, false);
    }
}
