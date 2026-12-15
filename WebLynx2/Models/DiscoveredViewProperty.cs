namespace WebLynx2.Models;

/// <summary>
/// One merged configuration key, the effective value (last file wins), its type, and every file that defines it.
/// </summary>
public sealed class DiscoveredViewProperty
{
    public required string Key { get; init; }
    public required string Value { get; init; }
    public required ViewPropertyType Type { get; init; }
    public required IReadOnlyList<PropertySource> Sources { get; init; }

    /// <summary>Allowed values when <see cref="Type"/> is <see cref="ViewPropertyType.Enum"/>.</summary>
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();

    /// <summary>Optional description of the property, from the last file that supplies one.</summary>
    public string? Help { get; init; }
}
