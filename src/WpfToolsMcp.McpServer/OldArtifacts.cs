using Microsoft.Extensions.Logging;

namespace WpfToolsMcp.McpServer;

/// <summary>Deletes screenshots, sequences, and traces that nobody needs anymore.</summary>
internal static class OldArtifacts
{
    /// <summary>Deletes the files that did not change for <paramref name="days"/> days, and the folders that this leaves empty.</summary>
    public static void Delete(string directory, int days, ILogger logger)
    {
        var limit = DateTime.UtcNow.AddDays(-days);
        var deleted = 0;
        try
        {
            var root = new DirectoryInfo(directory);
            if (!root.Exists)
            {
                return;
            }

            // Links can lead to files outside the folder.
            var everything = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in root.EnumerateFiles("*", everything).Where(file => file.LastWriteTimeUtc < limit).ToArray())
            {
                file.Delete();
                deleted++;
            }

            foreach (var folder in root.EnumerateDirectories("*", everything).OrderByDescending(folder => folder.FullName.Length).ToArray())
            {
                if (folder.LastWriteTimeUtc < limit && !folder.EnumerateFileSystemInfos().Any())
                {
                    folder.Delete();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Old artifacts in {Directory} stay, because a file is in use or protected.", directory);
        }

        if (deleted > 0)
        {
            logger.LogInformation("Deleted {Count} artifacts older than {Days} days from {Directory}.", deleted, days, directory);
        }
    }
}
