using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using WpfToolsMcp.Contracts;
using WpfToolsMcp.McpServer;
using WpfToolsMcp.McpServer.Tools;

namespace WpfToolsMcp.SnapshotTests;

[TestFixture]
public sealed class VmLeaseTests
{
    private readonly ManualTime _time = new();
    private VmLease _lease = null!;

    [SetUp]
    public void CreateLease() => _lease = new VmLease(_time);

    [Test]
    public void A_second_client_learns_who_uses_the_vm()
    {
        _lease.StartCall("a", "claude-code 2.0").Dispose();
        _time.Advance(TimeSpan.FromSeconds(42));

        var error = Assert.Throws<InvalidOperationException>(() => _lease.StartCall("b", "other"));

        Assert.That(error!.Message, Does.StartWith("vm_busy: ").And.Contains("claude-code 2.0").And.Contains("42 seconds ago"));
        Assert.That(_lease.GetInfo("a")!.HeldByYou, Is.True);
        Assert.That(_lease.GetInfo("b")!.HeldByYou, Is.False);
    }

    [Test]
    public void The_lease_ends_after_the_idle_limit_but_not_during_a_call()
    {
        var call = _lease.StartCall("a", "a");
        _time.Advance(VmLease.IdleLimit * 2);
        Assert.That(() => _lease.StartCall("b", "b"), NUnit.Framework.Throws.InvalidOperationException);

        call.Dispose();
        Assert.That(() => _lease.StartCall("b", "b"), NUnit.Framework.Throws.InvalidOperationException);

        _time.Advance(VmLease.IdleLimit);
        _lease.StartCall("b", "b").Dispose();
        Assert.That(_lease.GetInfo("b")!.HeldByYou, Is.True);
    }

    [Test]
    public void The_lease_ends_soon_after_the_client_disconnects_and_survives_a_reconnect()
    {
        _lease.OpenEventStream("a");
        _lease.StartCall("a", "a").Dispose();
        _lease.CloseEventStream("a");
        _lease.OpenEventStream("a");
        _time.Advance(VmLease.ReconnectLimit);
        Assert.That(_lease.GetInfo("a"), Is.Not.Null);

        // A call after the disconnect shows that the client is still there.
        _lease.CloseEventStream("a");
        _lease.StartCall("a", "a").Dispose();
        _time.Advance(VmLease.ReconnectLimit);
        Assert.That(_lease.GetInfo("a"), Is.Not.Null);

        _lease.OpenEventStream("a");
        _lease.CloseEventStream("a");
        Assert.That(_lease.GetInfo("a"), Is.Not.Null);
        _time.Advance(VmLease.ReconnectLimit);
        Assert.That(_lease.GetInfo("a"), Is.Null);
    }

    [Test]
    public void A_take_over_moves_the_lease_and_a_late_call_of_the_old_client_does_not_change_it()
    {
        var call = _lease.StartCall("a", "a");
        _lease.TakeOver("b", "b");
        call.Dispose();

        Assert.That(() => _lease.StartCall("a", "a"), NUnit.Framework.Throws.InvalidOperationException);
        _lease.Release("a");
        Assert.That(_lease.GetInfo("b")!.HeldByYou, Is.True);
        _lease.Release("b");
        _lease.StartCall("a", "a").Dispose();
    }

