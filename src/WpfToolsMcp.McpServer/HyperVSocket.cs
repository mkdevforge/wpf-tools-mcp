using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.Logging;

namespace WpfToolsMcp.McpServer;

/// <summary>
/// The address of a Hyper-V socket. These sockets connect a Hyper-V host and its VMs without a network.
/// Windows lets a normal host user connect only if the service ID is in the host registry under
/// GuestCommunicationServices. "wpf-tools-mcp vm setup" registers it.
/// </summary>
internal sealed class HyperVEndPoint(Guid vmId, Guid serviceId) : EndPoint
{
    public const AddressFamily Family = (AddressFamily)34;

    /// <summary>HV_PROTOCOL_RAW, which is also the level of the socket options.</summary>
    public const int ProtocolLevel = 1;

    /// <summary>HVSOCKET_CONNECT_TIMEOUT, in milliseconds.</summary>
    public const int ConnectTimeoutOption = 1;

    private const int AddressSize = 36;
    private const int VmIdOffset = 4;
    private const int ServiceIdOffset = 20;

    /// <summary>In a VM, accepts connections only from the host of the VM (HV_GUID_PARENT).</summary>
    private static readonly Guid Parent = new("a42e7cda-d03f-480c-9cc2-a4de20abb878");

    public Guid VmId { get; } = vmId;

    public Guid ServiceId { get; } = serviceId;

    public override AddressFamily AddressFamily => Family;

    public static HyperVEndPoint FromHost(int port) => new(Parent, GetServiceId(port));

    public static HyperVEndPoint ToVm(Guid vmId, int port) => new(vmId, GetServiceId(port));

    /// <summary>Hyper-V reserves this GUID template for port numbers.</summary>
    public static Guid GetServiceId(int port) =>
        new(port.ToString("x8", CultureInfo.InvariantCulture) + "-facb-11e6-bd58-64006a7986d3");

    public static Socket CreateSocket() => new(Family, SocketType.Stream, (ProtocolType)ProtocolLevel);

    public override SocketAddress Serialize()
    {
        var address = new SocketAddress(Family, AddressSize);
        address.Buffer.Span[2..AddressSize].Clear();
        VmId.TryWriteBytes(address.Buffer.Span[VmIdOffset..]);
        ServiceId.TryWriteBytes(address.Buffer.Span[ServiceIdOffset..]);
        return address;
    }

    public override EndPoint Create(SocketAddress socketAddress)
    {
        var bytes = socketAddress.Buffer.Span;
        return new HyperVEndPoint(
            new Guid(bytes.Slice(VmIdOffset, 16)),
            new Guid(bytes.Slice(ServiceIdOffset, 16)));
    }

    public override string ToString() => $"hyperv:{VmId}:{ServiceId}";
}

/// <summary>Lets Kestrel listen on a <see cref="HyperVEndPoint"/>.</summary>
internal sealed class HyperVListenerFactory(ILoggerFactory loggerFactory) : IConnectionListenerFactory, IConnectionListenerFactorySelector
{
    public bool CanBind(EndPoint endpoint) => endpoint is HyperVEndPoint;

    public ValueTask<IConnectionListener> BindAsync(EndPoint endpoint, CancellationToken cancellationToken = default)
    {
        var socket = HyperVEndPoint.CreateSocket();
        try
        {
            socket.Bind(endpoint);
            socket.Listen();
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return ValueTask.FromResult<IConnectionListener>(new Listener(endpoint, socket, loggerFactory));
    }

    private sealed class Listener(EndPoint endPoint, Socket socket, ILoggerFactory loggerFactory) : IConnectionListener
    {
        private readonly ILogger _logger = loggerFactory.CreateLogger("WpfToolsMcp.HyperVSocket");
        private readonly SocketConnectionContextFactory _connections = new(
            new SocketConnectionFactoryOptions(),
            loggerFactory.CreateLogger("WpfToolsMcp.HyperVSocket"));

        public EndPoint EndPoint => endPoint;

        public async ValueTask<ConnectionContext?> AcceptAsync(CancellationToken cancellationToken = default)
        {
            var consecutiveFailures = 0;
            while (true)
            {
                try
                {
                    return _connections.Create(await socket.AcceptAsync(cancellationToken).ConfigureAwait(false));
                }
                catch (ObjectDisposedException)
                {
                    return null;
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.OperationAborted)
                {
                    return null;
                }
                catch (SocketException ex)
                {
                    // The client disconnected before accept completed, or the socket hit a transient error.
                    consecutiveFailures++;
                    if (consecutiveFailures >= 5)
                    {
                        _logger.LogWarning(ex, "Hyper-V socket accept failed ({Count} consecutive errors).", consecutiveFailures);
                    }

                    var delayMs = Math.Min(1000, 10 << Math.Min(consecutiveFailures - 1, 7));
                    try
                    {
                        await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return null;
                    }
                }
            }
        }

        public ValueTask UnbindAsync(CancellationToken cancellationToken = default)
        {
            socket.Dispose();
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            socket.Dispose();
            _connections.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
