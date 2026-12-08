using Microsoft.Extensions.Logging;

namespace WpfToolsMcp.McpServer;

/// <summary>Deletes screenshots, sequences, and traces that nobody needs anymore.</summary>
internal static class OldArtifacts
{
    /// <summary>Deletes the files that did not change for <paramref name="days"/> days, and the folders that this leaves empty.</summary>
    public static void Delete(string directory, int days, ILogger logger, CancellationToken cancellationToken)
    {
        var root = new DirectoryInfo(directory);
        if (!root.Exists)
        {
            return;
        }

        var limit = DateTime.UtcNow.AddDays(-days);
        // Links can lead to files outside the folder.
        var everything = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var deleted = 0;
        try
        {
            foreach (var file in root.GetFiles("*", everything).Where(file => file.LastWriteTimeUtc < limit))
            {
                cancellationToken.ThrowIfCancellationRequested();
                deleted += TryDelete(file, logger) ? 1 : 0;
            }

            // A folder changes when its files go, so only its creation time shows its age. Start with the innermost folders.
            foreach (var folder in root.GetDirectories("*", everything).OrderByDescending(folder => folder.FullName.Length))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (folder.CreationTimeUtc < limit && !folder.EnumerateFileSystemInfos().Any())
                {
                    TryDelete(folder, logger);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The next start continues.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The search for old artifacts in {Directory} stopped.", directory);
        }

        if (deleted > 0)
        {
            logger.LogInformation("Deleted {Count} artifacts older than {Days} days from {Directory}.", deleted, days, directory);
        }
    }

    private static bool TryDelete(FileSystemInfo item, ILogger logger)
    {
        try
        {
            item.Delete();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The old artifact {Path} stays, because it is in use or protected.", item.FullName);
            return false;
        }
    }
}
