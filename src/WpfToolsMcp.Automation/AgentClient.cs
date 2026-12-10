using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using WpfToolsMcp.AgentProtocol;

namespace WpfToolsMcp.Automation;

public sealed class AgentRemoteException : InvalidOperationException
{
    private const string DefaultMessage = "Agent call failed.";

    internal AgentRemoteException(
        string method,
        string? remoteMessage,
        string? remoteDetails,
        string? remoteCode = null)
        : base(GetMessage(remoteMessage))
    {
        Method = method;
        RemoteMessage = remoteMessage;
        RemoteDetails = remoteDetails;
        RemoteCode = remoteCode;
    }

    public string Method { get; }

    public string? RemoteMessage { get; }

    public string? RemoteDetails { get; }

    public string? RemoteCode { get; }

    private static string GetMessage(string? remoteMessage) =>
        string.IsNullOrWhiteSpace(remoteMessage) ? DefaultMessage : remoteMessage;
}

internal sealed class AgentClient : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly TimeSpan DefaultCallTimeout = ResolveDefaultCallTimeout();

    private readonly NamedPipeClientStream _pipe;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private int _disposeStarted;
    private int _faulted;

    private AgentClient(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
    }

    public bool IsConnected
    {
        get
        {
            if (Volatile.Read(ref _faulted) != 0 || Volatile.Read(ref _disposeStarted) != 0)
            {
                return false;
            }

            try
            {
                return _pipe.IsConnected;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }
    }

    public static async Task<AgentClient> ConnectAsync(
        string pipeName,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        int? expectedServerPid = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        if (timeout <= TimeSpan.Zero)
        {
            timeout = TimeSpan.FromSeconds(5);
        }

        var pipe = new NamedPipeClientStream(
            serverName: ".",
            pipeName: pipeName,
            direction: PipeDirection.InOut,
            options: PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            impersonationLevel: TokenImpersonationLevel.Anonymous);

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);
            var client = new AgentClient(pipe);
            if (expectedServerPid is { } expectedPid)
            {
                client.VerifyServerProcessId(expectedPid);
            }

            return client;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            pipe.Dispose();
            throw new TimeoutException(
                $"Agent pipe connection timed out after {timeout.TotalSeconds:0.###}s.");
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    public void VerifyServerProcessId(int expectedPid)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        if (!GetNamedPipeServerProcessId(_pipe.SafePipeHandle, out var serverPid))
        {
            var error = Marshal.GetLastWin32Error();
            PoisonConnection();
            throw new IOException($"Could not verify the process ID of the agent pipe server (Win32 error {error}).");
        }

        if (serverPid != unchecked((uint)expectedPid))
        {
            PoisonConnection();
            throw new UnauthorizedAccessException(
                $"Agent pipe server PID {serverPid} does not match expected target process PID {expectedPid}.");
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    public async Task<T> CallAsync<T>(string method, object? @params, CancellationToken cancellationToken)
    {
        var paramsNode = @params is null ? null : JsonSerializer.SerializeToNode(@params, JsonOptions);
        var result = await CallRawAsync(method, paramsNode, cancellationToken).ConfigureAwait(false);
        T? value;
        try
        {
            value = result is null ? default : result.Deserialize<T>(JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            PoisonConnection();
            throw new InvalidOperationException($"Agent call '{method}' returned an invalid result.", ex);
        }

        if (value is null)
        {
            PoisonConnection();
            throw new InvalidOperationException($"Agent call '{method}' returned null.");
        }

        return value;
    }

    public async Task<JsonNode?> CallRawAsync(string method, JsonNode? @params, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeStarted) != 0, this);

        if (!_pipe.IsConnected)
        {
            throw new InvalidOperationException("Agent pipe is not connected.");
        }

        var request = new AgentRequest(Guid.NewGuid().ToString("N"), method, @params);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
        cts.CancelAfter(DefaultCallTimeout);
        var callToken = cts.Token;

        var lockTaken = false;
        var ioStarted = false;
        var responseReceived = false;
        try
        {
            await _mutex.WaitAsync(callToken).ConfigureAwait(false);
            lockTaken = true;
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeStarted) != 0, this);
            if (Volatile.Read(ref _faulted) != 0 || !_pipe.IsConnected)
            {
                throw new InvalidOperationException("Agent pipe is not connected.");
            }

            ioStarted = true;
            await PipeProtocol.WriteAsync(_pipe, request, callToken).ConfigureAwait(false);
            var response = await PipeProtocol.ReadAsync<AgentResponse>(_pipe, callToken).ConfigureAwait(false);
            responseReceived = true;

            if (!string.Equals(response.Id, request.Id, StringComparison.Ordinal))
            {
                PoisonConnection();
                throw new InvalidOperationException("Agent protocol error: response ID mismatch.");
            }

            if (!response.Ok)
            {
                throw new AgentRemoteException(
                    method,
                    response.Error?.Message,
                    RemoveStackTrace(response.Error?.Details, response.Error?.Message),
                    response.Error?.Code);
            }

            return response.Result;
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(AgentClient));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (ioStarted)
            {
                PoisonConnection();
            }

            throw;
        }
        catch (OperationCanceledException)
        {
            if (ioStarted)
            {
                PoisonConnection();
            }

            throw new TimeoutException(
                $"Agent call '{method}' timed out after {DefaultCallTimeout.TotalSeconds:0.###}s. " +
                "Set WPF_TOOLS_MCP_AGENT_CALL_TIMEOUT_MS to override.");
        }
        catch (Exception) when (
            _disposeCts.IsCancellationRequested &&
            Volatile.Read(ref _faulted) == 0)
        {
            throw new ObjectDisposedException(nameof(AgentClient));
        }
        catch
        {
            if (ioStarted && !responseReceived)
            {
                PoisonConnection();
            }

            throw;
        }
        finally
        {
            if (lockTaken)
            {
                _mutex.Release();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        _disposeCts.Cancel();
        _pipe.Dispose();

        await _mutex.WaitAsync().ConfigureAwait(false);
        // Keep the semaphore held. Disposing it can race callers that are still
        // unwinding from the cancellation above and will release it in finally.
        _disposeCts.Dispose();
    }

    private void PoisonConnection()
    {
        if (Interlocked.Exchange(ref _faulted, 1) != 0)
        {
            return;
        }

        try
        {
            _pipe.Dispose();
        }
        catch
        {
        }

        _ = CompleteFaultedDisposalAsync();
    }

    private async Task CompleteFaultedDisposalAsync()
    {
        try
        {
            await DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static TimeSpan ResolveDefaultCallTimeout()
    {
        var raw = Environment.GetEnvironmentVariable("WPF_TOOLS_MCP_AGENT_CALL_TIMEOUT_MS");
        if (int.TryParse(raw, out var ms) && ms > 0)
        {
            return TimeSpan.FromMilliseconds(ms);
        }

        return TimeSpan.FromSeconds(10);
    }

    /// <summary>
    /// The agent sends the full text of an exception. Stack frames do not help an MCP client, and they fill
    /// its context. Returns null when nothing but the message remains.
    /// </summary>
    internal static string? RemoveStackTrace(string? details, string? message)
    {
        if (details is null)
        {
            return null;
        }

        var lines = details.Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => !line.StartsWith("   at ", StringComparison.Ordinal) && !line.TrimStart().StartsWith("--- End of ", StringComparison.Ordinal));
        var text = string.Join(Environment.NewLine, lines).Trim();
        return text.Length == 0 || (message is not null && text.EndsWith($"Exception: {message.Trim()}", StringComparison.Ordinal) && !text.Contains(" ---> ", StringComparison.Ordinal))
            ? null
            : text;
    }
}
