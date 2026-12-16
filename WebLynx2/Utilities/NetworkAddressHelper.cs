using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace WebLynx2.Utilities;

public static class NetworkAddressHelper
{
    /// <summary>
    /// Returns display strings for IPv4 addresses on operational adapters, including loopback.
    /// </summary>
    public static IReadOnlyList<string> GetLocalIPv4Addresses()
    {
        var result = new List<(bool IsLoopback, string Display)>();

        foreach (var address in EnumerateLocalIPv4Addresses())
        {
            result.Add((IPAddress.IsLoopback(address.Address), $"{address.AdapterName}: {address.Address}"));
        }

        result.Sort(static (a, b) =>
        {
            if (a.IsLoopback != b.IsLoopback)
                return a.IsLoopback ? -1 : 1;

            return string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase);
        });

        return result.ConvertAll(static e => e.Display);
    }

    /// <summary>
    /// Returns the IPv4 addresses on operational adapters, network addresses first and loopback last.
    /// </summary>
    public static IReadOnlyList<NetworkAddressEntry> GetLocalIPv4Entries()
    {
        var result = new List<NetworkAddressEntry>();
        foreach (var (adapterName, address) in EnumerateLocalIPv4Addresses())
            result.Add(new NetworkAddressEntry(address.ToString(), adapterName, IPAddress.IsLoopback(address)));

        // Real adapters first, so the address suggested for FinishLynx is not a VM or container bridge.
        result.Sort(static (a, b) =>
        {
            var rank = Rank(a).CompareTo(Rank(b));
            return rank != 0 ? rank : string.Compare(a.Adapter, b.Adapter, StringComparison.OrdinalIgnoreCase);
        });

        return result;

        static int Rank(NetworkAddressEntry e) => e.IsLoopback ? 2 : IsLikelyVirtualAdapter(e.Adapter) ? 1 : 0;
    }

    private static readonly string[] VirtualAdapterPrefixes =
        ["bridge", "vmnet", "vboxnet", "utun", "docker", "veth", "br-", "virbr", "vethernet", "virtualbox", "vmware", "hyper-v"];

    /// <summary>True for adapter names that virtual machines, containers and VPNs usually create.</summary>
    public static bool IsLikelyVirtualAdapter(string adapterName) =>
        VirtualAdapterPrefixes.Any(p => adapterName.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Builds a Kestrel listen URL for a port and optional bind address.
    /// Null/empty/"*" binds all IPv4 interfaces (0.0.0.0).
    /// </summary>
    public static string GetKestrelUrl(int port, string? listenAddress = null)
    {
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be between 1 and 65535.");

        if (string.IsNullOrWhiteSpace(listenAddress) || listenAddress is "*" or "+")
            return $"http://0.0.0.0:{port}";

        if (!IPAddress.TryParse(listenAddress.Trim(), out var ip) ||
            ip.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException(
                $"Listen address must be an IPv4 address, got '{listenAddress}'.",
                nameof(listenAddress));
        }

        return $"http://{ip}:{port}";
    }

    private static IEnumerable<(string AdapterName, IPAddress Address)> EnumerateLocalIPv4Addresses()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;

                yield return (nic.Name, unicast.Address);
            }
        }
    }
}
