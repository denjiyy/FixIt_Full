using System.Text.RegularExpressions;

namespace FixIt.ViewModels;

/// <summary>
/// Turns PascalCase enum member names into human-readable labels for the UI
/// ("PublicSafety" → "Public Safety"). Values sent to the server must remain
/// the raw enum names — only display text goes through this helper.
/// </summary>
public static class EnumDisplay
{
    private static readonly Regex WordBoundary = new("(?<=[a-z])(?=[A-Z])", RegexOptions.Compiled);

    public static string Humanize<TEnum>(TEnum value) where TEnum : struct, Enum =>
        Humanize(value.ToString());

    public static string Humanize(string? name) =>
        string.IsNullOrWhiteSpace(name) ? string.Empty : WordBoundary.Replace(name.Trim(), " ");
}
