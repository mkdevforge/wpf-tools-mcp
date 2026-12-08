using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace WpfToolsMcp.McpServer;

/// <summary>
/// Runs on the host and lets an MCP client use its own file paths with a server in a VM.
/// "launch_app" copies the build folder of the application to the VM. Files that a tool writes come back
/// to the host, to the requested path or to the local copy of the shared folder.
/// </summary>
/// <param name="http">Connects to the server in the VM.</param>
/// <param name="sharedFolder">The host folder to which the server maps its shared folder.</param>
internal sealed class VmFileBridge(HttpClient http, string sharedFolder)
{
    private const long MaxBuildBytes = 4L * 1024 * 1024 * 1024;

    private static readonly Uri BaseUrl = new("http://localhost/files/");
    private static readonly string[] OutputFileArguments = ["outputPath", "screenshotOutputPath"];

    private readonly string _sharedFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sharedFolder));
    private readonly ConcurrentDictionary<RequestId, Redirect> _redirects = new();

    private string Artifacts => Path.Combine(_sharedFolder, "artifacts");

    /// <summary>Forgets a request that did not reach the server.</summary>
    public void CancelRequest(RequestId id) => _redirects.TryRemove(id, out _);

    /// <summary>Changes host paths in a tool call to paths that the server can use.</summary>
    /// <param name="sessionId">The MCP session, which shows the server whether this client can use the VM now.</param>
    public async Task PrepareRequestAsync(JsonRpcMessage message, string? sessionId, CancellationToken cancellationToken)
    {
        if (message is not JsonRpcRequest { Method: RequestMethods.ToolsCall, Params: JsonObject parameters } request ||
            parameters["arguments"] is not JsonObject arguments)
        {
            return;
        }

        if (GetString(parameters, "name") == "launch_app")
        {
            await PrepareLaunchAsync(arguments, sessionId, cancellationToken).ConfigureAwait(false);
        }

        foreach (var name in OutputFileArguments)
        {
            if (GetString(arguments, name) is { } file && !IsInside(Artifacts, Path.GetFullPath(file)))
            {
                var target = Path.GetFullPath(file);
                var redirect = AddRedirect(request.Id, Path.GetDirectoryName(target) ?? target);
                arguments[name] = Path.Combine(redirect.SharedPath, Path.GetFileName(target));
            }
        }

        if (GetString(arguments, "outputDirectory") is { } directory && !IsInside(Artifacts, Path.GetFullPath(directory)))
        {
            arguments["outputDirectory"] = AddRedirect(request.Id, Path.GetFullPath(directory)).SharedPath;
        }
    }

    /// <summary>Downloads the files that a tool result names.</summary>
    public async Task ProcessResponseAsync(JsonRpcMessage message, CancellationToken cancellationToken)
    {
        if (message is not (JsonRpcResponse or JsonRpcError))
        {
            return;
        }

        _redirects.TryRemove(((JsonRpcMessageWithId)message).Id, out var redirect);
        if (message is not JsonRpcResponse { Result: JsonObject result })
        {
            return;
        }

        var downloaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>(FindArtifacts(result["structuredContent"]));
        while (pending.TryDequeue(out var path))
        {
            if (!downloaded.Add(path))
            {
                continue;
            }

            // A result names only some frames of a screenshot sequence. The manifest names all of them.
            foreach (var frame in await DownloadAsync(path, redirect, cancellationToken).ConfigureAwait(false))
            {
                pending.Enqueue(frame);
            }
        }

        if (redirect is not null)
        {
            ReplacePaths(result["structuredContent"], redirect);
            ReplacePaths(result["content"], redirect);
        }
    }

    /// <summary>
    /// True for a file of this computer that the VM does not have. Programs in the Windows and Program
    /// Files folders are programs that the VM has itself.
    /// </summary>
    internal static bool IsHostBuild(string exePath) =>
        Path.IsPathFullyQualified(exePath) &&
        File.Exists(exePath) &&
        !GetFolders(
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86).Any(folder => IsInside(folder, Path.GetFullPath(exePath)));

    /// <summary>Lists the files of a build folder. Refuses folders that hold more than one application.</summary>
    internal static IReadOnlyList<FileInfo> GetBuildFiles(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string[] general =
        [
            .. GetFolders(
                Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Path.TrimEndingDirectorySeparator(Path.GetTempPath())
        ];

        // Also refuse a parent of these folders, such as C:\Users or a drive.
        if (Path.GetPathRoot(folder) == folder ||
            general.Any(other => other.Equals(folder, StringComparison.OrdinalIgnoreCase) || IsInside(folder, other)))
        {
            throw new InvalidOperationException(
                $"launch_app copies the folder of the application to the VM, and '{folder}' holds more than the application. " +
                "Put the application in its own folder.");
        }

        var files = new DirectoryInfo(folder)
            .GetFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var size = files.Sum(file => file.Length);
        return size <= MaxBuildBytes
            ? files
            : throw new InvalidOperationException(
                $"launch_app copies the folder of the application to the VM, and '{folder}' has {size / (1024 * 1024)} MB. " +
                $"The limit is {MaxBuildBytes / (1024 * 1024)} MB.");
    }

    /// <summary>Changes when a file is added, removed, or written again.</summary>
    internal static string GetBuildVersion(string folder, IEnumerable<FileInfo> files)
    {
        var list = new StringBuilder();
        foreach (var file in files)
        {
            list.Append(Path.GetRelativePath(folder, file.FullName))
                .Append('|').Append(file.Length)
                .Append('|').Append(file.LastWriteTimeUtc.Ticks)
                .Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(list.ToString())))[..16];
    }

    private async Task PrepareLaunchAsync(JsonObject arguments, string? sessionId, CancellationToken cancellationToken)
    {
        if (GetString(arguments, "exePath") is not { } exePath || !IsHostBuild(exePath) || IsInside(_sharedFolder, Path.GetFullPath(exePath)))
        {
            return;
        }

        exePath = Path.GetFullPath(exePath);
        var folder = Path.GetDirectoryName(exePath)!;
        var name = Path.GetFileNameWithoutExtension(exePath);
        var files = GetBuildFiles(folder);
        var version = GetBuildVersion(folder, files);
        var vmFolder = Path.Combine(_sharedFolder, "apps", name, version);
        if (GetString(arguments, "workingDirectory") is { } workingDirectory && Directory.Exists(workingDirectory))
        {
            workingDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingDirectory));
            if (workingDirectory.Equals(folder, StringComparison.OrdinalIgnoreCase))
            {
                arguments["workingDirectory"] = vmFolder;
            }
            else if (IsInside(folder, workingDirectory))
            {
                arguments["workingDirectory"] = Path.Combine(vmFolder, Path.GetRelativePath(folder, workingDirectory));
            }
            else
            {
                throw new InvalidOperationException(
                    $"The VM does not have the working directory '{workingDirectory}'. launch_app copies only '{folder}'. " +
                    "Use a folder in it, or omit workingDirectory.");
            }
        }

        var url = new Uri(BaseUrl, $"apps/{Uri.EscapeDataString(name)}/{version}");
        using var existing = await http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (existing.StatusCode == HttpStatusCode.NotFound)
        {
            using var upload = new HttpRequestMessage(HttpMethod.Put, url) { Content = new ZipContent(folder, files) };
            upload.Headers.Add(VmLease.SessionHeader, sessionId ?? "");
            // The server answers before it gets the files if another client uses the VM.
            upload.Headers.ExpectContinue = true;
            using var response = await http.SendAsync(upload, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.Conflict)
            {
                await EnsureSuccessAsync(response, $"The VM did not accept '{folder}'", cancellationToken).ConfigureAwait(false);
            }

            // After a conflict, the tool call fails with vm_busy, which names the other client.
        }
        else
        {
            await EnsureSuccessAsync(existing, $"The VM did not accept '{folder}'", cancellationToken).ConfigureAwait(false);
        }

        arguments["exePath"] = Path.Combine(vmFolder, Path.GetFileName(exePath));
    }

    /// <summary>Downloads one file and returns the files that it names, if it is a manifest.</summary>
    private async Task<IReadOnlyList<string>> DownloadAsync(string path, Redirect? redirect, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(
            new Uri(BaseUrl, $"artifacts?path={Uri.EscapeDataString(Path.GetRelativePath(Artifacts, path))}"),
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // The path of a folder, or of a file that the tool did not write.
            return [];
        }

        await EnsureSuccessAsync(response, $"The VM did not send '{path}'", cancellationToken).ConfigureAwait(false);
        var target = redirect is not null && IsInside(redirect.SharedPath, path)
            ? Path.Combine(redirect.HostPath, Path.GetRelativePath(redirect.SharedPath, path))
            : path;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (Path.GetFileName(path).Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(target, redirect?.Apply(text) ?? text, cancellationToken).ConfigureAwait(false);
            return FindArtifacts(JsonNode.Parse(text)).ToArray();
        }

        await using var file = new FileStream(target, FileMode.Create, FileAccess.Write);
        await response.Content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        return [];
    }

    private IEnumerable<string> FindArtifacts(JsonNode? node) => node switch
    {
        JsonObject item => item.SelectMany(property => FindArtifacts(property.Value)),
        JsonArray items => items.SelectMany(FindArtifacts),
        // The server sends the path, so do not let it point to another folder.
        JsonValue value when value.TryGetValue<string>(out var text) && IsInside(Artifacts, text) && IsInside(Artifacts, Path.GetFullPath(text)) =>
            [Path.GetFullPath(text)],
        _ => []
    };

    private static void ReplacePaths(JsonNode? node, Redirect redirect)
    {
        switch (node)
        {
            case JsonObject item:
                foreach (var (name, child) in item.ToArray())
                {
                    if (child is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        item[name] = redirect.Apply(text);
                    }
                    else
                    {
                        ReplacePaths(child, redirect);
                    }
                }

                break;
            case JsonArray items:
                for (var i = 0; i < items.Count; i++)
                {
                    if (items[i] is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        items[i] = redirect.Apply(text);
                    }
                    else
                    {
                        ReplacePaths(items[i], redirect);
                    }
                }

                break;
        }
    }

    private Redirect AddRedirect(RequestId id, string hostPath) =>
        _redirects[id] = new Redirect(
            Path.Combine(Artifacts, "requested", Guid.NewGuid().ToString("N")),
            Path.TrimEndingDirectorySeparator(hostPath));

    private static bool IsInside(string folder, string path) =>
        path.StartsWith(
            Path.TrimEndingDirectorySeparator(folder).TrimEnd('\\') + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> GetFolders(params Environment.SpecialFolder[] folders) =>
        folders.Select(Environment.GetFolderPath).Where(path => path.Length > 0);

    private static string? GetString(JsonObject item, string name) =>
        item[name] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : null;

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string problem, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException($"{problem}: {(int)response.StatusCode} {detail}".TrimEnd());
        }
    }

    /// <summary>A folder in the VM that stands for a host folder in one tool call.</summary>
    private sealed record Redirect(string SharedPath, string HostPath)
    {
        /// <summary>Replaces the path in plain text and in JSON text.</summary>
        public string Apply(string text) => text
            .Replace(SharedPath, HostPath, StringComparison.OrdinalIgnoreCase)
            .Replace(Escape(SharedPath), Escape(HostPath), StringComparison.OrdinalIgnoreCase);

        private static string Escape(string path) => JsonValue.Create(path).ToJsonString()[1..^1];
    }

    private sealed class ZipContent(string folder, IReadOnlyList<FileInfo> files) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await using var archive = await ZipArchive.CreateAsync(
                stream,
                ZipArchiveMode.Create,
                leaveOpen: true,
                entryNameEncoding: null,
                cancellationToken).ConfigureAwait(false);
            foreach (var file in files)
            {
                await archive.CreateEntryFromFileAsync(
                    file.FullName,
                    Path.GetRelativePath(folder, file.FullName).Replace('\\', '/'),
                    CompressionLevel.Fastest,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
