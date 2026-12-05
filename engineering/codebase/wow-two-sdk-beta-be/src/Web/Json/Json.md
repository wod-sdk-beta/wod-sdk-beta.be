# Web — Json

Controller JSON presets — `AddApiDefaults` registers no controllers, so these are the seam for the JSON wire contract.

- `AddJsonStringEnums(this IMvcBuilder)` — adds `JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false)`, leaving other options untouched.
- `AddControllersWithSdkJson(this IServiceCollection)` — `AddControllers()` plus the complete `JsonOptionsConstants.Default` wire preset.
- Enum values travel as camelCase strings; numeric input, undefined values and unknown flag bits fail.
- Under `AddControllersWithSdkJson`, an enum without `[Flags]` refuses comma-combined and numeric input in a body and in a route, query, form or header value; `[Flags]` enums bind as before. `AddJsonStringEnums` does not add this.
- Exception: enum dictionary keys in the short query or form form `?d[key]=value` still bind unchecked — `?d[sale,exchange]=x` returns 200 and `?d[99]=x` binds an undefined value. The `d[0].Key=` form returns 400.
- On a controller without `[ApiController]`, a rejected enum value arrives as null with an invalid `ModelState`; the action must check `ModelState`.
- `TimeSpan` values travel as ISO 8601 duration strings such as `P2DT1S`.
- Properties use camelCase; dictionary keys stay as written, since they carry data; null properties are omitted on write.
