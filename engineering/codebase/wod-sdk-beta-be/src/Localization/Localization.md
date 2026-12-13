# Localization

*Request-culture resolution, resx string localization, and human-friendly text/time phrasing.*

Namespace root: `WoD.Sdk.Beta.Be.Localization`. Built on the ASP.NET Core localization stack (shared framework) + Humanizer — no new dependencies.

## Surface

| Concern | Entry point |
|---|---|
| Request culture | `AddRequestLocalizationConventions(o => …)` + `app.UseRequestLocalizationConventions()` |
| Resx strings | `AddResxLocalization("Resources")` → inject `IStringLocalizer<T>` |
| Humanizing | `AddHumanizing()` → `IRelativeTimeFormatter`, `IHumanizedTextFormatter` (see `Formatters/formatters.md`) |

## Quickstart

```csharp
builder.Services
    .AddRequestLocalizationConventions(o =>
    {
        o.DefaultCulture = "en";
        o.SupportedCultures.Add("en");
        o.SupportedCultures.Add("uz");
        o.SupportedCultures.Add("ru");
    })
    .AddResxLocalization()   // .resx under /Resources
    .AddHumanizing();

var app = builder.Build();
app.UseRequestLocalizationConventions();   // early — before endpoints

app.MapGet("/greeting", (IStringLocalizer<Greetings> t) => t["Hello"].Value);
```

## Resolution order

Per request: `?culture=`/`?ui-culture=` query → culture cookie → `Accept-Language` header → `DefaultCulture`. Toggle any provider via the `Enable*Provider` flags. The resolved culture flows to `CultureInfo.CurrentCulture`/`CurrentUICulture`, so `IStringLocalizer`, `IRelativeTimeFormatter`, and `IHumanizedTextFormatter` all localize automatically.

## Message templates and plural rules

`MessageTemplateMapper.TryFormat(template, arguments, culture, out message)` fills `{Name}`, `{Name:format}` and ICU-style
plurals: `{Count, plural, =0 {none} one {# item} few {# items} many {# items} other {# items}}`.

- **Rules**: CLDR 49 cardinal rules from a checked-in table (`Plurals/CldrCardinalRules.cs`, copied from `common/supplemental/plurals.xml`
  at tag `release-49`; no ICU or OS data involved). The declared set is every language that file defines (228 locale codes: the
  European, Slavic, Baltic, Semitic, CJK, Turkic, Indic and Southeast Asian languages and the rest). Rules read the CLDR operands
  `n i v w f t` computed from the decimal value, scale included, so `1.0` and `1` differ (English: `1` is one, `1.0` is other) and
  French `0.5` and `1.5` are one. `PluralCategory(number, culture)` looks the culture up by full name (`pt-PT`), then by dropping
  subtags (`sr-Latn-RS` to `sr`), then by language.
- **Undeclared languages**: a language with no CLDR cardinal rule (the invariant culture, a made-up code) keeps the one/other rule:
  `i = 1 and v = 0` is `one`, everything else `other`. A category the template leaves out falls back to `other`.
- **`=N` branches** match by value (`1.0` matches `=1`) and win over categories.
- **`#`** is the number formatted in the culture. It is substituted in the text around a branch's placeholders after those
  placeholders have formatted, so `{Total:#,##0.00}` and a value that contains `#` are left alone, and a nested plural's `#` is its own number.
- **Not modelled**: compact-decimal exponents (`1c6`), which a `decimal` does not carry; ordinal rules.
- **Update**: replace the groups in `CldrCardinalRules.cs` from a newer `plurals.xml` and the sample table in
  `Foundation.Tests/Localization/CldrPluralSampleData.cs`; `PluralRuleTableTests` checks every CLDR sample of every locale.

## Roadmap (not yet built)

- ICU MessageFormat plurals/gender (needs a MessageFormat dependency) — for languages Humanizer's inflection doesn't cover.
- Portable-object (`.po`) / JSON resource providers as alternatives to `.resx`.

## See also

`Formatters/formatters.md`
