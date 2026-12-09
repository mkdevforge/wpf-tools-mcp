using System.Globalization;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WpfToolsMcp.Automation;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.McpServer;

/// <summary>
/// Lets one MCP client at a time use a VM, because the VM has one desktop, one mouse, and one keyboard.
/// The first client that calls a tool gets the lease. It ends when the client releases it, disconnects,
/// or does not call a tool for <see cref="IdleLimit"/>.
/// </summary>
internal sealed class VmLease(TimeProvider time)
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(5);

    /// <summary>A client can lose its event stream for a moment and open it again.</summary>
    public static readonly TimeSpan ReconnectLimit = TimeSpan.FromSeconds(10);

    public const string SessionHeader = "Mcp-Session-Id";

    /// <summary>These tools do not touch the desktop. A client that waits can see who has the lease.</summary>
    private static readonly HashSet<string> OpenTools = new(StringComparer.Ordinal)
    {
        "get_server_environment",
        "list_sessions",
        "vm_lease"
    };

    private readonly Lock _lock = new();
    private readonly Dictionary<string, int> _eventStreams = new(StringComparer.Ordinal);
    private Holder? _holder;

    public static McpRequestFilter<CallToolRequestParams, CallToolResult> CreateCallToolFilter(VmLease lease) =>
        next => async (context, cancellationToken) =>
        {
            if (context.Params is not { } call || OpenTools.Contains(call.Name))
            {
                return await next(context, cancellationToken).ConfigureAwait(false);
            }

            var client = GetClientName(context.Server);
            using (lease.StartCall(context.Server.SessionId ?? "", client))
            {
                SessionManager.CurrentClient.Value = client;
                return await next(context, cancellationToken).ConfigureAwait(false);
            }
        };

    public static string GetClientName(ModelContextProtocol.Server.McpServer server) =>
        server.ClientInfo is { } client ? $"{client.Title ?? client.Name} {client.Version}".Trim() : "unknown client";

    /// <summary>Watches the HTTP requests to learn when a client disconnects.</summary>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var sessionId = context.Request.Headers[SessionHeader].ToString();
        if (sessionId.Length > 0 && HttpMethods.IsGet(context.Request.Method))
        {
            OpenEventStream(sessionId);
            try
            {
                await next(context).ConfigureAwait(false);
            }
            finally
            {
                CloseEventStream(sessionId);
            }

            return;
        }

        await next(context).ConfigureAwait(false);
        if (sessionId.Length > 0 && HttpMethods.IsDelete(context.Request.Method))
        {
            Release(sessionId);
        }
    }

    /// <summary>Takes or extends the lease for the duration of a tool call.</summary>
    public IDisposable StartCall(string sessionId, string clientName)
    {
        lock (_lock)
        {
            var holder = GetHolder();
            if (holder is not null && holder.SessionId != sessionId)
            {
                throw new InvalidOperationException($"vm_busy: {Describe(holder)}");
            }

            holder ??= SetHolder(sessionId, clientName);
            holder.LastCall = time.GetUtcNow();
            // A client that calls a tool is not gone, even if it did not open its event stream again.
            holder.Disconnected = null;
            holder.ActiveCalls++;
            return new Call(this, holder);
        }
    }

    public VmLeaseInfo? GetInfo(string? sessionId)
    {
        lock (_lock)
        {
            return GetHolder() is { } holder
                ? new VmLeaseInfo(Held: true, holder.ClientName, holder.Since, holder.LastCall, holder.SessionId == sessionId)
                : null;
        }
    }

    public void TakeOver(string sessionId, string clientName)
    {
        lock (_lock)
        {
            if (GetHolder()?.SessionId != sessionId)
            {
                SetHolder(sessionId, clientName);
            }
        }
    }

    public void Release(string sessionId)
    {
        lock (_lock)
        {
            if (_holder?.SessionId == sessionId)
            {
                _holder = null;
            }
        }
    }

    internal void OpenEventStream(string sessionId)
    {
        lock (_lock)
        {
            _eventStreams[sessionId] = _eventStreams.GetValueOrDefault(sessionId) + 1;
            if (_holder?.SessionId == sessionId)
            {
                _holder.Disconnected = null;
            }
        }
    }

    internal void CloseEventStream(string sessionId)
    {
        lock (_lock)
        {
            if (--_eventStreams[sessionId] > 0)
            {
                return;
            }

            _eventStreams.Remove(sessionId);
            if (_holder?.SessionId == sessionId)
            {
                _holder.Disconnected = time.GetUtcNow();
            }
        }
    }

    private Holder SetHolder(string sessionId, string clientName)
    {
        var now = time.GetUtcNow();
        return _holder = new Holder(sessionId, clientName, now) { LastCall = now };
    }

    private Holder? GetHolder()
    {
        if (_holder is { ActiveCalls: 0 } holder)
        {
            var now = time.GetUtcNow();
            if (now - holder.LastCall >= IdleLimit ||
                (holder.Disconnected is { } disconnected &&
                 now - disconnected >= ReconnectLimit &&
                 now - holder.LastCall >= ReconnectLimit))
            {
                _holder = null;
            }
        }

        return _holder;
    }

    private string Describe(Holder holder)
    {
        var since = holder.Since.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
        var activity = holder.ActiveCalls > 0
            ? "A tool call runs now."
            : $"Its last tool call was {(int)(time.GetUtcNow() - holder.LastCall).TotalSeconds} seconds ago.";
        return $"Another MCP client ({holder.ClientName}) uses this VM since {since}. {activity} " +
            $"The VM is free when that client disconnects or makes no call for {IdleLimit.TotalMinutes:F0} minutes. " +
            "Only if the user tells you to take the VM from that client, call vm_lease with action 'takeOver'.";
    }

    private void EndCall(Holder holder)
    {
        lock (_lock)
        {
            holder.ActiveCalls--;
            holder.LastCall = time.GetUtcNow();
        }
    }

    private sealed class Holder(string sessionId, string clientName, DateTimeOffset since)
    {
        public string SessionId { get; } = sessionId;

        public string ClientName { get; } = clientName;

        public DateTimeOffset Since { get; } = since;

        public DateTimeOffset LastCall { get; set; }

        public DateTimeOffset? Disconnected { get; set; }

        public int ActiveCalls { get; set; }
    }

    private sealed class Call(VmLease lease, Holder holder) : IDisposable
    {
        public void Dispose() => lease.EndCall(holder);
    }
}
