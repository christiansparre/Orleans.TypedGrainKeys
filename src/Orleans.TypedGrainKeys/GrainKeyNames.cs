using System.Reflection;

namespace Orleans;

/// <summary>
/// Reads the grain key names that assemblies list with <see cref="GrainKeyNameAttribute"/>, to check at runtime that no
/// two keys share a name. The analyzer already checks every assembly a project references when it builds; use this for
/// assemblies it can't see, such as ones loaded at runtime or deployed separately into the same cluster.
/// </summary>
/// <remarks>
/// Only reads assembly attributes, so it doesn't scan or load the assemblies' types.
/// Call it from a unit test, or at startup with the assemblies that are deployed together.
/// </remarks>
public static class GrainKeyNames
{
    /// <summary>The grain key names listed by <paramref name="assemblies"/>, without duplicate entries for the same key.</summary>
    public static IReadOnlyList<GrainKeyNameAttribute> GetNames(params IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);

        return assemblies
            .Distinct()
            .SelectMany(assembly => assembly.GetCustomAttributes<GrainKeyNameAttribute>())
            .DistinctBy(attribute => (attribute.Name, attribute.KeyType))
            .ToList();
    }

    /// <summary>Throws if two keys listed by <paramref name="assemblies"/> share a name.</summary>
    /// <exception cref="InvalidOperationException">Two or more keys share a name. The message lists every duplicate.</exception>
    public static void EnsureUnique(params IEnumerable<Assembly> assemblies)
    {
        var duplicates = GetNames(assemblies)
            .GroupBy(attribute => attribute.Name, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => $"'{group.Key}' is used by {string.Join(", ", group.Select(a => $"'{a.KeyType.FullName}' ({a.KeyType.Assembly.GetName().Name})").Order(StringComparer.Ordinal))}")
            .Order(StringComparer.Ordinal)
            .ToList();

        if (duplicates.Count > 0)
        {
            throw new InvalidOperationException(
                $"Grain key names must be unique so keys of different types can't be mixed up. {string.Join("; ", duplicates)}.");
        }
    }
}
