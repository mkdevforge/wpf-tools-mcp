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
    private const int MaxDownloadsPerResponse = 256;
    private const long MaxDownloadBytesPerResponse = 256L * 1024 * 1024;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(2);

    private static readonly Uri BaseUrl = new("http://localhost/files/");
    private static readonly string[] OutputFileArguments = ["outputPath", "screenshotOutputPath"];
    private static readonly HashSet<string> AllowedArtifactExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".jpg",
        ".jpeg",
        ".json"
    };

    private readonly string _sharedFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sharedFolder));
    private readonly ConcurrentDictionary<RequestId, List<Redirect>> _redirects = new();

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
                var fileName = Path.GetFileName(target);
                if (string.IsNullOrEmpty(fileName))
                {
                    continue;
                }

                var redirect = AddRedirect(request.Id, Path.GetDirectoryName(target) ?? target, singleFileName: fileName);
                arguments[name] = Path.Combine(redirect.SharedPath, fileName);
            }
        }

        if (GetString(arguments, "outputDirectory") is { } directory && !IsInside(Artifacts, Path.GetFullPath(directory)))
        {
            arguments["outputDirectory"] = AddRedirect(request.Id, Path.GetFullPath(directory), singleFileName: null).SharedPath;
        }
    }

    /// <summary>Downloads the files that a tool result names.</summary>
    public Task ProcessResponseAsync(JsonRpcMessage message, CancellationToken cancellationToken) =>
        ProcessResponseAsync(message, sessionId: null, cancellationToken);

    /// <summary>Downloads the files that a tool result names.</summary>
    public async Task ProcessResponseAsync(JsonRpcMessage message, string? sessionId, CancellationToken cancellationToken)
    {
        if (message is not (JsonRpcResponse or JsonRpcError))
        {
            return;
        }

        _redirects.TryRemove(((JsonRpcMessageWithId)message).Id, out var redirects);
        if (message is not JsonRpcResponse { Result: JsonObject result })
        {
            return;
        }

        var downloaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<(string Path, int Depth)>(FindArtifacts(result["structuredContent"]).Select(path => (path, 0)));
        var budget = new DownloadBudget(MaxDownloadBytesPerResponse);
        while (pending.TryDequeue(out var item))
        {
            if (!downloaded.Add(item.Path))
            {
                continue;
            }

            if (downloaded.Count > MaxDownloadsPerResponse)
            {
                throw new InvalidOperationException(
                    $"The VM response referenced more than {MaxDownloadsPerResponse} artifact files.");
            }

            // A result names only some frames of a screenshot sequence. The manifest names all of them.
            foreach (var frame in await DownloadAsync(item.Path, item.Depth, redirects, sessionId, budget, cancellationToken).ConfigureAwait(false))
            {
                pending.Enqueue((frame, item.Depth + 1));
            }
        }

        if (redirects is { Count: > 0 })
        {
            foreach (var redirect in redirects)
            {
                ReplacePaths(result["structuredContent"], redirect);
                ReplacePaths(result["content"], redirect);
            }
        }
    }

    /// <summary>
    /// True for a file of this computer that the VM does not have. Programs in the Windows and Program
    /// Files folders are programs that the VM has itself.
    /// </summary>
    internal static bool IsHostBuild(string exePath) =>
        Path.IsPathFullyQualified(exePath) &&
        Path.GetExtension(exePath).Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(exePath) &&
        !GetFolders(
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86).Any(folder => IsInside(folder, Path.GetFullPath(exePath)));

    /// <summary>Lists the files of a build folder. Refuses folders that hold more than one application.</summary>
    internal static IReadOnlyList<FileInfo> GetBuildFiles(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] general =
        [
            .. GetFolders(
                Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(profile, "Downloads"),
            Path.TrimEndingDirectorySeparator(Path.GetTempPath())
        ];
        string[] sensitiveUserFolders =
        [
            Path.Combine(profile, ".ssh"),
            Path.Combine(profile, ".aws"),
            Path.Combine(profile, ".azure"),
            Path.Combine(profile, ".kube"),
            Path.Combine(profile, ".gnupg"),
            Path.Combine(profile, ".docker")
        ];

        // Also refuse a parent of these folders, such as C:\Users or a drive, or sensitive credential folders.
        if (Path.GetPathRoot(folder) == folder ||
            general.Any(other => other.Equals(folder, StringComparison.OrdinalIgnoreCase) || IsInside(folder, other)) ||
            sensitiveUserFolders.Any(secret => secret.Equals(folder, StringComparison.OrdinalIgnoreCase) || IsInside(secret, folder)))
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
    private async Task<IReadOnlyList<string>> DownloadAsync(
        string path,
        int depth,
        List<Redirect>? redirects,
        string? sessionId,
        DownloadBudget budget,
        CancellationToken cancellationToken)
    {
        if (!TryResolveDownloadTarget(path, redirects, out var target, out var rootFolder, out var matchedRedirect))
        {
            return [];
        }

        if (!IsAllowedArtifactTarget(target, matchedRedirect))
        {
            return [];
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DownloadTimeout);

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(BaseUrl, $"artifacts?path={Uri.EscapeDataString(Path.GetRelativePath(Artifacts, path))}"));
        if (!string.IsNullOrEmpty(sessionId))
        {
            request.Headers.Add(VmLease.SessionHeader, sessionId);
        }

        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            timeoutCts.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // The path of a folder, or of a file that the tool did not write.
            return [];
        }

        await EnsureSuccessAsync(response, $"The VM did not send '{path}'", timeoutCts.Token).ConfigureAwait(false);
        EnsureNoReparsePointOnPath(rootFolder, target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (depth == 0 && Path.GetFileName(path).Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
        {
            var bytes = await ReadBoundedBytesAsync(response.Content, budget, timeoutCts.Token).ConfigureAwait(false);
            var text = Encoding.UTF8.GetString(bytes);
            await File.WriteAllTextAsync(target, matchedRedirect?.Apply(text) ?? text, timeoutCts.Token).ConfigureAwait(false);
            return FindArtifacts(JsonNode.Parse(text)).ToArray();
        }

        await using var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        await CopyBoundedAsync(response.Content, file, budget, timeoutCts.Token).ConfigureAwait(false);
        return [];
    }

    internal bool TryResolveDownloadTarget(
        string path,
        IReadOnlyList<Redirect>? redirects,
        out string target,
        out string rootFolder,
        out Redirect? matchedRedirect)
    {
        target = "";
        rootFolder = Artifacts;
        matchedRedirect = null;

        var fullPath = Path.GetFullPath(path);
        if (!IsInside(Artifacts, fullPath))
        {
            return false;
        }

        var requestedRoot = Path.Combine(Artifacts, "requested");
        if (redirects is not null)
        {
            foreach (var redirect in redirects)
            {
                if (!IsInside(redirect.SharedPath, fullPath))
                {
                    continue;
                }

                if (redirect.SingleFileName is not null)
                {
                    var expectedSharedFile = Path.GetFullPath(Path.Combine(redirect.SharedPath, redirect.SingleFileName));
                    if (!fullPath.Equals(expectedSharedFile, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    target = Path.GetFullPath(Path.Combine(redirect.HostPath, redirect.SingleFileName));
                }
                else
                {
                    var candidate = Path.GetFullPath(Path.Combine(redirect.HostPath, Path.GetRelativePath(redirect.SharedPath, fullPath)));
                    if (!IsInside(redirect.HostPath, candidate))
                    {
                        return false;
                    }

                    target = candidate;
                }

                rootFolder = redirect.HostPath;
                matchedRedirect = redirect;
                return true;
            }
        }

        // Never download unredirected paths inside artifacts\requested\ to avoid cross-request spoofing.
        if (IsInside(requestedRoot, fullPath))
        {
            return false;
        }

        target = fullPath;
        rootFolder = Artifacts;
        return true;
    }

    private static bool IsAllowedArtifactTarget(string target, Redirect? matchedRedirect) =>
        matchedRedirect?.SingleFileName is not null ||
        AllowedArtifactExtensions.Contains(Path.GetExtension(target));

    private static void EnsureNoReparsePointOnPath(string rootFolder, string target)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootFolder));
        var current = Path.GetFullPath(target);
        while (!current.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidOperationException($"Refusing to write artifact through symbolic link or junction '{current}'.");
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || parent.Equals(current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpContent content, DownloadBudget budget, CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream();
        await CopyBoundedAsync(content, memory, budget, cancellationToken).ConfigureAwait(false);
        return memory.ToArray();
    }

    private static async Task CopyBoundedAsync(HttpContent content, Stream destination, DownloadBudget budget, CancellationToken cancellationToken)
    {
        await using var source = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[81920];
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            budget.Consume(read);
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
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

    private Redirect AddRedirect(RequestId id, string hostPath, string? singleFileName)
    {
        var redirect = new Redirect(
            Path.Combine(Artifacts, "requested", Guid.NewGuid().ToString("N")),
            Path.TrimEndingDirectorySeparator(hostPath),
            singleFileName);
        var list = _redirects.GetOrAdd(id, static _ => []);
        lock (list)
        {
            list.Add(redirect);
        }

        return redirect;
    }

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
    internal sealed record Redirect(string SharedPath, string HostPath, string? SingleFileName = null)
    {
        /// <summary>Replaces the path in plain text and in JSON text.</summary>
        public string Apply(string text) => text
            .Replace(SharedPath, HostPath, StringComparison.OrdinalIgnoreCase)
            .Replace(Escape(SharedPath), Escape(HostPath), StringComparison.OrdinalIgnoreCase);

        private static string Escape(string path) => JsonValue.Create(path).ToJsonString()[1..^1];
    }

    private sealed class DownloadBudget(long maxBytes)
    {
        private readonly long _maxBytes = maxBytes;
        private long _remaining = maxBytes;

        public void Consume(long bytes)
        {
            _remaining -= bytes;
            if (_remaining < 0)
            {
                throw new InvalidOperationException(
                    $"The VM response exceeded the {_maxBytes / (1024 * 1024)} MB artifact download limit.");
            }
        }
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
