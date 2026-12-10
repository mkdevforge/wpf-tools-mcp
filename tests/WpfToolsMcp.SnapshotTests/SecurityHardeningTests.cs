using System.Diagnostics;
using System.IO.Pipes;
using WpfToolsMcp.Automation;
using WpfToolsMcp.Contracts;
using WpfToolsMcp.McpServer.Subscriptions;

namespace WpfToolsMcp.SnapshotTests;

[TestFixture]
public sealed class SecurityHardeningTests
{
    [Test]
    public async Task AgentClient_VerifyServerProcessId_accepts_matching_pid_and_rejects_mismatch()
    {
        var pipeName = $"wpf-tools-mcp-pid-check-{Guid.NewGuid():N}";
        await using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var acceptTask = server.WaitForConnectionAsync(cts.Token);
        var connectTask = AgentClient.ConnectAsync(pipeName, TimeSpan.FromSeconds(2), cts.Token, expectedServerPid: Environment.ProcessId);
        await Task.WhenAll(acceptTask, connectTask);
        await using var client = await connectTask;

        Assert.DoesNotThrow(() => client.VerifyServerProcessId(Environment.ProcessId));
        Assert.Throws<UnauthorizedAccessException>(() => client.VerifyServerProcessId(Environment.ProcessId + 1));

        var mismatchPipeName = $"wpf-tools-mcp-pid-mismatch-{Guid.NewGuid():N}";
        await using var mismatchServer = new NamedPipeServerStream(
            mismatchPipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var mismatchAcceptTask = mismatchServer.WaitForConnectionAsync(cts.Token);
        var mismatchConnectTask = AgentClient.ConnectAsync(
            mismatchPipeName,
            TimeSpan.FromSeconds(2),
            cts.Token,
            expectedServerPid: Environment.ProcessId + 1);
        await mismatchAcceptTask;
        Assert.ThrowsAsync<UnauthorizedAccessException>(async () => _ = await mismatchConnectTask);
    }

    [Test]
    public void LaunchAsync_rejects_uris_and_non_exe_files()
    {
        using var controller = new AutomationController();
        Assert.Multiple(() =>
        {
            Assert.ThrowsAsync<ArgumentException>(() => controller.LaunchAsync(new LaunchAppRequest("https://example.com")));
            Assert.ThrowsAsync<ArgumentException>(() => controller.LaunchAsync(new LaunchAppRequest(@"C:\temp\script.ps1")));
            Assert.ThrowsAsync<ArgumentException>(() => controller.LaunchAsync(new LaunchAppRequest(@"C:\temp\runner.bat")));
        });
    }

    [Test]
    public void SubscriptionManager_bounds_binding_error_subscriptions_per_session()
    {
        using var manager = new SubscriptionManager();
        using var controller = new AutomationController();
        const string sessionId = "binding-limit-session";

        for (var i = 0; i < 8; i++)
        {
            _ = manager.SubscribeBindingErrors(
                sessionId,
                controller,
                windowHandleUsed: null,
                rootXPath: null,
                depth: 4,
                maxErrors: 10,
                maxNodes: 100,
                pollIntervalMs: 60_000,
                maxQueue: 10);
        }

        var error = Assert.Throws<InvalidOperationException>(() =>
            manager.SubscribeBindingErrors(
                sessionId,
                controller,
                windowHandleUsed: null,
                rootXPath: null,
                depth: 4,
                maxErrors: 10,
                maxNodes: 100,
                pollIntervalMs: 60_000,
                maxQueue: 10));

        Assert.That(error!.Message, Does.StartWith("subscription_limit_exceeded:"));
        manager.UnsubscribeAllForSession(sessionId);
    }

    [Test]
    public async Task PowerShell_vm_helpers_reject_traversal_names_and_ssh_option_injection()
    {
        var repoRoot = RepoRoot.Find();
        var commonScript = Path.Combine(repoRoot, "scripts", "vm", "WpfQaVm.Common.ps1");
        var invokeScript = Path.Combine(repoRoot, "scripts", "vm", "Invoke-VmCommand.ps1");

        var script = """
            $ErrorActionPreference = 'Stop'
            . $env:WPF_QA_COMMON_SCRIPT

            $threwName = $false
            try { $null = Get-QaVmStateDirectory '../escape' } catch { $threwName = $true }
            if (-not $threwName) { throw 'Expected Get-QaVmStateDirectory to reject traversal.' }

            $threwAddr = $false
            try { Assert-QaHostAddress '-oProxyCommand=calc' } catch { $threwAddr = $true }
            if (-not $threwAddr) { throw 'Expected Assert-QaHostAddress to reject option injection.' }

            Assert-QaHostAddress '192.168.1.10'
            Assert-QaHostAddress 'qa-vm.mshome.net'

            & pwsh -NoProfile -NonInteractive -File $env:WPF_QA_INVOKE_SCRIPT '../build-snoop.ps1' 2>$null
            if ($LASTEXITCODE -eq 0) { throw 'Expected Invoke-VmCommand.ps1 to reject non-allowlisted script.' }

            'ok'
            """;

        var startInfo = new ProcessStartInfo("pwsh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", script })
        {
            startInfo.ArgumentList.Add(arg);
        }

        startInfo.Environment["WPF_QA_COMMON_SCRIPT"] = commonScript;
        startInfo.Environment["WPF_QA_INVOKE_SCRIPT"] = invokeScript;

        Process process;
        try
        {
            process = Process.Start(startInfo)!;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Assert.Ignore("PowerShell 7 (pwsh) is not installed.");
            return;
        }

        using var _ = process;
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.That(process.ExitCode, Is.Zero, stderr);
        Assert.That(stdout.Trim(), Is.EqualTo("ok"));
    }
}
