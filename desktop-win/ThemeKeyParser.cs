using System.Text.RegularExpressions;

namespace WorkflowBoard;

/// <summary>Extracts x:Key values from theme resource dictionaries for symmetry checks.</summary>
public static class ThemeKeyParser
{
    static readonly Regex KeyPattern = new(
        @"x:Key\s*=\s*""([^""]+)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyList<string> ParseKeys(string xaml)
    {
        if (string.IsNullOrEmpty(xaml)) return Array.Empty<string>();
        var keys = new List<string>();
        foreach (Match match in KeyPattern.Matches(xaml))
            keys.Add(match.Groups[1].Value);
        return keys;
    }
}
