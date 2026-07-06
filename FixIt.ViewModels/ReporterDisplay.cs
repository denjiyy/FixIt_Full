namespace FixIt.ViewModels;

/// <summary>
/// Normalizes reporter/author display names before they reach any UI or API
/// response. Accounts created through the email flows historically stored the
/// email address as the display name, so older issue documents can carry a
/// bare email in <c>Reporter.DisplayName</c> — showing that verbatim leaks the
/// address to every visitor.
/// </summary>
public static class ReporterDisplay
{
    /// <summary>
    /// Returns a safe display name: bare email addresses are reduced to their
    /// local part (before the '@'), blank names fall back to
    /// <paramref name="fallback"/>, anything else passes through trimmed.
    /// </summary>
    public static string Clean(string? displayName, string fallback = "Anonymous")
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return fallback;
        }

        var trimmed = displayName.Trim();
        var atIndex = trimmed.IndexOf('@');
        var looksLikeEmail = atIndex > 0
            && trimmed.IndexOf('.', atIndex) > atIndex
            && !trimmed.Contains(' ');

        if (!looksLikeEmail)
        {
            return trimmed;
        }

        var localPart = trimmed[..atIndex].Trim();
        return localPart.Length > 0 ? localPart : fallback;
    }
}
