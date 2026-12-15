using WebLynx2.Models;

namespace WebLynx2;

public sealed class ViewPropertyFileEntry
{
    public required string Key { get; init; }
    public required string Value { get; init; }
    public required ViewPropertyType Type { get; init; }

    /// <summary>Allowed values for <see cref="ViewPropertyType.Enum"/>; empty for other types or when the file omits them.</summary>
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();

    /// <summary>Optional description of what the property does; shown as a tooltip in the UI.</summary>
    public string? Help { get; init; }
}
