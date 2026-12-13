using System.Globalization;
using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Localization;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Localization;

/// <summary>The checked-in CLDR table: every sample CLDR lists for every locale, the declared set, and the operands from a decimal.</summary>
public sealed class PluralRuleTableTests
{
    [Fact]
    public void EverySampleCldrListsForEveryLocaleMapsToItsCategory()
    {
        var failures = new List<string>();
        var locales = new HashSet<string>(StringComparer.Ordinal);
        var samples = 0;

        foreach (var row in CldrPluralSampleData.Rows)
        {
            foreach (var locale in row.Locales.Split(' '))
            {
                locales.Add(locale);
                foreach (var sample in row.Integers.Split(", ", StringSplitOptions.RemoveEmptyEntries).Concat(row.Decimals.Split(", ", StringSplitOptions.RemoveEmptyEntries)))
                {
                    samples++;
                    var actual = PluralRules.Category(decimal.Parse(sample, CultureInfo.InvariantCulture), locale);
                    if (actual != row.Category)
                        failures.Add($"{locale} {sample}: got {actual}, CLDR says {row.Category}");
                }
            }
        }

        failures.Should().BeEmpty();
        locales.Should().HaveCountGreaterThan(200);
        samples.Should().BeGreaterThan(5000);
        locales.Should().BeEquivalentTo(CldrCardinalRules.Groups.SelectMany(group => group.Locales.Split(' ')));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("de")]
    [InlineData("ru")]
    [InlineData("uk")]
    [InlineData("be")]
    [InlineData("pl")]
    [InlineData("cs")]
    [InlineData("sk")]
    [InlineData("sl")]
    [InlineData("hr")]
    [InlineData("sr")]
    [InlineData("bs")]
    [InlineData("lt")]
    [InlineData("lv")]
    [InlineData("ro")]
    [InlineData("ar")]
    [InlineData("he")]
    [InlineData("ja")]
    [InlineData("zh")]
    [InlineData("ko")]
    [InlineData("tr")]
    [InlineData("az")]
    [InlineData("uz")]
    [InlineData("kk")]
    [InlineData("hi")]
    [InlineData("bn")]
    [InlineData("vi")]
    [InlineData("th")]
    [InlineData("id")]
    [InlineData("ms")]
    [InlineData("fil")]
    [InlineData("sr-Latn-RS")]
    [InlineData("pt_PT")]
    public void TheDeclaredSetCoversTheEuropeanSlavicBalticSemiticCjkTurkicIndicAndSoutheastAsianLanguages(string locale)
        => PluralRules.IsDeclared(locale).Should().BeTrue();

    [Theory]
    [InlineData("")]
    [InlineData("xx")]
    [InlineData("zzz")]
    [InlineData("iv")]
    public void AnUndeclaredLanguageIsNotInTheTableAndKeepsOneAndOther(string locale)
    {
        PluralRules.IsDeclared(locale).Should().BeFalse();
        PluralRules.Category(1m, locale).Should().Be("one");
        PluralRules.Category(2m, locale).Should().Be("other");
        PluralRules.Category(1.0m, locale).Should().Be("other");
        PluralRules.Category(0m, locale).Should().Be("other");
    }

    [Theory]
    [InlineData("1.50", "1.5", 1, 2, 1, 50, 5)]
    [InlineData("1.0", "1", 1, 1, 0, 0, 0)]
    [InlineData("0.5", "0.5", 0, 1, 1, 5, 5)]
    [InlineData("-3.25", "3.25", 3, 2, 2, 25, 25)]
    [InlineData("100", "100", 100, 0, 0, 0, 0)]
    [InlineData("0.05", "0.05", 0, 2, 2, 5, 5)]
    [InlineData("12.340", "12.34", 12, 3, 2, 340, 34)]
    [InlineData("0", "0", 0, 0, 0, 0, 0)]
    [InlineData("0.00", "0", 0, 2, 0, 0, 0)]
    public void OperandsComeFromTheDecimalValueAndItsScale(string text, string n, int i, int v, int w, int f, int t)
    {
        var operands = PluralOperands.From(decimal.Parse(text, CultureInfo.InvariantCulture));

        operands.N.Should().Be(decimal.Parse(n, CultureInfo.InvariantCulture));
        operands.I.Should().Be(i);
        operands.V.Should().Be(v);
        operands.W.Should().Be(w);
        operands.F.Should().Be(f);
        operands.T.Should().Be(t);
    }

    [Fact]
    public void OperandsHoldAtTheLimitsOfTheDecimalType()
    {
        var smallest = PluralOperands.From(0.0000000000000000000000000001m);
        var largest = PluralOperands.From(decimal.MaxValue);

        smallest.V.Should().Be(28);
        smallest.F.Should().Be(1);
        smallest.W.Should().Be(28);
        largest.I.Should().Be(decimal.MaxValue);
        largest.V.Should().Be(0);
        PluralRules.Category(decimal.MinValue, "ru").Should().NotBeNullOrEmpty();
    }
}
