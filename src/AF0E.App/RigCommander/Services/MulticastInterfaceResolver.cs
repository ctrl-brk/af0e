using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace RigCommander.Services;

internal sealed record MulticastAdapterInfo(string Name, OperationalStatus Status, IReadOnlyList<IPAddress> Addresses, int Index = 0);
internal sealed record MulticastRouteInfo(uint InterfaceIndex, uint Metric);

internal static class MulticastInterfaceResolver
{
    public static IPAddress? Resolve(string? interfaceName, IPAddress group, out string? selectedName,
        out string available, out string? error)
    {
        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Select(GetAdapterInfo)
            .ToArray();
        available = FormatAdapters(adapters);
        if (!string.IsNullOrWhiteSpace(interfaceName))
        {
            var address = Resolve(interfaceName, adapters, out error);
            selectedName = adapters.FirstOrDefault(adapter =>
                string.Equals(adapter.Name, interfaceName.Trim(), StringComparison.OrdinalIgnoreCase))?.Name;
            return address;
        }

        var loopback = FindPreferredLoopback(adapters);
        if (loopback is not null)
        {
            selectedName = loopback.Name;
            return Resolve(loopback.Name, adapters, out error);
        }

        var routes = GetMulticastRoutes(out var result);
        if (result != 0)
        {
            selectedName = null;
            error = $"Automatic multicast interface selection for {group} failed: {new Win32Exception(checked((int)result)).Message} (error {result}). " +
                $"Available adapters: {available}. Retrying in 30 seconds.";
            return null;
        }
        return ResolveAutomatic(routes, adapters, out selectedName, out error);
    }

    private static MulticastAdapterInfo GetAdapterInfo(NetworkInterface adapter)
    {
        var properties = adapter.GetIPProperties();
        return new MulticastAdapterInfo(adapter.Name, adapter.OperationalStatus,
            properties.UnicastAddresses
                .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(address => address.Address).ToArray(),
            adapter.Supports(NetworkInterfaceComponent.IPv4) ? properties.GetIPv4Properties().Index : 0);
    }

    internal static IPAddress? ResolveAutomatic(uint index, IReadOnlyList<MulticastAdapterInfo> adapters,
        out string? selectedName, out string? error)
    {
        var matches = adapters.Where(candidate => candidate.Index > 0 && candidate.Index == index).ToArray();
        var adapter = matches.FirstOrDefault(candidate => candidate.Status == OperationalStatus.Up &&
            candidate.Addresses.Any(address => address.AddressFamily == AddressFamily.InterNetwork && !address.Equals(IPAddress.Any)))
            ?? matches.FirstOrDefault();
        selectedName = adapter?.Name;
        if (adapter is not null)
            return Resolve(adapter.Name, adapters, out error);

        error = $"Windows selected multicast interface index {index}, but no matching adapter was found. " +
            $"Available adapters: {FormatAdapters(adapters)}. Retrying in 30 seconds.";
        return null;
    }

    internal static IPAddress? ResolveAutomatic(IReadOnlyList<MulticastRouteInfo> routes,
        IReadOnlyList<MulticastAdapterInfo> adapters, out string? selectedName, out string? error)
    {
        var loopback = FindPreferredLoopback(adapters);
        if (loopback is not null)
        {
            selectedName = loopback.Name;
            return Resolve(loopback.Name, adapters, out error);
        }

        var route = routes.OrderBy(candidate => candidate.Metric).FirstOrDefault();
        if (route is not null)
            return ResolveAutomatic(route.InterfaceIndex, adapters, out selectedName, out error);

        selectedName = null;
        error = $"Windows has no multicast route to 224.0.0.0. Available adapters: {FormatAdapters(adapters)}. Retrying in 30 seconds.";
        return null;
    }

    private static MulticastAdapterInfo? FindPreferredLoopback(IReadOnlyList<MulticastAdapterInfo> adapters) =>
        adapters.FirstOrDefault(adapter => adapter.Name.Contains("loopback", StringComparison.OrdinalIgnoreCase)
            && adapter.Status == OperationalStatus.Up
            && adapter.Addresses.Any(address => address.AddressFamily == AddressFamily.InterNetwork
                && !address.Equals(IPAddress.Any)));

    private static List<MulticastRouteInfo> GetMulticastRoutes(out uint error)
    {
        const uint insufficientBuffer = 122;
        uint size = 0;
        error = GetIpForwardTable(null, ref size, false);
        if (error != insufficientBuffer)
            return [];

        var table = new byte[checked((int)size)];
        error = GetIpForwardTable(table, ref size, false);
        if (error != 0)
            return [];

        // MIB_IPFORWARDTABLE contains a DWORD count followed by 56-byte MIB_IPFORWARDROW entries.
        const int rowSize = 56;
        var count = BitConverter.ToUInt32(table, 0);
        var multicastDestination = BitConverter.ToUInt32(IPAddress.Parse("224.0.0.0").GetAddressBytes(), 0);
        var routes = new List<MulticastRouteInfo>();
        for (var row = 0; row < count; row++)
        {
            var offset = checked(4 + row * rowSize);
            if (BitConverter.ToUInt32(table, offset) == multicastDestination)
                routes.Add(new MulticastRouteInfo(BitConverter.ToUInt32(table, offset + 16),
                    BitConverter.ToUInt32(table, offset + 36)));
        }
        return routes;
    }

    internal static IPAddress? Resolve(string interfaceName, IReadOnlyList<MulticastAdapterInfo> adapters, out string? error)
    {
        var name = interfaceName.Trim();
        var adapter = adapters.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
        var address = adapter?.Addresses.FirstOrDefault(candidate =>
            candidate.AddressFamily == AddressFamily.InterNetwork && !candidate.Equals(IPAddress.Any));
        if (adapter?.Status == OperationalStatus.Up && address is not null)
        {
            error = null;
            return address;
        }

        var reason = adapter is null ? "was not found"
            : adapter.Status != OperationalStatus.Up ? $"is {adapter.Status}"
            : "has no usable IPv4 address";
        error = $"Multicast adapter '{name}' {reason}. Available adapters: {FormatAdapters(adapters)}. Retrying in 30 seconds.";
        return null;
    }

    private static string FormatAdapters(IReadOnlyList<MulticastAdapterInfo> adapters) =>
        adapters.Count == 0 ? "none" : string.Join("; ", adapters
            .OrderBy(candidate => candidate.Name, StringComparer.OrdinalIgnoreCase)
            .Select(candidate => $"{candidate.Name} [{candidate.Status}] IPv4: " +
                (candidate.Addresses.Count == 0 ? "none" : string.Join(", ", candidate.Addresses))));

#pragma warning disable SYSLIB1054 // This simple IPv4 IP Helper call does not require unsafe source-generated interop.
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetIpForwardTable([Out] byte[]? table, ref uint size, [MarshalAs(UnmanagedType.Bool)] bool order);
#pragma warning restore SYSLIB1054
}
