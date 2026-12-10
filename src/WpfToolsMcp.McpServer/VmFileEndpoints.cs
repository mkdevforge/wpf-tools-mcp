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
    internal const long MaxBuildBytes = 4L * 1024 * 1024 * 1024;
    internal const int MaxArchiveEntries = 50_000;
    private static readonly SemaphoreSlim UploadSlots = new(2, 2);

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

            context.Features.GetRequiredFeature<IHttpMaxRequestBodySizeFeature>().MaxRequestBodySize = MaxBuildBytes;
            await UploadSlots.WaitAsync(context.RequestAborted).ConfigureAwait(false);
            try
            {
                await InstallBuildAsync(Path.Combine(apps, name), version, context.Request.Body, context.RequestAborted).ConfigureAwait(false);
            }
            finally
            {
                UploadSlots.Release();
            }

            return Results.Ok();
        });

        app.MapGet("/files/artifacts", (string path, HttpContext context) =>
        {
            if (lease.GetInfo(context.Request.Headers[VmLease.SessionHeader].ToString()) is { HeldByYou: false })
            {
                return Results.Conflict("Another MCP client uses this VM.");
            }

            return TryResolve(artifacts, path, out var file) && File.Exists(file)
                ? Results.File(file, "application/octet-stream")
                : Results.NotFound();
        });
    }

    /// <summary>Returns the full path only if it is inside <paramref name="root"/> and does not escape via a link.</summary>
    internal static bool TryResolve(string root, string relativePath, out string fullPath)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Walk existing segments from target up to root and reject reparse points escaping root.
        var current = fullPath;
        while (!current.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(current) || Directory.Exists(current))
            {
                try
                {
                    if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    {
                        var resolved = File.ResolveLinkTarget(current, returnFinalTarget: true)
                            ?? Directory.ResolveLinkTarget(current, returnFinalTarget: true);
                        if (resolved is null)
                        {
                            return false;
                        }

                        var targetPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolved.FullName));
                        if (!targetPath.Equals(root, StringComparison.OrdinalIgnoreCase) &&
                            !targetPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || parent.Equals(current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }

        return true;
    }

    internal static Task InstallBuildAsync(string appFolder, string version, Stream zip, CancellationToken cancellationToken) =>
        InstallBuildAsync(appFolder, version, zip, MaxBuildBytes, MaxArchiveEntries, cancellationToken);

    internal static async Task InstallBuildAsync(
        string appFolder,
        string version,
        Stream zip,
        long maxBytes,
        int maxEntries,
        CancellationToken cancellationToken)
    {
        var target = Path.Combine(appFolder, version);
        var temporary = Path.Combine(appFolder, $"{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(temporary);
        try
        {
            var archivePath = Path.Combine(temporary, "build.zip");
            await using (var archive = new FileStream(archivePath, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                await CopyBoundedAsync(zip, archive, maxBytes, cancellationToken).ConfigureAwait(false);
            }

            var content = Path.Combine(temporary, "content");
            Directory.CreateDirectory(content);
            await ExtractArchiveBoundedAsync(archivePath, content, maxBytes, maxEntries, cancellationToken).ConfigureAwait(false);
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

    private static async Task ExtractArchiveBoundedAsync(
        string archivePath,
        string destinationDirectory,
        long maxUncompressedBytes,
        int maxEntries,
        CancellationToken cancellationToken)
    {
        var destinationRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));
        long totalBytes = 0;
        var entryCount = 0;

        await using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++entryCount > maxEntries)
            {
                throw new InvalidDataException($"The build archive exceeds the limit of {maxEntries} entries.");
            }

            var destinationPath = Path.GetFullPath(Path.Combine(destinationRoot, entry.FullName));
            if (!destinationPath.StartsWith(destinationRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"Extracting Zip entry '{entry.FullName}' would have resulted in a file outside the specified destination directory.");
            }

            // Reject Unix symlink entries (S_IFLNK = 0xA000 in upper 16 bits of ExternalAttributes).
            const int unixFileTypeMask = 0xF000;
            const int unixSymlink = 0xA000;
            if (((entry.ExternalAttributes >> 16) & unixFileTypeMask) == unixSymlink)
            {
                throw new IOException($"The build archive entry '{entry.FullName}' is a symbolic link, which is not allowed.");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await using var entryStream = entry.Open();
            await using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            while (true)
            {
                var read = await entryStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                totalBytes += read;
                if (totalBytes > maxUncompressedBytes)
                {
                    throw new InvalidDataException($"The build archive exceeds the uncompressed size limit of {maxUncompressedBytes} bytes.");
                }

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task CopyBoundedAsync(Stream source, Stream destination, long maxBytes, CancellationToken cancellationToken)
    {
        long totalBytes = 0;
        var buffer = new byte[81920];
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            totalBytes += read;
            if (totalBytes > maxBytes)
            {
                throw new InvalidDataException($"The upload exceeds the size limit of {maxBytes} bytes.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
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
