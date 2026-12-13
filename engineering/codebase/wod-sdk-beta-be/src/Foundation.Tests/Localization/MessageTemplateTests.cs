using System.Globalization;
using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Localization;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Localization;

/// <summary>Plural templates: the number mark, nested placeholders, exact matches, and the way the identity OTP formatter calls the mapper.</summary>
public sealed class MessageTemplateTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr");
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl");
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru");

    // The built-in wording of identity's OtpMessageTemplateConstants (en and ru "text").
    private const string OtpEnglish = "{code} is your {app} verification code. It expires in {minutes, plural, one {# minute} other {# minutes}}. Do not share it with anyone.";
    private const string OtpRussian = "{code} — ваш код подтверждения {app}. Код действует {minutes, plural, one {# минуту} few {# минуты} many {# минут} other {# минуты}}. Никому его не сообщайте.";

    [Fact]
    public void ThePoundSignTakesTheNumberAfterNestedPlaceholdersFormat()
    {
        const string template = "{Count, plural, other {# items, total {Total:#,##0.00}}}";

        Format(template, English, ("Count", 3), ("Total", 1234.5m)).Should().Be("3 items, total 1,234.50");
    }

    [Fact]
    public void ThePoundSignInANestedValueIsNeverTouched()
    {
        const string template = "{Count, plural, other {# for {Name}}}";

        Format(template, English, ("Count", 2), ("Name", "Item #5")).Should().Be("2 for Item #5");
    }

    [Fact]
    public void ANestedPluralKeepsItsOwnNumberForItsPoundSign()
    {
        const string template = "{A, plural, other {# a and {B, plural, one {# b} other {# bs}}}}";

        Format(template, English, ("A", 3), ("B", 1)).Should().Be("3 a and 1 b");
        Format(template, English, ("A", 3), ("B", 7)).Should().Be("3 a and 7 bs");
    }

    [Fact]
    public void APoundSignOutsideAPluralBranchStaysAsWritten()
        => Format("Issue #5 is {State}", English, ("State", "open")).Should().Be("Issue #5 is open");

    [Theory]
    [InlineData("0.5", "0,5 jour")]
    [InlineData("1.5", "1,5 jour")]
    [InlineData("0", "0 jour")]
    [InlineData("1", "1 jour")]
    [InlineData("2", "2 jours")]
    [InlineData("2.5", "2,5 jours")]
    public void FrenchTemplatesSayOneForAnythingBelowTwo(string days, string expected)
        => Format("{n, plural, one {# jour} other {# jours}}", French, ("n", decimal.Parse(days, CultureInfo.InvariantCulture))).Should().Be(expected);

    [Theory]
    [InlineData(1, "1 plik")]
    [InlineData(2, "2 pliki")]
    [InlineData(5, "5 plików")]
    [InlineData(12, "12 plików")]
    [InlineData(22, "22 pliki")]
    public void PolishTemplatesUseFewAndMany(int count, string expected)
        => Format("{n, plural, one {# plik} few {# pliki} many {# plików} other {# pliku}}", Polish, ("n", count)).Should().Be(expected);

    [Fact]
    public void AMissingCategoryFallsBackToOther()
    {
        Format("{n, plural, one {a} other {b}}", Russian, ("n", 3)).Should().Be("b");
        Format("{n, plural, other {x}}", Polish, ("n", 5)).Should().Be("x");
    }

    [Fact]
    public void AnExactBranchMatchesByValueNotByScale()
    {
        const string template = "{n, plural, =0 {none} =1 {exactly one} one {# thing} other {# things}}";

        Format(template, English, ("n", 1m)).Should().Be("exactly one");
        Format(template, English, ("n", 1.0m)).Should().Be("exactly one");
        Format(template, English, ("n", 0.0m)).Should().Be("none");
        Format(template, English, ("n", 2)).Should().Be("2 things");
    }

    [Theory]
    [InlineData(1, "1 minute")]
    [InlineData(5, "5 minutes")]
    public void TheIdentityOtpEnglishTemplateRendersThroughTheMapper(int minutes, string expected)
    {
        var arguments = OtpArguments(minutes);

        MessageTemplateMapper.TryFormat(OtpEnglish, arguments, English, out var message).Should().BeTrue();

        message.Should().Be($"123456 is your Acme verification code. It expires in {expected}. Do not share it with anyone.");
    }

    [Theory]
    [InlineData(1, "1 минуту")]
    [InlineData(2, "2 минуты")]
    [InlineData(5, "5 минут")]
    [InlineData(11, "11 минут")]
    [InlineData(21, "21 минуту")]
    [InlineData(22, "22 минуты")]
    public void TheIdentityOtpRussianTemplateRendersThroughTheMapper(int minutes, string expected)
    {
        MessageTemplateMapper.TryFormat(OtpRussian, OtpArguments(minutes), Russian, out var message).Should().BeTrue();

        message.Should().Be($"123456 — ваш код подтверждения Acme. Код действует {expected}. Никому его не сообщайте.");
    }

    [Fact]
    public void TheMapperKeepsTheShapeIdentityCompilesAgainst()
    {
        // identity's OtpMessageFormatter passes a Dictionary<string, object?> as the arguments and reads the message from `out`.
        Dictionary<string, object?> arguments = new(StringComparer.Ordinal) { ["minutes"] = (int)Math.Ceiling(TimeSpan.FromSeconds(61).TotalMinutes) };
        string category = MessageTemplateMapper.PluralCategory(2m, English);
        bool ok = MessageTemplateMapper.TryFormat("{minutes}", arguments, English, out string? message);

        category.Should().Be("other");
        ok.Should().BeTrue();
        message.Should().Be("2");
    }

    [Fact]
    public void AMissingArgumentOrANonNumericPluralValueIsRefused()
    {
        MessageTemplateMapper.TryFormat("{n, plural, other {#}}", new Dictionary<string, object?>(), English, out _).Should().BeFalse();
        MessageTemplateMapper.TryFormat("{n, plural, other {#}}", new Dictionary<string, object?> { ["n"] = "many" }, English, out _).Should().BeFalse();
        MessageTemplateMapper.TryFormat("{n, plural, one {#}}", new Dictionary<string, object?> { ["n"] = 5 }, English, out _).Should().BeFalse();
    }

    private static Dictionary<string, object?> OtpArguments(int minutes)
        => new(StringComparer.Ordinal) { ["code"] = "123456", ["minutes"] = minutes, ["app"] = "Acme", ["purpose"] = "login" };

    private static string Format(string template, CultureInfo culture, params (string Name, object? Value)[] values)
    {
        var arguments = values.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal);
        MessageTemplateMapper.TryFormat(template, arguments, culture, out var message).Should().BeTrue();
        return message!;
    }
}
