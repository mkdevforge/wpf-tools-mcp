using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace WpfToolsMcp.McpServer;

/// <summary>Runs on the Hyper-V host and connects MCP clients and scripts to the server in a VM.</summary>
internal sealed class HyperVClient(Guid vmId, int port, string token, ILoggerFactory loggerFactory)
{
    private const uint ConnectTimeoutMs = 5_000;

    private static readonly Uri McpUrl = new("http://localhost/mcp");

    private readonly ILogger _logger = loggerFactory.CreateLogger("WpfToolsMcp.HyperVSocket");

    /// <summary>
    /// Passes MCP messages between stdio and the server in the VM. If the server restarts, for example
    /// after a checkpoint reset, the bridge opens a new MCP session and sends the message again.
    /// </summary>
    public async Task RunStdioAsync(CancellationToken cancellationToken)
    {
        using var http = CreateHttpClient();
        await using var stdio = new StdioServerTransport("wpf-tools-mcp", loggerFactory);
        await using var bridge = new Bridge(http, stdio, loggerFactory, _logger);

        var pending = new HashSet<Task>();
        await foreach (var message in stdio.MessageReader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            // Requests run at the same time, so that a cancellation can reach the server.
            pending.RemoveWhere(task => task.IsCompleted);
            pending.Add(bridge.ForwardAsync(message, cancellationToken));
        }
    }

    /// <summary>Forwards a loopback TCP port to the server in the VM until the process ends.</summary>
    public async Task RunTunnelAsync(int tunnelPort, CancellationToken cancellationToken)
    {
        using var listener = new TcpListener(IPAddress.Loopback, tunnelPort);
        listener.Start();
        while (true)
        {
            var client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            _ = ForwardConnectionAsync(client, cancellationToken);
        }
    }

    private async Task ForwardConnectionAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                await using var remote = await ConnectAsync(cancellationToken).ConfigureAwait(false);
                var local = client.GetStream();
                await Task.WhenAny(
                    local.CopyToAsync(remote, cancellationToken),
                    remote.CopyToAsync(local, cancellationToken)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                _logger.LogWarning("A connection to the VM failed: {Message}", ex.Message);
            }
        }
    }

    private HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, cancellationToken) => await ConnectAsync(cancellationToken).ConfigureAwait(false)
        };
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    private async Task<NetworkStream> ConnectAsync(CancellationToken cancellationToken)
    {
        var socket = HyperVEndPoint.CreateSocket();
        try
        {
            socket.SetRawSocketOption(HyperVEndPoint.ProtocolLevel, HyperVEndPoint.ConnectTimeoutOption, BitConverter.GetBytes(ConnectTimeoutMs));
            // ConnectAsync uses ConnectEx, which fails for a Hyper-V socket that is not bound.
            await Task.Run(() => socket.Connect(HyperVEndPoint.ToVm(vmId, port)), cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (SocketException ex)
        {
            socket.Dispose();
            throw new IOException(
                ex.SocketErrorCode == SocketError.AccessDenied
                    ? "Windows refused the Hyper-V socket. Run 'wpf-tools-mcp vm setup' again as administrator to register it on this computer."
                    : $"The WPF Tools MCP server in the VM does not answer. Check that the VM runs and that the QA user is logged on. ({ex.Message})",
                ex);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private sealed class Bridge(HttpClient http, StdioServerTransport stdio, ILoggerFactory loggerFactory, ILogger logger) : IAsyncDisposable
    {
        private readonly SemaphoreSlim _connectLock = new(1, 1);
        private Connection? _connection;
        private JsonRpcRequest? _initialize;

        public async Task ForwardAsync(JsonRpcMessage message, CancellationToken cancellationToken)
        {
            if (message is JsonRpcRequest { Method: RequestMethods.Initialize } initialize)
            {
                _initialize = initialize;
            }

            try
            {
                var connection = await GetConnectionAsync(null, message, cancellationToken).ConfigureAwait(false);
                try
                {
                    await connection.Transport.SendMessageAsync(message, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (IsSessionLost(ex) && message != _initialize)
                {
                    // The server did not run this message, because it does not know the session.
                    logger.LogInformation("The server in the VM restarted. Opening a new MCP session.");
                    connection = await GetConnectionAsync(connection, message, cancellationToken).ConfigureAwait(false);
                    await connection.Transport.SendMessageAsync(message, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "A message did not reach the server in the VM.");
                if (message is JsonRpcRequest request)
                {
                    await stdio.SendMessageAsync(
                        new JsonRpcError
                        {
                            Id = request.Id,
                            Error = new JsonRpcErrorDetail { Code = (int)McpErrorCode.InternalError, Message = GetReason(ex) }
                        },
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_connection is not null)
            {
                await _connection.Transport.DisposeAsync().ConfigureAwait(false);
            }

            _connectLock.Dispose();
        }

        private static bool IsSessionLost(Exception exception) =>
            exception is HttpRequestException { StatusCode: HttpStatusCode.NotFound };

        private static string GetReason(Exception exception)
        {
            for (var current = exception; current is not null; current = current.InnerException)
            {
                if (current is IOException)
                {
                    return current.Message;
                }
            }

            return exception.Message;
        }

        /// <summary>Returns the open connection, or a new one if <paramref name="lost"/> is the open connection.</summary>
        private async Task<Connection> GetConnectionAsync(Connection? lost, JsonRpcMessage message, CancellationToken cancellationToken)
        {
            await _connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_connection is { Ended: false } && _connection != lost)
                {
                    return _connection;
                }

                if (_connection is { } previous)
                {
                    // Do not wait: the transport tries to tell the server, which can be down.
                    _connection = null;
                    _ = previous.Transport.DisposeAsync().AsTask();
                }

                var transport = await new HttpClientTransport(
                    new HttpClientTransportOptions { Endpoint = McpUrl, TransportMode = HttpTransportMode.StreamableHttp },
                    http,
                    loggerFactory).ConnectAsync(cancellationToken).ConfigureAwait(false);
                var connection = new Connection(transport);
                if (_initialize is not null && message != _initialize)
                {
                    // The MCP client has its answer to "initialize" already, so this one stays here.
                    connection.HiddenResponse = _initialize.Id;
                    await transport.SendMessageAsync(_initialize, cancellationToken).ConfigureAwait(false);
                    await transport.SendMessageAsync(
                        new JsonRpcNotification { Method = NotificationMethods.InitializedNotification },
                        cancellationToken).ConfigureAwait(false);
                }

                _ = PumpToClientAsync(connection, cancellationToken);
                _connection = connection;
                return connection;
            }
            finally
            {
                _connectLock.Release();
            }
        }

        private async Task PumpToClientAsync(Connection connection, CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var message in connection.Transport.MessageReader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (connection.HiddenResponse is { } hidden && message is JsonRpcMessageWithId response && response.Id.Equals(hidden))
                    {
                        connection.HiddenResponse = null;
                        continue;
                    }

                    await stdio.SendMessageAsync(message, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException or IOException or HttpRequestException)
            {
                logger.LogDebug(ex, "The connection to the server in the VM ended.");
            }
            finally
            {
                // The transport closes itself when the server goes away. The next message opens a new one.
                connection.Ended = true;
            }
        }

        private sealed class Connection(ITransport transport)
        {
            public ITransport Transport { get; } = transport;

            public RequestId? HiddenResponse { get; set; }

            public volatile bool Ended;
        }
    }
}
