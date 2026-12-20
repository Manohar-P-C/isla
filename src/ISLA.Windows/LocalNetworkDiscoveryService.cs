using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ISLA.Windows;

/// <summary>
/// Discovers local LAN IPv4 endpoints for Phone Companion pairing QR URLs and tracks network changes.
/// </summary>
public interface INetworkDiscoveryService
{
    IReadOnlyList<string> GetActiveLanIPv4Addresses();

    event EventHandler? NetworkChanged;
}

/// <summary>
/// Reads active Windows network interfaces via .NET BCL <see cref="NetworkInterface"/>,
/// prioritizing physical Wi-Fi/Ethernet RFC1918 LAN addresses over virtual WSL/Hyper-V adapters.
/// </summary>
public sealed class LocalNetworkDiscoveryService : INetworkDiscoveryService, IDisposable
{
    private static readonly string[] VirtualAdapterHints =
    [
        "vethernet",
        "hyper-v",
        "wsl",
        "vmware",
        "virtualbox",
        "vbox",
        "tailscale",
        "zerotier",
        "loopback",
        "npcap",
    ];

    private bool _disposed;

    public LocalNetworkDiscoveryService()
    {
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
    }

    public event EventHandler? NetworkChanged;

    public IReadOnlyList<string> GetActiveLanIPv4Addresses()
    {
        List<(int Priority, string Ip)> candidates = [];

        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceProperties props = nic.GetIPProperties();
                bool isVirtual = IsLikelyVirtualAdapter(nic.Name, nic.Description);
                bool hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(g.Address) &&
                    !g.Address.Equals(IPAddress.Any));

                foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ua.Address))
                    {
                        continue;
                    }

                    byte[] octets = ua.Address.GetAddressBytes();
                    if (octets[0] == 169 && octets[1] == 254)
                    {
                        continue; // Skip APIPA link-local addresses when pairing on Wi-Fi LAN.
                    }

                    int priority = ScoreAddress(octets, nic.NetworkInterfaceType, hasGateway, isVirtual);
                    candidates.Add((priority, ua.Address.ToString()));
                }
            }
        }
        catch (NetworkInformationException)
        {
        }

        List<string> ordered = [.. candidates
            .OrderByDescending(c => c.Priority)
            .ThenBy(c => c.Ip, StringComparer.Ordinal)
            .Select(c => c.Ip)
            .Distinct(StringComparer.Ordinal)];

        if (ordered.Count == 0)
        {
            ordered.Add("127.0.0.1");
        }

        return ordered;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
    }

    internal static int ScoreAddress(byte[] octets, NetworkInterfaceType type, bool hasGateway, bool isVirtual)
    {
        int score = 0;
        if (IsRfc1918Private(octets))
        {
            score += 40;
        }

        if (!isVirtual)
        {
            score += 30;
        }

        if (hasGateway)
        {
            score += 20;
        }

        if (type == NetworkInterfaceType.Wireless80211)
        {
            score += 15;
        }
        else if (type == NetworkInterfaceType.Ethernet)
        {
            score += 10;
        }

        return score;
    }

    private static bool IsRfc1918Private(byte[] octets) =>
        octets[0] == 10 ||
        (octets[0] == 192 && octets[1] == 168) ||
        (octets[0] == 172 && octets[1] >= 16 && octets[1] <= 31);

    private static bool IsLikelyVirtualAdapter(string name, string description)
    {
        foreach (string hint in VirtualAdapterHints)
        {
            if (name.Contains(hint, StringComparison.OrdinalIgnoreCase) ||
                description.Contains(hint, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            NetworkChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (!_disposed)
        {
            NetworkChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