    [Test]
    public async Task Http_clients_share_the_server_one_at_a_time()
    {
        const string token = "vm-lease-test-token-0123456789abcdef";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await using var server = await HttpTransportTests.HttpServerProcess.StartAsync(token, cts.Token, toolProfile: "core");
        await using var second = await McpTestContext.ConnectHttpAsync(server.Endpoint, token, cts.Token);
        await using (var first = await McpTestContext.ConnectHttpAsync(server.Endpoint, token, cts.Token))
        {
            // The call fails, but it needs the desktop, so it takes the lease.
            Assert.That(await GetErrorCodeAsync(first, cts.Token), Is.EqualTo("stale_session"));
            Assert.That(await GetErrorCodeAsync(second, cts.Token), Is.EqualTo("vm_busy"));

            var environment = await second.CallToolAsync<GetServerEnvironmentResponse>("get_server_environment", cancellationToken: cts.Token);
            Assert.That(environment.VmLease, Is.Not.Null);
            Assert.That(environment.VmLease!.Held, Is.True);
            Assert.That(environment.VmLease!.HeldByYou, Is.False);

            await first.CallToolAsync<VmLeaseResponse>("vm_lease", new Dictionary<string, object?> { ["action"] = "release" }, cts.Token);
            environment = await second.CallToolAsync<GetServerEnvironmentResponse>("get_server_environment", cancellationToken: cts.Token);
            Assert.That(environment.VmLease, Is.EqualTo(VmLeaseInfo.Free));
            Assert.That(await GetErrorCodeAsync(second, cts.Token), Is.EqualTo("stale_session"));
            Assert.That(await GetErrorCodeAsync(first, cts.Token), Is.EqualTo("vm_busy"));

            await first.CallToolAsync<VmLeaseResponse>("vm_lease", new Dictionary<string, object?> { ["action"] = "takeOver" }, cts.Token);
            Assert.That(await GetErrorCodeAsync(second, cts.Token), Is.EqualTo("vm_busy"));
        }

        // The first client is gone, so the second one gets the VM at once.
        Assert.That(await GetErrorCodeAsync(second, cts.Token), Is.EqualTo("stale_session"));
    }

    /// <summary>
    /// "vm check" stops if another client uses the VM. It reads the vmLease of get_server_environment,
    /// so the test gives the script the JSON that the server writes.
    /// </summary>
    [Test]
    public async Task The_vm_check_is_busy_only_when_another_client_has_the_lease()
    {
        var since = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        JsonNode Lease(VmLeaseInfo info) => JsonSerializer.SerializeToNode(info, ToolSerializerOptions.Value)!;
        var cases = new (string Name, JsonObject Environment, bool Busy)[]
        {
            ("free", new() { ["vmLease"] = Lease(VmLeaseInfo.Free) }, false),
            ("another client", new() { ["vmLease"] = Lease(new VmLeaseInfo(true, "claude-code 2.0", since, since, HeldByYou: false)) }, true),
            ("this client", new() { ["vmLease"] = Lease(new VmLeaseInfo(true, "check", since, since, HeldByYou: true)) }, false),
            ("no lease", new(), false),
            ("null lease", new() { ["vmLease"] = null }, false),
            // A server before preview.32 reports a lease only while a client has it, and without "held".
            ("older server", new() { ["vmLease"] = new JsonObject { ["clientName"] = "claude-code 2.0", ["sinceUtc"] = since, ["lastCallUtc"] = since, ["heldByYou"] = false } }, true)
        };

        var script = """
            $ErrorActionPreference = 'Stop'
            . $env:WPF_QA_COMMON_SCRIPT
            foreach ($environment in ($env:WPF_QA_ENVIRONMENTS | ConvertFrom-Json)) {
                $lease = Get-QaOtherLeaseHolder $environment
                if ($lease) { "busy $($lease.clientName) $($lease.sinceUtc.ToUniversalTime().ToString('HH:mm', [cultureinfo]::InvariantCulture))" } else { 'free' }
            }
            """;
        var start = new ProcessStartInfo("pwsh") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", script })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["WPF_QA_COMMON_SCRIPT"] = Path.Combine(RepoRoot.Find(), "scripts", "vm", "WpfQaVm.Common.ps1");
        start.Environment["WPF_QA_ENVIRONMENTS"] = new JsonArray(cases.Select(c => (JsonNode)c.Environment).ToArray()).ToJsonString();
        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Assert.Ignore("PowerShell 7 (pwsh) is not installed. The vm commands run their scripts with it.");
            return;
        }

        using var _ = process;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.That(process.ExitCode, Is.Zero, error);
        var results = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.That(results, Is.EqualTo(cases.Select(c => c.Busy ? "busy claude-code 2.0 08:00" : "free")), string.Join(", ", cases.Select(c => c.Name)));
    }

    private static async Task<string?> GetErrorCodeAsync(McpTestContext client, CancellationToken cancellationToken)
    {
        var result = await client.CallToolResultAsync("list_windows", new Dictionary<string, object?> { ["sessionId"] = "none" }, cancellationToken);
        return JsonNode.Parse(result.StructuredContent!.Value.GetRawText())!["error"]!["code"]!.GetValue<string>();
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan time) => _now += time;
    }
}
