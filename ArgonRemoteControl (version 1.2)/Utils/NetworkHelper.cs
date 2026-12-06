using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ArgonRemoteControl.Utils;

public sealed class NetworkAdapterInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Ip { get; init; } = "";
    public override string ToString() => $"{Name} — {Ip}";
}

public static class NetworkHelper
{
    public static List<NetworkAdapterInfo> GetAdapters()
    {
        var result = new List<NetworkAdapterInfo>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            try
            {
                foreach (var address in adapter.GetIPProperties().UnicastAddresses)
                {
                    var ip = address.Address;
                    if (ip.AddressFamily != AddressFamily.InterNetwork || !IsPrivateIpv4Address(ip)) continue;
                    result.Add(new NetworkAdapterInfo { Id = adapter.Id, Name = adapter.Name, Ip = ip.ToString() });
                    break;
                }
            }
            catch (NetworkInformationException) { }
        }
        return result;
    }

    public static string GetIpByAdapter(string? adapterId)
        => GetAdapters().FirstOrDefault(a => a.Id == adapterId)?.Ip ?? "";

    public static string GetDefaultLanIp()
        => GetAdapters().FirstOrDefault()?.Ip ?? "";

    public static bool IsPrivateIpv4Address(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);
    }

    /// <summary>Returns true only if address is a private RFC1918 IPv4 address assigned to an active adapter.</summary>
    public static bool IsLocalLanAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!IsPrivateIpv4Address(address) || address.Equals(IPAddress.Any)) return false;
        return GetAdapters().Any(adapter => IPAddress.TryParse(adapter.Ip, out var local) && local.Equals(address));
    }

    public static IPAddress ParseListenAddress(string text)
        => IPAddress.TryParse(text, out var address)
            ? address
            : throw new ArgumentException("Указан некорректный IP-адрес.", nameof(text));
}
