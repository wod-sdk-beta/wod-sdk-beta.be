using System.Collections.Frozen;
using System.Globalization;

namespace WoD.Sdk.Beta.Be.Localization;

/// <summary>
/// The operands CLDR plural rules read, computed from a decimal: <c>n</c> the absolute value, <c>i</c> its integer digits,
/// <c>v</c> the count of visible fraction digits (the decimal's scale, so <c>1.50</c> has 2), <c>w</c> the same without
/// trailing zeros, <c>f</c> the visible fraction digits as an integer and <c>t</c> the same without trailing zeros. The
/// exponent operands <c>e</c> and <c>c</c> are 0, since a decimal carries no compact exponent.
/// </summary>
/// <param name="N">The absolute value.</param>
/// <param name="I">The integer digits.</param>
/// <param name="V">The visible fraction digit count.</param>
/// <param name="W">The fraction digit count without trailing zeros.</param>
/// <param name="F">The visible fraction digits as an integer.</param>
/// <param name="T">The fraction digits without trailing zeros as an integer.</param>
internal readonly record struct PluralOperands(decimal N, decimal I, int V, int W, decimal F, decimal T)
{
    private static readonly decimal[] PowersOfTen = BuildPowers();

    /// <summary>Computes the operands of <paramref name="number"/>.</summary>
    /// <param name="number">The number; its sign is dropped and its scale is kept.</param>
    /// <returns>The operands.</returns>
    public static PluralOperands From(decimal number)
    {
        var n = Math.Abs(number);
        var scale = (decimal.GetBits(n)[3] >> 16) & 0xFF;
        var integer = decimal.Truncate(n);
        var fraction = (n - integer) * PowersOfTen[scale];
        var trimmed = fraction;
        var width = scale;
        while (width > 0 && trimmed % 10 == 0)
        {
            trimmed /= 10;
            width--;
        }

        return new PluralOperands(n, integer, scale, width, fraction, trimmed);
    }

    /// <summary>Gets the value of a CLDR operand letter.</summary>
    /// <param name="operand">One of <c>n i v w f t e c</c>.</param>
    /// <returns>The operand's value.</returns>
    public decimal Get(char operand) => operand switch
    {
        'n' => N,
        'i' => I,
        'v' => V,
        'w' => W,
        'f' => F,
        't' => T,
        _ => 0,
    };

    private static decimal[] BuildPowers()
    {
        var powers = new decimal[29];
        powers[0] = 1;
        for (var index = 1; index < powers.Length; index++)
            powers[index] = powers[index - 1] * 10;

        return powers;
    }
}

/// <summary>
/// Maps a number to its CLDR cardinal plural category from the checked-in <see cref="CldrCardinalRules"/>. A locale is looked
/// up by its full name, then with each trailing subtag dropped (<c>sr-Latn-RS</c>, <c>sr-Latn</c>, <c>sr</c>), then by its ISO
/// language code; a language the table does not declare keeps the one/other rule (<c>i = 1 and v = 0</c> is one).
/// </summary>
internal static class PluralRules
{
    private const string Other = "other";
    private static readonly FrozenDictionary<string, Rule[]> ByLocale = Build();

    /// <summary>Gets a value indicating whether the table declares <paramref name="locale"/> (CLDR code, <c>-</c> or <c>_</c>).</summary>
    /// <param name="locale">The locale code.</param>
    /// <returns><see langword="true"/> when a rule group names the locale or one of its parents.</returns>
    public static bool IsDeclared(string locale) => Find(locale) is not null;

    /// <summary>The cardinal category of <paramref name="number"/> for a locale code.</summary>
    /// <param name="number">The number.</param>
    /// <param name="locale">The locale code, e.g. <c>ru</c> or <c>pt-PT</c>.</param>
    /// <returns><c>zero</c>, <c>one</c>, <c>two</c>, <c>few</c>, <c>many</c> or <c>other</c>.</returns>
    public static string Category(decimal number, string locale) => Evaluate(PluralOperands.From(number), Find(locale));

