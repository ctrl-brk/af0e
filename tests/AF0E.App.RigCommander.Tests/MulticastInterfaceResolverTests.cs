using System.Net;
using System.Net.NetworkInformation;
using RigCommander.Services;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class MulticastInterfaceResolverTests
{
    [Theory]
    [InlineData("Loopback Pseudo-Interface 1")]
    [InlineData("LOCAL LOOPBACK Adapter")]
    public void ResolveAutomatic_PrefersLoopbackOverLowerMetricEthernet(string name)
    {
        MulticastAdapterInfo[] adapters =
        [
            new("Ethernet", OperationalStatus.Up, [IPAddress.Parse("192.0.2.10")], 7),
            new(name, OperationalStatus.Up, [IPAddress.Loopback], 1)
        ];
        MulticastRouteInfo[] routes = [new(7, 10), new(1, 100)];
        Assert.Equal(IPAddress.Loopback,
            MulticastInterfaceResolver.ResolveAutomatic(routes, adapters, out var selectedName, out var error));
        Assert.Equal(name, selectedName);
        Assert.Null(error);
    }

    [Fact]
    public void ResolveAutomatic_UsesLoopbackWithoutMulticastRoutes()
    {
        MulticastAdapterInfo[] adapters = [new("Loopback", OperationalStatus.Up, [IPAddress.Loopback], 1)];
        Assert.Equal(IPAddress.Loopback,
            MulticastInterfaceResolver.ResolveAutomatic([], adapters, out var selectedName, out var error));
        Assert.Equal("Loopback", selectedName);
        Assert.Null(error);
    }

    [Theory]
    [InlineData(OperationalStatus.Down, "127.0.0.1")]
    [InlineData(OperationalStatus.Up, "0.0.0.0")]
    [InlineData(OperationalStatus.Up, "::1")]
    [InlineData(OperationalStatus.Up, null)]
    public void ResolveAutomatic_FallsBackWhenLoopbackIsUnusable(OperationalStatus status, string? address)
    {
        MulticastAdapterInfo[] adapters =
        [
            new("Loopback", status, address is null ? [] : [IPAddress.Parse(address)], 1),
            new("Ethernet", OperationalStatus.Up, [IPAddress.Parse("192.0.2.10")], 7)
        ];
        Assert.Equal(IPAddress.Parse("192.0.2.10"),
            MulticastInterfaceResolver.ResolveAutomatic([new(7, 10)], adapters, out var selectedName, out var error));
        Assert.Equal("Ethernet", selectedName);
        Assert.Null(error);
    }

    [Fact]
    public void Resolve_ConfiguredInterfaceOverridesLoopbackPreference()
    {
        MulticastAdapterInfo[] adapters =
        [
            new("Loopback", OperationalStatus.Up, [IPAddress.Loopback], 1),
            new("Ethernet", OperationalStatus.Up, [IPAddress.Parse("192.0.2.10")], 7)
        ];
        Assert.Equal(IPAddress.Parse("192.0.2.10"),
            MulticastInterfaceResolver.Resolve("Ethernet", adapters, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void ResolveAutomatic_UsesIpAdapterInsteadOfFilterSharingItsIndex()
    {
        MulticastAdapterInfo[] adapters =
        [
            new("Ethernet filter", OperationalStatus.Unknown, [], 7),
            new("Ethernet", OperationalStatus.Up, [IPAddress.Parse("192.0.2.10")], 7)
        ];
        var address = MulticastInterfaceResolver.ResolveAutomatic(7, adapters, out var selectedName, out var error);
        Assert.Equal("Ethernet", selectedName);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), address);
        Assert.Null(error);
    }

    [Fact]
    public void ResolveAutomatic_UsesLowestMetricMulticastRoute()
    {
        MulticastAdapterInfo[] adapters =
        [
            new("Wi-Fi", OperationalStatus.Up, [IPAddress.Parse("192.0.2.20")], 4),
            new("Ethernet", OperationalStatus.Up, [IPAddress.Parse("192.0.2.10")], 7)
        ];
        MulticastRouteInfo[] routes = [new(4, 50), new(7, 10)];
        var address = MulticastInterfaceResolver.ResolveAutomatic(routes, adapters, out var selectedName, out var error);
        Assert.Equal("Ethernet", selectedName);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), address);
        Assert.Null(error);
    }

    [Fact]
    public void ResolveAutomatic_ReportsMissingMulticastRoute()
    {
        MulticastAdapterInfo[] adapters = [new("Ethernet", OperationalStatus.Up, [IPAddress.Parse("192.0.2.10")], 7)];
        Assert.Null(MulticastInterfaceResolver.ResolveAutomatic([], adapters, out var selectedName, out var error));
        Assert.Null(selectedName);
        Assert.Contains("no multicast route", error, StringComparison.Ordinal);
        Assert.Contains("Ethernet [Up] IPv4: 192.0.2.10", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveAutomatic_UsesWindowsSelectedIndexRatherThanFirstAdapter()
    {
        MulticastAdapterInfo[] adapters =
        [
            new("Wi-Fi", OperationalStatus.Up, [IPAddress.Parse("192.0.2.20")], 4),
            new("Ethernet", OperationalStatus.Up, [IPAddress.Parse("192.0.2.10")], 7)
        ];
        var address = MulticastInterfaceResolver.ResolveAutomatic(7, adapters, out var selectedName, out var error);
        Assert.Equal("Ethernet", selectedName);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), address);
        Assert.Null(error);
    }

    [Fact]
    public void ResolveAutomatic_ReportsMissingIndexWithAvailableAdapters()
    {
        var address = MulticastInterfaceResolver.ResolveAutomatic(9,
            [new("Ethernet", OperationalStatus.Up, [IPAddress.Parse("192.0.2.10")], 7)],
            out var selectedName, out var error);
        Assert.Null(address);
        Assert.Null(selectedName);
        Assert.Contains("interface index 9", error, StringComparison.Ordinal);
        Assert.Contains("Ethernet [Up] IPv4: 192.0.2.10", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveAutomatic_DoesNotFallBackWhenSelectedAdapterIsDown()
    {
        MulticastAdapterInfo[] adapters =
        [
            new("Wi-Fi", OperationalStatus.Up, [IPAddress.Parse("192.0.2.20")], 4),
            new("Ethernet", OperationalStatus.Down, [IPAddress.Parse("192.0.2.10")], 7)
        ];
        Assert.Null(MulticastInterfaceResolver.ResolveAutomatic(7, adapters, out var selectedName, out var error));
        Assert.Equal("Ethernet", selectedName);
        Assert.Contains("is Down", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_MatchesAdapterNameAndUsesCurrentAddress()
    {
        MulticastAdapterInfo[] adapters =
        [
            new("Ethernet", OperationalStatus.Up, [IPAddress.Parse("192.0.2.10")]),
            new("Wi-Fi", OperationalStatus.Up, [IPAddress.Parse("192.0.2.20")])
        ];
        var address = MulticastInterfaceResolver.Resolve(" ethernet ", adapters, out var error);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), address);
        Assert.Null(error);

        adapters[0] = adapters[0] with { Addresses = [IPAddress.Parse("192.0.2.11")] };
        address = MulticastInterfaceResolver.Resolve("Ethernet", adapters, out error);
        Assert.Equal(IPAddress.Parse("192.0.2.11"), address);
        Assert.Null(error);
    }

    [Fact]
    public void Resolve_MissingAdapterListsNamesAddressesAndStatus()
    {
        MulticastAdapterInfo[] adapters =
        [
            new("Ethernet", OperationalStatus.Up, [IPAddress.Parse("192.0.2.10")]),
            new("Wi-Fi", OperationalStatus.Down, [])
        ];
        var address = MulticastInterfaceResolver.Resolve("Radio LAN", adapters, out var error);
        Assert.Null(address);
        Assert.Contains("'Radio LAN' was not found", error, StringComparison.Ordinal);
        Assert.Contains("Ethernet [Up] IPv4: 192.0.2.10", error, StringComparison.Ordinal);
        Assert.Contains("Wi-Fi [Down] IPv4: none", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(OperationalStatus.Down, true, "is Down")]
    [InlineData(OperationalStatus.Up, false, "has no usable IPv4 address")]
    public void Resolve_UnavailableAdapterDoesNotFallBack(OperationalStatus status, bool hasAddress, string reason)
    {
        MulticastAdapterInfo[] adapters =
        [
            new("Ethernet", status, hasAddress ? [IPAddress.Parse("192.0.2.10")] : []),
            new("Wi-Fi", OperationalStatus.Up, [IPAddress.Parse("192.0.2.20")])
        ];
        Assert.Null(MulticastInterfaceResolver.Resolve("Ethernet", adapters, out var error));
        Assert.Contains(reason, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_HandlesNoAdapters()
    {
        Assert.Null(MulticastInterfaceResolver.Resolve("Ethernet", [], out var error));
        Assert.Contains("Available adapters: none", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_AllowsExplicitLoopbackInterface()
    {
        var address = MulticastInterfaceResolver.Resolve("Loopback",
            [new MulticastAdapterInfo("Loopback", OperationalStatus.Up, [IPAddress.Loopback])], out var error);
        Assert.Equal(IPAddress.Loopback, address);
        Assert.Null(error);
    }
}
