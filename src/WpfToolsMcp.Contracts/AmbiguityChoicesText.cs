namespace WpfToolsMcp.Contracts;

/// <summary>
/// Writes the choices of an ambiguous locator for an error text. The XPaths of the choices usually have a long
/// common start, so the text gives that start once and only the rest for each choice. If the text with the XPaths
/// is too long, it leaves them out, so that all choices fit.
/// </summary>
public static class AmbiguityChoicesText
{
    public const int MaxChoices = 10;

    /// <summary>The server shows 1024 characters of the message of a cause.</summary>
    public const int MaxLength = 800;

    /// <param name="choices">A description of each choice, such as 'Button ("Save") visible', and its XPath.</param>
    /// <param name="total">The number of all matches, also those that are not in <paramref name="choices"/>.</param>
    /// <param name="separator">The text between two choices.</param>
    public static string Format(IReadOnlyList<(string Description, string? XPath)> choices, int total, string separator = ", ")
    {
        var shown = choices.Take(MaxChoices).ToArray();
        var prefix = GetCommonPrefix(shown.Select(choice => choice.XPath).ToArray());
        var withXPaths = (prefix.Length > 0 ? $"(XPaths start with {prefix}) " : "")
            + string.Join(separator, shown.Select((choice, index) =>
                $"[{index}] {choice.Description}" + (choice.XPath is null ? "" : $" {Shorten(choice.XPath, prefix)}")));
        var text = withXPaths.Length <= MaxLength
            ? withXPaths
            : string.Join(separator, shown.Select((choice, index) => $"[{index}] {choice.Description}"));
        return text + (total > shown.Length ? $"{separator}and {total - shown.Length} more" : "");
    }

    /// <summary>The longest start of all XPaths that ends before a '/', or "" if it is too short to help.</summary>
    internal static string GetCommonPrefix(IReadOnlyList<string?> xpaths)
    {
        if (xpaths.Count < 2 || xpaths.Any(xpath => xpath is null))
        {
            return "";
        }

        var first = xpaths[0]!;
        var length = first.Length;
        foreach (var xpath in xpaths.Skip(1))
        {
            length = Math.Min(length, xpath!.Length);
            for (var i = 0; i < length; i++)
            {
                if (first[i] != xpath[i])
                {
                    length = i;
                    break;
                }
            }
        }

        // Each XPath keeps at least its last segment after the start.
        var end = first.LastIndexOf('/', Math.Max(0, Math.Min(length, first.Length - 1)));
        while (end > 0 && xpaths.Any(xpath => xpath!.Length <= end || xpath[end] != '/'))
        {
            end = first.LastIndexOf('/', end - 1);
        }

        return end > 20 ? first[..end] : "";
    }

    private static string Shorten(string xpath, string prefix) =>
        prefix.Length > 0 && xpath.StartsWith(prefix, StringComparison.Ordinal) ? "..." + xpath[prefix.Length..] : xpath;
}