    /// <summary>The cardinal category of <paramref name="number"/> for a culture.</summary>
    /// <param name="number">The number.</param>
    /// <param name="culture">The culture whose language decides the rule.</param>
    /// <returns><c>zero</c>, <c>one</c>, <c>two</c>, <c>few</c>, <c>many</c> or <c>other</c>.</returns>
    public static string Category(decimal number, CultureInfo culture)
        => Evaluate(PluralOperands.From(number), Find(culture.Name) ?? Find(culture.TwoLetterISOLanguageName));

    private static string Evaluate(PluralOperands operands, Rule[]? rules)
    {
        if (rules is null)
            return operands is { I: 1, V: 0 } ? "one" : Other;

        foreach (var rule in rules)
        {
            if (rule.Matches(operands))
                return rule.Category;
        }

        return Other;
    }

    private static Rule[]? Find(string locale)
    {
        var name = locale.Replace('-', '_');
        while (name.Length > 0)
        {
            if (ByLocale.TryGetValue(name, out var rules))
                return rules;

            var cut = name.LastIndexOf('_');
            name = cut < 0 ? string.Empty : name[..cut];
        }

        return null;
    }

    private static FrozenDictionary<string, Rule[]> Build()
    {
        var map = new Dictionary<string, Rule[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (locales, rules) in CldrCardinalRules.Groups)
        {
            var compiled = rules.Select(rule => Compile(rule.Category, rule.Condition)).ToArray();
            foreach (var locale in locales.Split(' '))
                map[locale] = compiled;
        }

        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static Rule Compile(string category, string condition)
        => new(category, [.. condition.Split(" or ").Select(conjunction => conjunction.Split(" and ").Select(ParseRelation).ToArray())]);

    private static Relation ParseRelation(string text)
    {
        var negated = text.Contains("!=", StringComparison.Ordinal);
        var at = text.IndexOf(negated ? "!=" : "=", StringComparison.Ordinal);
        var left = text[..at].Trim();
        var modulus = 0m;
        var percent = left.IndexOf('%', StringComparison.Ordinal);
        if (percent >= 0)
        {
            modulus = decimal.Parse(left[(percent + 1)..].Trim(), CultureInfo.InvariantCulture);
            left = left[..percent].Trim();
        }

        var intervals = text[(at + (negated ? 2 : 1))..].Split(',').Select(item =>
        {
            var token = item.Trim();
            var dots = token.IndexOf("..", StringComparison.Ordinal);
            if (dots < 0)
            {
                var single = decimal.Parse(token, CultureInfo.InvariantCulture);
                return new Interval(single, single, false);
            }

            return new Interval(decimal.Parse(token[..dots], CultureInfo.InvariantCulture), decimal.Parse(token[(dots + 2)..], CultureInfo.InvariantCulture), true);
        }).ToArray();

        return new Relation(left[0], modulus, negated, intervals);
    }

    private readonly record struct Interval(decimal Low, decimal High, bool IsRange)
    {
        public bool Contains(decimal value)
            => IsRange ? value == decimal.Truncate(value) && value >= Low && value <= High : value == Low;
    }

    private sealed record Relation(char Operand, decimal Modulus, bool Negated, Interval[] Intervals)
    {
        public bool Matches(PluralOperands operands)
        {
            var value = operands.Get(Operand);
            if (Modulus != 0)
                value %= Modulus;

            var hit = Intervals.Any(interval => interval.Contains(value));
            return hit != Negated;
        }
    }

    private sealed record Rule(string Category, Relation[][] Alternatives)
    {
        public bool Matches(PluralOperands operands)
        {
            foreach (var alternative in Alternatives)
            {
                if (alternative.All(relation => relation.Matches(operands)))
                    return true;
            }

            return false;
        }
    }
}
