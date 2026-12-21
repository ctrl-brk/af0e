using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using RigCommander.Abstractions;
using RigCommander.Services;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class AdifUdpBroadcastListenerTests
{
    [Fact]
    public async Task MulticastJoin_CompletesAfterSuccess()
    {
        var adapter = NetworkInterface.GetAllNetworkInterfaces().First(candidate =>
            candidate.OperationalStatus == OperationalStatus.Up && candidate.SupportsMulticast &&
            candidate.GetIPProperties().UnicastAddresses.Any(address => address.Address.AddressFamily == AddressFamily.InterNetwork));
        var activity = new RecordingActivityLog();
        using var listener = new AdifUdpBroadcastListener(new AdifUdpSettings
        {
            Multicast = new AdifMulticastSettings { InterfaceName = adapter.Name }
        }, NullLogger<AdifUdpBroadcastListener>.Instance, activity);
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        using var lifetime = new CancellationTokenSource();

        await listener.TryJoinMulticastGroupAsync(socket, "239.255.42.42", lifetime.Token).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(activity.Messages, message => message.Contains("Joined 239.255.42.42", StringComparison.Ordinal));
        Assert.False(lifetime.IsCancellationRequested);
    }

    [Fact]
    public async Task MulticastJoin_FailureKeepsRetryLoopUntilCancelled()
    {
        var activity = new RecordingActivityLog();
        using var listener = new AdifUdpBroadcastListener(new AdifUdpSettings
        {
            Multicast = new AdifMulticastSettings { InterfaceName = "AF0E-missing-adapter-integration" }
        }, NullLogger<AdifUdpBroadcastListener>.Instance, activity);
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        using var lifetime = new CancellationTokenSource();
#pragma warning disable CA2025 // This test intentionally checks a pending retry before cancelling and awaiting it.
        var joining = listener.TryJoinMulticastGroupAsync(socket, "239.255.42.42", lifetime.Token);
#pragma warning restore CA2025
        try
        {
            await activity.WaitForAsync("was not found");
            Assert.False(joining.IsCompleted);
        }
        finally
        {
            await lifetime.CancelAsync();
            await joining.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task MissingMulticastAdapterReportsAdaptersAndKeepsUnicastRunning()
    {
        var multicastPort = GetFreePort();
        var unicastPort = GetFreePort(multicastPort);
        var activity = new RecordingActivityLog();
        using var listener = new AdifUdpBroadcastListener(new AdifUdpSettings
        {
            Multicast = new AdifMulticastSettings
            {
                Port = multicastPort,
                Group = "239.255.42.42",
                InterfaceName = "AF0E-missing-adapter-integration"
            },
            Unicast = new AdifUnicastSettings { Ports = [unicastPort] }
        }, NullLogger<AdifUdpBroadcastListener>.Instance, activity);
        using var lifetime = new CancellationTokenSource();
        var listening = listener.StartAsync(lifetime.Token);
        await activity.WaitForAsync("Available adapters:");
        using var sender = new UdpClient(AddressFamily.InterNetwork);
        await sender.SendAsync(Encoding.UTF8.GetBytes(Adif("W1AW")), new IPEndPoint(IPAddress.Loopback, unicastPort));
        await activity.WaitForAsync("call=W1AW");
        Assert.Contains(activity.Messages, m => m.Contains("'AF0E-missing-adapter-integration' was not found", StringComparison.Ordinal));

        await lifetime.CancelAsync();
        await listening.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ReceivesMulticastThroughConfiguredAdapter()
    {
        var adapter = NetworkInterface.GetAllNetworkInterfaces().First(candidate =>
            candidate.OperationalStatus == OperationalStatus.Up && candidate.SupportsMulticast &&
            candidate.GetIPProperties().UnicastAddresses.Any(address => address.Address.AddressFamily == AddressFamily.InterNetwork));
        var address = adapter.GetIPProperties().UnicastAddresses.First(candidate =>
            candidate.Address.AddressFamily == AddressFamily.InterNetwork).Address;
        var port = GetFreePort();
        var activity = new RecordingActivityLog();
        using var listener = new AdifUdpBroadcastListener(new AdifUdpSettings
        {
            Multicast = new AdifMulticastSettings { Port = port, Group = "239.255.42.42", InterfaceName = adapter.Name },
            Unicast = new AdifUnicastSettings { Enabled = false }
        }, NullLogger<AdifUdpBroadcastListener>.Instance, activity);
        using var lifetime = new CancellationTokenSource();
        var listening = listener.StartAsync(lifetime.Token);
        await activity.WaitForAsync($"using {adapter.Name} ({address})");
        Assert.Equal($"{adapter.Name} ({address})", listener.SelectedMulticastInterface);
        using var sender = new UdpClient(AddressFamily.InterNetwork);
        sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
        sender.MulticastLoopback = true;
        await sender.SendAsync(Encoding.UTF8.GetBytes(Adif("W1AW")), new IPEndPoint(IPAddress.Parse("239.255.42.42"), port));
        await activity.WaitForAsync("call=W1AW");

        await lifetime.CancelAsync();
        await listening.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(SocketError.HostUnreachable, LogLevel.Debug)]
    [InlineData(SocketError.NetworkUnreachable, LogLevel.Debug)]
    [InlineData(SocketError.NetworkDown, LogLevel.Debug)]
    [InlineData(SocketError.AccessDenied, LogLevel.Warning)]
    [InlineData(SocketError.InvalidArgument, LogLevel.Warning)]
    public void MulticastJoinFailure_LogsUnavailableRoutesAtDebug(SocketError error, LogLevel expectedLevel)
    {
        var logger = new RecordingLogger();
        using var listener = new AdifUdpBroadcastListener(new AdifUdpSettings(), logger);
        listener.LogMulticastJoinFailure(new SocketException((int)error), "224.0.0.1");

        Assert.Equal(expectedLevel, logger.Level);
        Assert.Contains("224.0.0.1", logger.Message, StringComparison.Ordinal);
        Assert.Contains("retrying in 30 seconds", logger.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReceivesRawAdifAndWsjtxOnSeparatePorts(bool wsjtxOnMulticast)
    {
        var multicastPort = GetFreePort();
        var unicastPort = GetFreePort(multicastPort);
        var activity = new RecordingActivityLog();
        using var listener = CreateListener(multicastPort, [unicastPort], activity);
        using var lifetime = new CancellationTokenSource();
        var listening = listener.StartAsync(lifetime.Token);
        using var sender = new UdpClient(AddressFamily.InterNetwork);
        sender.MulticastLoopback = true;
        var group = IPAddress.Parse("239.255.42.42");
        var selectedAddress = MulticastInterfaceResolver.Resolve(null, group, out var selectedName, out _, out var selectionError);
        Assert.True(selectionError is null, selectionError);
        Assert.NotNull(selectedAddress);
        sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, selectedAddress.GetAddressBytes());

        var multicastPacket = wsjtxOnMulticast ? BuildWsjtxPacket(Adif("W1AW")) : Encoding.UTF8.GetBytes(Adif("W1AW"));
        var unicastPacket = wsjtxOnMulticast ? Encoding.UTF8.GetBytes(Adif("T1EST")) : BuildWsjtxPacket(Adif("T1EST"));
        await sender.SendAsync(multicastPacket, new IPEndPoint(group, multicastPort));
        await sender.SendAsync(unicastPacket, new IPEndPoint(IPAddress.Loopback, unicastPort));

        await activity.WaitForAsync("call=W1AW");
        await activity.WaitForAsync("call=T1EST");
        Assert.Contains(activity.Messages, m =>
            m.Contains($"Selected multicast interface: {selectedName} ({selectedAddress}), automatic", StringComparison.Ordinal));
        Assert.Equal($"{selectedName} ({selectedAddress})", listener.SelectedMulticastInterface);
        Assert.Contains(activity.Messages, m => m.Contains("Multicast available adapters:", StringComparison.Ordinal) &&
            m.Contains("IPv4:", StringComparison.Ordinal));
        var multicastFormat = wsjtxOnMulticast ? "WSJT-X" : "Raw UDP ADIF";
        var unicastFormat = wsjtxOnMulticast ? "Raw UDP ADIF" : "WSJT-X";
        Assert.Contains(activity.Messages, m => m.Contains($"Port {multicastPort}, {multicastFormat}", StringComparison.Ordinal));
        Assert.Contains(activity.Messages, m => m.Contains($"Port {unicastPort}, {unicastFormat}", StringComparison.Ordinal));

        await lifetime.CancelAsync();
        await listening.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task SharesDuplicateCacheAcrossPortsAndIgnoresSpacePacket()
    {
        var firstPort = GetFreePort();
        var secondPort = GetFreePort(firstPort);
        var activity = new RecordingActivityLog();
        using var listener = CreateListener(null, [firstPort, secondPort], activity);
        using var lifetime = new CancellationTokenSource();
        var listening = listener.StartAsync(lifetime.Token);
        using var sender = new UdpClient(AddressFamily.InterNetwork);
        var record = Encoding.UTF8.GetBytes(Adif("T1EST"));
        await sender.SendAsync(new byte[] { 0x20 }, new IPEndPoint(IPAddress.Loopback, firstPort));
        await sender.SendAsync(record, new IPEndPoint(IPAddress.Loopback, firstPort));
        await activity.WaitForAsync("call=T1EST");
        await sender.SendAsync(record, new IPEndPoint(IPAddress.Loopback, secondPort));
        await activity.WaitForAsync("Ignored duplicate packet");
        Assert.Single(activity.Messages, m => m.Contains("call=T1EST", StringComparison.Ordinal));

        await lifetime.CancelAsync();
        await listening.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task LogsFullAdifAtDebugBeforeDuplicateSuppression()
    {
        var port = GetFreePort();
        var activity = new RecordingActivityLog();
        var logger = new RecordingLogger();
        using var listener = new AdifUdpBroadcastListener(new AdifUdpSettings
        {
            Multicast = new AdifMulticastSettings { Enabled = false },
            Unicast = new AdifUnicastSettings { Ports = [port] }
        }, logger, activity);
        using var lifetime = new CancellationTokenSource();
        var listening = listener.StartAsync(lifetime.Token);
        using var sender = new UdpClient(AddressFamily.InterNetwork);
        var raw = $"<call:5>T1EST\r\n<qso_date:8>20261219<time_on:6>051441<band:4>70cm<comment:500>{new string('x', 500)}\n<EOR>";
        var bytes = Encoding.UTF8.GetBytes(raw);
        await sender.SendAsync(bytes, new IPEndPoint(IPAddress.Loopback, port));
        await activity.WaitForAsync("call=T1EST");
        await sender.SendAsync(bytes, new IPEndPoint(IPAddress.Loopback, port));
        await activity.WaitForAsync("Ignored duplicate packet");

        var escaped = raw.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
        var packets = logger.Entries.Where(entry => entry.Message.Contains("Received ADIF UDP packet", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, packets.Length);
        Assert.All(packets, entry =>
        {
            Assert.Equal(LogLevel.Debug, entry.Level);
            Assert.Contains(escaped, entry.Message, StringComparison.Ordinal);
            Assert.Contains($"port {port}", entry.Message, StringComparison.Ordinal);
            Assert.Contains("127.0.0.1:", entry.Message, StringComparison.Ordinal);
            Assert.Contains("Raw UDP ADIF", entry.Message, StringComparison.Ordinal);
        });
        Assert.Equal(2, activity.Messages.Count(message => message.Contains(escaped, StringComparison.Ordinal)));

        await lifetime.CancelAsync();
        await listening.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ReportsOccupiedUnicastPortAndKeepsOtherListenerRunning()
    {
        using var occupied = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = true };
        occupied.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
        var occupiedPort = ((IPEndPoint)occupied.Client.LocalEndPoint!).Port;
        var freePort = GetFreePort(occupiedPort);
        var activity = new RecordingActivityLog();
        using var listener = CreateListener(null, [occupiedPort, freePort], activity);
        using var lifetime = new CancellationTokenSource();
        var listening = listener.StartAsync(lifetime.Token);
        Assert.Contains(activity.Messages, m => m.Contains($"Failed to listen on port {occupiedPort}", StringComparison.Ordinal));

        using var sender = new UdpClient(AddressFamily.InterNetwork);
        await sender.SendAsync(Encoding.UTF8.GetBytes(Adif("W1AW")), new IPEndPoint(IPAddress.Loopback, freePort));
        await activity.WaitForAsync("call=W1AW");
        listener.Dispose();
        await listening.WaitAsync(TimeSpan.FromSeconds(5));

        using var rebound = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = true };
        rebound.Client.Bind(new IPEndPoint(IPAddress.Any, freePort));
    }

    private static AdifUdpBroadcastListener CreateListener(int? multicastPort, List<int> ports, RecordingActivityLog activity) =>
        new(new AdifUdpSettings
        {
            Multicast = new AdifMulticastSettings
            {
                Enabled = multicastPort.HasValue,
                Port = multicastPort ?? 2237,
                Group = "239.255.42.42"
            },
            Unicast = new AdifUnicastSettings { Ports = ports }
        }, NullLogger<AdifUdpBroadcastListener>.Instance, activity);

    private static int GetFreePort(int excluded = 0)
    {
        while (true)
        {
            using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            var port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
            if (port != excluded)
                return port;
        }
    }

    private static string Adif(string call) =>
        $"<qso_date:8>20261219<time_on:6>051441<call:{call.Length}>{call}<band:4>70cm<mode:3>SSB<EOR>";

    private static byte[] BuildWsjtxPacket(string adif)
    {
        var id = Encoding.UTF8.GetBytes("WSJT-X");
        var payload = Encoding.UTF8.GetBytes(adif);
        var packet = new byte[20 + id.Length + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(0, 4), 0xADBCCBDA);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4, 4), 3);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8, 4), 12);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12, 4), (uint)id.Length);
        id.CopyTo(packet, 16);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(16 + id.Length, 4), (uint)payload.Length);
        payload.CopyTo(packet, 20 + id.Length);
        return packet;
    }

    private sealed class RecordingActivityLog : IScriptActivityLog
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _waiters = new();

        public void Log(ActivityLogLevel level, string message)
        {
            Messages.Enqueue(message);
            foreach (var (text, waiter) in _waiters)
            {
                if (message.Contains(text, StringComparison.Ordinal))
                    waiter.TrySetResult();
            }
        }

        public Task WaitForAsync(string text)
        {
            var waiter = _waiters.GetOrAdd(text, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            if (Messages.Any(m => m.Contains(text, StringComparison.Ordinal)))
                waiter.TrySetResult();
            return waiter.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class RecordingLogger : ILogger<AdifUdpBroadcastListener>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();
        public LogLevel Level { get; private set; }
        public string Message { get; private set; } = string.Empty;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Level = logLevel;
            Message = formatter(state, exception);
            Entries.Enqueue((logLevel, Message));
        }
    }
}
