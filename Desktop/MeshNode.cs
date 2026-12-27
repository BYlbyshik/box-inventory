using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace BoxInventory.Windows;

internal sealed class MeshNode : IDisposable
{
    private readonly string _phrase;
    private readonly IMeshJournal _journal;
    private readonly Action<bool> _completed;
    private readonly TcpListener _server;
    private readonly UdpClient _discovery;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0, 1), _incoming = new(3), _outgoing = new(2);
    private readonly string _instance = Guid.NewGuid().ToString();
    private readonly byte[] _offer;
    private readonly Dictionary<IPAddress, long> _attempts = [];
    private volatile Network[] _networks = [];
    private bool _disposed;

    internal MeshNode(string phrase, IMeshJournal journal, Action<bool> completed)
    {
        _phrase = phrase;
        _journal = journal;
        _completed = completed;
        _server = new TcpListener(IPAddress.Any, 0);
        _discovery = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            _server.Start(8);
            _offer = Encoding.ASCII.GetBytes($"{MeshProtocol.Version} {_instance} {((IPEndPoint)_server.LocalEndpoint).Port}");
            _discovery.ExclusiveAddressUse = false;
            _discovery.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _discovery.EnableBroadcast = true;
            _discovery.Client.Bind(new IPEndPoint(IPAddress.Any, MeshProtocol.DiscoveryPort));
        }
        catch
        {
            _server.Stop();
            _discovery.Dispose();
            throw;
        }
    }

    internal void Start()
    {
        _ = Task.Run(AnnounceAsync);
        _ = Task.Run(DiscoverAsync);
        _ = Task.Run(ListenAsync);
    }

    internal void Poke()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    private async Task AnnounceAsync()
    {
        CancellationToken stop = _stop.Token;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                _networks = Networks();
                foreach (uint address in _networks.Select(nic => nic.Broadcast).Distinct())
                {
                    var target = new IPEndPoint(Address(address), MeshProtocol.DiscoveryPort);
                    try { await _discovery.SendAsync(_offer, target, stop); }
                    catch (SocketException) { }
                }
                await _wake.WaitAsync(TimeSpan.FromSeconds(3), stop);
            }
            catch (Exception error) when (error is ObjectDisposedException or OperationCanceledException) { return; }
            catch (NetworkInformationException)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(3), stop); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task DiscoverAsync()
    {
        CancellationToken stop = _stop.Token;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult packet = await _discovery.ReceiveAsync(stop);
                var address = packet.RemoteEndPoint.Address;
                if (packet.Buffer.Length > 128 || !IsLocal(address)) continue;
                string[] fields = Encoding.ASCII.GetString(packet.Buffer).Split(' ');
                if (fields.Length != 3 || fields[0] != MeshProtocol.Version || fields[1] == _instance
                    || !MeshProtocol.IsId(fields[1]) || !int.TryParse(fields[2], out int port) || port is < 1 or > 65535)
                    continue;
                const int delay = 6_000;
                long now = Environment.TickCount64;
                if (_attempts.TryGetValue(address, out long previous) && now - previous < delay) continue;
                if (_attempts.Count >= 128)
                {
                    foreach (var old in _attempts.Where(entry => now - entry.Value >= delay).Select(entry => entry.Key).ToArray())
                        _attempts.Remove(old);
                }
                if (_attempts.Count >= 128 || !_outgoing.Wait(0)) continue;
                _attempts[address] = now;
                var target = new IPEndPoint(address, port);
                _ = Task.Run(() => Transfer(new TcpClient(AddressFamily.InterNetwork), target, _outgoing));
            }
            catch (Exception error) when (error is ObjectDisposedException or OperationCanceledException) { return; }
            catch (SocketException) { if (stop.IsCancellationRequested) return; }
        }
    }

    private async Task ListenAsync()
    {
        CancellationToken stop = _stop.Token;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                TcpClient connection = await _server.AcceptTcpClientAsync(stop);
                if (connection.Client.RemoteEndPoint is IPEndPoint remote && IsLocal(remote.Address) && _incoming.Wait(0))
                    _ = Task.Run(() => Transfer(connection, null, _incoming));
                else connection.Dispose();
            }
            catch (Exception error) when (error is ObjectDisposedException or OperationCanceledException or SocketException) { return; }
        }
    }

    private async Task Transfer(TcpClient connection, IPEndPoint? target, SemaphoreSlim slots)
    {
        bool success = false;
        try
        {
            using (connection)
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
            {
                limit.CancelAfter(TimeSpan.FromMinutes(3));
                using var lifetime = limit.Token.Register(connection.Dispose);
                if (target != null)
                {
                    using var connect = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
                    connect.CancelAfter(TimeSpan.FromSeconds(3));
                    await connection.ConnectAsync(target.Address, target.Port, connect.Token);
                }
                connection.ReceiveTimeout = 20_000;
                connection.SendTimeout = 20_000;
                MeshProtocol.Exchange(connection.GetStream(), _phrase, target != null, _journal);
                success = true;
            }
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException
            or ObjectDisposedException or Org.BouncyCastle.Crypto.CryptoException
            or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException
            or InvalidOperationException or ArgumentException or FormatException or UnauthorizedAccessException)
        {
            // A mismatched phrase or interrupted session does not block the next discovery attempt.
        }
        finally
        {
            slots.Release();
            if (!_stop.IsCancellationRequested) _completed(success);
        }
    }

    private bool IsLocal(IPAddress address) => address.AddressFamily == AddressFamily.InterNetwork
        && _networks.Any(network => (Number(address) & network.Mask) == (network.Own & network.Mask));

    private static Network[] Networks()
    {
        var networks = new List<Network>();
        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (UnicastIPAddressInformation item in nic.GetIPProperties().UnicastAddresses)
            {
                if (item.Address.AddressFamily != AddressFamily.InterNetwork || item.IPv4Mask == null) continue;
                uint own = Number(item.Address), mask = Number(item.IPv4Mask);
                if (mask != 0 && mask != uint.MaxValue) networks.Add(new(own, mask));
            }
        }
        return networks.ToArray();
    }

    private static uint Number(IPAddress address) => BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes());

    private static IPAddress Address(uint address)
    {
        Span<byte> data = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(data, address);
        return new IPAddress(data);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _discovery.Dispose();
        _server.Stop();
    }

    private sealed record Network(uint Own, uint Mask)
    {
        internal uint Broadcast => Own | ~Mask;
    }
}
