namespace WebLynx2;

/// <summary>A saved announcement, split into its first line and the rest (often a translation) for the favourites list.</summary>
public sealed class AnnouncementFavouriteItem
{
    public AnnouncementFavouriteItem(string text)
    {
        Text = text;
        var lines = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        FirstLine = lines.Length > 0 ? lines[0] : text.Trim();
        OtherLines = string.Join("\n", lines.Skip(1));
    }

    /// <summary>The whole message, as saved.</summary>
    public string Text { get; }

    public string FirstLine { get; }

    public string OtherLines { get; }

    public bool HasOtherLines => OtherLines.Length > 0;
}
