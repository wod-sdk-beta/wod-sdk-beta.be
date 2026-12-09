using System.Reflection;

namespace WoW.Two.Sdk.Beta.Be.Foundation.Options;

/// <summary>Copies the set members of a settings record onto the same-named members of an options record.</summary>
/// <remarks>
///   - the property pairs are found once per type pair and cached; every build only reads and writes them
///   - a member is set when its value is not null, with <c>Nullable&lt;T&gt;</c> unwrapped for a value type
///   - a collection or complex member is assigned whole, never merged
///   - a settings member with no settable, assignable member of the same name on the options is reported, never skipped
/// </remarks>
/// <typeparam name="TOptions">The options record the overlay writes to.</typeparam>
/// <typeparam name="TSettings">The settings record the overlay reads from.</typeparam>
internal static class SettingsOverlayMapper<TOptions, TSettings>
    where TOptions : class
    where TSettings : class
{
    private static readonly Plan Current = Plan.Of(typeof(TSettings), typeof(TOptions));

    /// <summary>Throws when a settings member has no same-named, settable, assignable options member, naming every such member.</summary>
    /// <exception cref="InvalidOperationException">One or more settings members cannot overlay the options.</exception>
    public static void EnsureMatched()
    {
        if (Current.Unmatched.Length == 0)
            return;

        throw new InvalidOperationException(
            $"{typeof(TSettings).Name} has members with no settable, assignable member of the same name on {typeof(TOptions).Name}: "
            + $"{string.Join(", ", Current.Unmatched)}. Rename them, give {typeof(TOptions).Name} a matching member, or drop them from {typeof(TSettings).Name}.");
    }

    /// <summary>Copies every non-null settings member onto the options member of the same name.</summary>
    /// <param name="settings">The settings record read from.</param>
    /// <param name="options">The options record written to.</param>
    public static void Apply(TSettings settings, TOptions options)
    {
        foreach ((PropertyInfo source, PropertyInfo target) in Current.Pairs)
        {
            if (source.GetValue(settings) is { } value)
                target.SetValue(options, value);
        }
    }

    /// <summary>The pairs one type pair overlays, and the settings members that found no partner.</summary>
    /// <param name="Pairs">The settings member and the options member it overlays, per matched name.</param>
    /// <param name="Unmatched">The names of the settings members with no partner.</param>
    private sealed record Plan((PropertyInfo Source, PropertyInfo Target)[] Pairs, string[] Unmatched)
    {
        /// <summary>Matches the public members of <paramref name="settings"/> to those of <paramref name="options"/> by name.</summary>
        /// <param name="settings">The settings record type.</param>
        /// <param name="options">The options record type.</param>
        public static Plan Of(Type settings, Type options)
        {
            var targets = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
            foreach (PropertyInfo property in options.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length == 0)
                    targets.TryAdd(property.Name, property);
            }

            var pairs = new List<(PropertyInfo Source, PropertyInfo Target)>();
            var unmatched = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (PropertyInfo source in settings.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (source.GetIndexParameters().Length != 0 || source.GetMethod is not { IsPublic: true } || !seen.Add(source.Name))
                    continue;

                Type carried = Nullable.GetUnderlyingType(source.PropertyType) ?? source.PropertyType;
                if (targets.TryGetValue(source.Name, out PropertyInfo? target)
                    && target.SetMethod is { IsPublic: true }
                    && target.PropertyType.IsAssignableFrom(carried))
                {
                    pairs.Add((source, target));
                }
                else
                {
                    unmatched.Add(source.Name);
                }
            }

            return new Plan([.. pairs], [.. unmatched]);
        }
    }
}
