using System.IO.Compression;
using NUnit.Framework;
using WpfToolsMcp.McpServer;

namespace WpfToolsMcp.SnapshotTests;

public sealed class VmFileTests
{
    private string _folder = null!;

    [SetUp]
    public void SetUp() =>
        _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"wpf-tools-mcp-vm-files-{Guid.NewGuid():N}")).FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void Launch_copies_only_programs_that_the_vm_does_not_have()
    {
        var build = Path.Combine(_folder, "App.exe");
        var secretFile = Path.Combine(_folder, "id_rsa");
        File.WriteAllText(build, "");
        File.WriteAllText(secretFile, "");
        Assert.Multiple(() =>
        {
            Assert.That(VmFileBridge.IsHostBuild(build), Is.True);
            Assert.That(VmFileBridge.IsHostBuild(secretFile), Is.False);
            Assert.That(VmFileBridge.IsHostBuild(Path.Combine(_folder, "Missing.exe")), Is.False);
            Assert.That(VmFileBridge.IsHostBuild("App.exe"), Is.False);
            Assert.That(VmFileBridge.IsHostBuild(Path.Combine(Environment.SystemDirectory, "cmd.exe")), Is.False);
        });
    }

    [Test]
    public void Launch_refuses_folders_with_other_files_of_the_user()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] refused =
        [
            Path.GetPathRoot(profile)!,
            Path.GetDirectoryName(profile)!,
            profile,
            Path.Combine(profile, "Downloads"),
            Path.Combine(profile, ".ssh"),
            Path.Combine(profile, ".ssh", "nested"),
            Path.Combine(profile, ".aws"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.GetTempPath()
        ];
        Assert.Multiple(() =>
        {
            foreach (var folder in refused)
            {
                Assert.Throws<InvalidOperationException>(() => VmFileBridge.GetBuildFiles(folder), folder);
            }
        });
    }

    [Test]
    public void Single_file_redirect_rejects_sibling_files_and_subdirectories()
    {
        using var http = new HttpClient();
        var bridge = new VmFileBridge(http, _folder);
        var hostDir = Path.Combine(_folder, "host-out");
        var sharedRedirect = Path.Combine(_folder, "artifacts", "requested", "req1");
        var redirect = new VmFileBridge.Redirect(sharedRedirect, hostDir, SingleFileName: "shot.png");

        var exactOk = bridge.TryResolveDownloadTarget(Path.Combine(sharedRedirect, "shot.png"), [redirect], out var exactTarget, out _, out _);
        var siblingOk = bridge.TryResolveDownloadTarget(Path.Combine(sharedRedirect, "evil.bat"), [redirect], out _, out _, out _);
        var nestedOk = bridge.TryResolveDownloadTarget(Path.Combine(sharedRedirect, "sub", "payload.bat"), [redirect], out _, out _, out _);
        var unredirectedRequestedOk = bridge.TryResolveDownloadTarget(Path.Combine(_folder, "artifacts", "requested", "other", "shot.png"), null, out _, out _, out _);

        Assert.Multiple(() =>
        {
            Assert.That(exactOk, Is.True);
            Assert.That(exactTarget, Is.EqualTo(Path.Combine(hostDir, "shot.png")));
            Assert.That(siblingOk, Is.False);
            Assert.That(nestedOk, Is.False);
            Assert.That(unredirectedRequestedOk, Is.False);
        });
    }

    [Test]
    public void InstallBuild_rejects_archives_exceeding_uncompressed_byte_or_entry_limits()
    {
        using var oversized = CreateZip(("App.dll", new string('A', 256)));
        Assert.ThrowsAsync<InvalidDataException>(() =>
            VmFileEndpoints.InstallBuildAsync(
                Path.Combine(_folder, "Oversized"),
                new string('b', 16),
                oversized,
                maxBytes: 128,
                maxEntries: 100,
                CancellationToken.None));

        using var tooMany = CreateZip(("a.txt", "1"), ("b.txt", "2"), ("c.txt", "3"));
        Assert.ThrowsAsync<InvalidDataException>(() =>
            VmFileEndpoints.InstallBuildAsync(
                Path.Combine(_folder, "TooMany"),
                new string('c', 16),
                tooMany,
                maxBytes: 1024 * 1024,
                maxEntries: 2,
                CancellationToken.None));
    }

    [Test]
    public void A_changed_build_has_a_new_version()
    {
        var file = Path.Combine(_folder, "App.dll");
        File.WriteAllText(file, "1");
        var first = VmFileBridge.GetBuildVersion(_folder, VmFileBridge.GetBuildFiles(_folder));
        var same = VmFileBridge.GetBuildVersion(_folder, VmFileBridge.GetBuildFiles(_folder));
        File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddSeconds(1));
        var changed = VmFileBridge.GetBuildVersion(_folder, VmFileBridge.GetBuildFiles(_folder));
        Assert.Multiple(() =>
        {
            Assert.That(same, Is.EqualTo(first));
            Assert.That(changed, Is.Not.EqualTo(first));
        });
    }

    [TestCase("shot.png", true)]
    [TestCase(@"sequence\frame.png", true)]
    [TestCase(@"..\apps\App.dll", false)]
    [TestCase(@"..\artifacts-other\shot.png", false)]
    [TestCase(@"C:\Windows\win.ini", false)]
    public void Downloads_stay_in_the_artifact_folder(string path, bool allowed) =>
        Assert.That(VmFileEndpoints.TryResolve(Path.Combine(_folder, "artifacts"), path, out _), Is.EqualTo(allowed));

    [Test]
    public async Task Installing_builds_keeps_the_new_build_and_removes_old_ones()
    {
        for (var i = 0; i < 5; i++)
        {
            await VmFileEndpoints.InstallBuildAsync(_folder, $"{i:x16}", CreateZip("App.dll"), CancellationToken.None);
        }

        var builds = Directory.GetDirectories(_folder).Select(Path.GetFileName).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(builds, Has.Length.EqualTo(3));
            Assert.That(builds, Does.Contain($"{4:x16}"));
            Assert.That(File.Exists(Path.Combine(_folder, $"{4:x16}", "App.dll")), Is.True);
        });
    }

    [Test]
    public void A_build_cannot_write_outside_its_folder()
    {
        Assert.ThrowsAsync<IOException>(() =>
            VmFileEndpoints.InstallBuildAsync(Path.Combine(_folder, "App"), new string('a', 16), CreateZip("../../../evil.dll"), CancellationToken.None));
        Assert.That(Directory.GetFiles(_folder, "evil.dll", SearchOption.AllDirectories), Is.Empty);
    }

    private static MemoryStream CreateZip(string entryName) => CreateZip((entryName, "content"));

    private static MemoryStream CreateZip(params (string Name, string Content)[] entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        stream.Position = 0;
        return stream;
    }
}
