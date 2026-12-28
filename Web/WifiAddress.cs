using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ProbeCast.Web;

internal sealed record WifiAddress(IPAddress Address, IPAddress Mask)
{
    public static WifiAddress? Find()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                && adapter.OperationalStatus == OperationalStatus.Up)
            .Select(adapter => adapter.GetIPProperties())
            .OrderByDescending(properties => properties.GatewayAddresses.Any(gateway =>
                gateway.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.Any.Equals(gateway.Address)))
            .SelectMany(properties => properties.UnicastAddresses)
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork
                && !IPAddress.IsLoopback(address.Address) && !IPAddress.Any.Equals(address.Address)
                && !IPAddress.Any.Equals(address.IPv4Mask))
            .Select(address => new WifiAddress(address.Address, address.IPv4Mask))
            .FirstOrDefault();
    }

    public bool Contains(IPAddress? remote)
    {
        if (remote?.IsIPv4MappedToIPv6 == true)
            remote = remote.MapToIPv4();

        if (remote?.AddressFamily != AddressFamily.InterNetwork)
            return false;

        var localBytes = Address.GetAddressBytes();
        var remoteBytes = remote.GetAddressBytes();
        var maskBytes = Mask.GetAddressBytes();
        for (int index = 0; index < localBytes.Length; index++)
        {
            if ((localBytes[index] & maskBytes[index]) != (remoteBytes[index] & maskBytes[index]))
                return false;
        }

        return true;
    }
}
