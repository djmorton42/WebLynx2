namespace WebLynx2;

/// <summary>An entry in the Views list: one discovered view, or the "All properties" entry at the top.</summary>
public sealed class ViewListItem
{
    private ViewListItem(string name, string displayName, string subtitle, string description, bool isAll)
    {
        Name = name;
        DisplayName = displayName;
        Subtitle = subtitle;
        Description = description;
        IsAll = isAll;
    }

    /// <summary>The view's folder name, which is also its URL path; empty for the "All properties" entry.</summary>
    public string Name { get; }

    public string DisplayName { get; }

    /// <summary>The second line in the list: the folder name, or a short note for "All properties".</summary>
    public string Subtitle { get; }

    public string Description { get; }

    public bool IsAll { get; }

    public static ViewListItem ForAll(int viewCount) => new(
        string.Empty,
        "All properties",
        "Every view and the shared view.yaml",
        $"Every property of the {viewCount} loaded views, including the shared view.yaml. The views page lists every view.",
        isAll: true);

    public static ViewListItem ForView(string name, string displayName, string description) => new(
        name,
        string.IsNullOrWhiteSpace(displayName) ? name : displayName,
        name,
        description,
        isAll: false);
}
