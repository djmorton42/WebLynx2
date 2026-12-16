namespace WebLynx2.Utilities;

/// <summary>An IPv4 address of this computer, as listed on the Settings screen.</summary>
public sealed record NetworkAddressEntry(string Address, string Adapter, bool IsLoopback)
{
    public string Description => IsLoopback ? "Same computer as FinishLynx" : Adapter;
}
