namespace WpfToolsMcp.SnapshotTests;

internal static class MarkerFile
{
    /// <summary>
    /// Reads the markers that a test application wrote. File.ReadAllLines blocks writers, so the application
    /// can crash when it writes the next marker at the same time.
    /// </summary>
    public static string[] ReadLines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
    }
}
