using System.IO.Compression;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace WpfToolsMcp.McpServer;

/// <summary>
/// Runs in the VM and moves files for <see cref="VmFileBridge"/> over the Hyper-V socket, so that the VM
/// needs no network share. The shared folder has "apps" (builds from the host) and "artifacts".
/// </summary>
internal static partial class VmFileEndpoints
{
    /// <summary>A build can still run while the host sends a new one, so keep some old builds.</summary>
    private const int KeptBuilds = 3;

    public static void MapVmFiles(this IEndpointRouteBuilder app, string sharedFolder, VmLease lease)
    {
        var apps = Path.Combine(sharedFolder, "apps");
        var artifacts = Path.Combine(sharedFolder, "artifacts");

        app.MapGet("/files/apps/{name}/{version}", (string name, string version) =>
            !IsValidBuild(name, version) ? Results.BadRequest("The application name or version is not valid.")
            : Directory.Exists(Path.Combine(apps, name, version)) ? Results.Ok()
            : Results.NotFound());

        app.MapPut("/files/apps/{name}/{version}", async (string name, string version, HttpContext context) =>
        {
            if (!IsValidBuild(name, version))
            {
                return Results.BadRequest("The application name or version is not valid.");
            }

            if (lease.GetInfo(context.Request.Headers[VmLease.SessionHeader].ToString()) is { HeldByYou: false })
            {
                return Results.Conflict("Another MCP client uses this VM.");
            }

            context.Features.GetRequiredFeature<IHttpMaxRequestBodySizeFeature>().MaxRequestBodySize = null;
            await InstallBuildAsync(Path.Combine(apps, name), version, context.Request.Body, context.RequestAborted).ConfigureAwait(false);
            return Results.Ok();
        });

        app.MapGet("/files/artifacts", (string path) =>
            TryResolve(artifacts, path, out var file) && File.Exists(file)
                ? Results.File(file, "application/octet-stream")
                : Results.NotFound());
    }

    /// <summary>Returns the full path only if it is inside <paramref name="root"/>.</summary>
    internal static bool TryResolve(string root, string relativePath, out string fullPath)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        return fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task InstallBuildAsync(string appFolder, string version, Stream zip, CancellationToken cancellationToken)
    {
        var target = Path.Combine(appFolder, version);
        var temporary = Path.Combine(appFolder, $"{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(temporary);
        try
        {
            var archivePath = Path.Combine(temporary, "build.zip");
            await using (var archive = new FileStream(archivePath, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                await zip.CopyToAsync(archive, cancellationToken).ConfigureAwait(false);
            }

            // ExtractToDirectory refuses entries outside the folder.
            var content = Path.Combine(temporary, "content");
            await ZipFile.ExtractToDirectoryAsync(archivePath, content, cancellationToken).ConfigureAwait(false);
            try
            {
                Directory.Move(content, target);
            }
            catch (IOException) when (Directory.Exists(target))
            {
                // Another upload of the same build was faster.
            }
        }
        finally
        {
            TryDelete(temporary);
        }

        foreach (var rest in Directory.GetDirectories(appFolder, "*.deleted"))
        {
            TryDelete(rest);
        }

        foreach (var old in new DirectoryInfo(appFolder).GetDirectories()
                     .Where(directory => directory.Name != version && VersionPattern().IsMatch(directory.Name))
                     .OrderByDescending(directory => directory.CreationTimeUtc)
                     .Skip(KeptBuilds - 1))
        {
            TryDelete(old.FullName);
        }
    }

    private static bool IsValidBuild(string name, string version) =>
        NamePattern().IsMatch(name) && VersionPattern().IsMatch(version);

    /// <summary>Moves the folder away first: this fails for a build that runs, and then nothing is deleted.</summary>
    private static void TryDelete(string folder)
    {
        try
        {
            var deleted = Path.Combine(Path.GetDirectoryName(folder)!, $"{Guid.NewGuid():N}.deleted");
            Directory.Move(folder, deleted);
            Directory.Delete(deleted, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"\A[\p{L}\p{N}_][\p{L}\p{N}_ .-]{0,99}(?<![ .])\z")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"\A[0-9a-f]{16}\z")]
    private static partial Regex VersionPattern();
}
