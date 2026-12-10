using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.Runtime.InteropServices;
using System.Text.Json;
using WpfToolsMcp.Automation;
using WpfToolsMcp.McpServer;
using WpfToolsMcp.McpServer.Tools;
using WpfToolsMcp.McpServer.Subscriptions;

EnablePerMonitorV2DpiAwareness();

ServerOptions options;
try
{
    options = ServerOptions.Parse(args, Environment.GetEnvironmentVariable);
    // Clear the bearer token from the process environment so launched apps and injectors never inherit it.
    Environment.SetEnvironmentVariable("WPF_TOOLS_MCP_HTTP_TOKEN", null);
    ClientPathMap.Current = new ClientPathMap(options.PathMappings);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine($"wpf-tools-mcp: {ex.Message}");
    return 2;
}

ArtifactLocations.Configure(options.ArtifactDirectory);

if (options.HyperVVmId is { } vmId)
{
    await ConnectToVmAsync(options, vmId);
}
else if (options.Transport is ServerTransport.Http or ServerTransport.HyperV)
{
    await RunHttpAsync(options);
}
else
{
    var builder = Host.CreateApplicationBuilder(options.HostArgs);
    ConfigureLogging(builder.Logging);
    AddMcpServer(builder.Services, options.Profile).WithStdioServerTransport();
    await builder.Build().RunAsync();
}

return 0;

static async Task ConnectToVmAsync(ServerOptions options, Guid vmId)
{
    const int artifactDays = 14;
    using var loggerFactory = LoggerFactory.Create(ConfigureLogging);
    // "vm setup" made this folder for the files that come back from the VM.
    using var stopping = new CancellationTokenSource();
    var cleanup = Task.Run(() => OldArtifacts.Delete(
        Path.Combine(options.SharedFolder!, "artifacts"),
        artifactDays,
        loggerFactory.CreateLogger("WpfToolsMcp.Artifacts"),
        stopping.Token));
    var client = new HyperVClient(vmId, options.HyperVPort, options.HttpToken!, options.SharedFolder!, loggerFactory);
    await client.RunStdioAsync(CancellationToken.None);
    await stopping.CancelAsync();
    await cleanup;
}

static async Task RunHttpAsync(ServerOptions options)
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = options.HostArgs });
    ConfigureLogging(builder.Logging);
    if (options.Transport == ServerTransport.HyperV)
    {
        builder.Services.AddSingleton<IConnectionListenerFactory, HyperVListenerFactory>();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(HyperVEndPoint.FromHost(options.HyperVPort)));
    }
    else
    {
        builder.WebHost.UseUrls(options.HttpUrl.GetLeftPart(UriPartial.Authority));
    }

    var lease = new VmLease(TimeProvider.System);
    builder.Services.AddSingleton(lease);
    // This filter runs inside the error filter, which turns its exception into a tool error.
    AddMcpServer(builder.Services, options.Profile)
        .WithRequestFilters(filters => filters.AddCallToolFilter(VmLease.CreateCallToolFilter(lease)))
        .WithTools<VmLeaseTools>(ToolSerializerOptions.Value)
        .WithHttpTransport();

    var app = builder.Build();
    var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("WpfToolsMcp.Http");
    if (options is { ArtifactDays: { } days, ArtifactDirectory: { } artifacts })
    {
        _ = Task.Run(() => OldArtifacts.Delete(artifacts, days, logger, app.Lifetime.ApplicationStopping));
    }

    var guard = new HttpAccessGuard(options.HttpToken, logger, HttpAccessGuard.GetAllowedHosts(options));
    app.Use(guard.InvokeAsync);
    var mcpPath = options.HttpUrl.AbsolutePath;
    app.Use((context, next) =>
        context.Request.Path.Equals(mcpPath, StringComparison.OrdinalIgnoreCase)
            ? lease.InvokeAsync(context, next)
            : next(context));
    app.MapMcp(mcpPath);
    if (options.Transport == ServerTransport.HyperV)
    {
        app.MapVmFiles(options.PathMappings[0].ServerPath, lease);
    }

    logger.LogInformation(
        "Listening for MCP clients on {Url} ({Access}).",
        options.Transport == ServerTransport.HyperV ? $"Hyper-V socket port {options.HyperVPort}" : options.HttpUrl,
        options.HttpToken is null ? "loopback only, no token" : "bearer token required");
    foreach (var mapping in ClientPathMap.Current.Mappings)
    {
        logger.LogInformation("Path mapping: server {ServerPath} = client {ClientPath}.", mapping.ServerPath, mapping.ClientPath);
    }

    await app.RunAsync();
}

static void ConfigureLogging(ILoggingBuilder logging) =>
    logging.AddConsole(consoleLogOptions =>
    {
        consoleLogOptions.LogToStandardErrorThreshold = LogLevel.Trace;
    });

static IMcpServerBuilder AddMcpServer(IServiceCollection services, ToolProfile profile)
{
    services.AddSingleton<SessionManager>();
    services.AddSingleton<SubscriptionManager>();

    var mcpBuilder = services
        .AddMcpServer()
        .WithRequestFilters(filters =>
        {
            filters.AddListToolsFilter(McpToolOutputSchema.CreateListToolsFilter());
            filters.AddListToolsFilter(WaitToolSchema.CreateListToolsFilter());
            filters.AddListToolsFilter(DiagnosticSnapshotToolSchema.CreateListToolsFilter());
            filters.AddListToolsFilter(RealizeItemToolSchema.CreateListToolsFilter());
            filters.AddListToolsFilter(ToolDurationFilter.CreateListToolsFilter());
            filters.AddCallToolFilter(ToolDurationFilter.CreateCallToolFilter());
            filters.AddCallToolFilter(McpToolErrorFilter.CreateCallToolFilter());
            filters.AddCallToolFilter(UnknownArgumentFilter.CreateCallToolFilter());
            filters.AddCallToolFilter(ScreenshotImageFilter.CreateCallToolFilter());
        });
    if (profile == ToolProfile.Diagnostics)
    {
        mcpBuilder.WithToolsFromAssembly(serializerOptions: ToolSerializerOptions.Value);
    }
    else
    {
        mcpBuilder.WithTools((IEnumerable<Type>)CoreToolRegistry.ToolTypes, ToolSerializerOptions.Value);
    }

    return mcpBuilder;
}

static void EnablePerMonitorV2DpiAwareness()
{
    if (!OperatingSystem.IsWindows())
    {
        return;
    }

    try
    {
        _ = SetProcessDpiAwarenessContext(new IntPtr(-4)); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
    }
    catch
    {
    }
}

[DllImport("user32.dll", SetLastError = true)]
static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);
