using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using WpfToolsMcp.Automation;

namespace WpfToolsMcp.McpServer;

internal enum ServerTransport
{
    Stdio,
    Http,

    /// <summary>HTTP over a Hyper-V socket: the server runs in a VM and accepts only the host of this VM.</summary>
    HyperV
}

/// <summary>Command-line and environment settings of the server process.</summary>
internal sealed record ServerOptions
{
    public const string DefaultHttpUrl = "http://127.0.0.1:5765/mcp";
    public const int DefaultHyperVPort = 5765;
    public const int MinimumTokenLength = 32;

    public ToolProfile Profile { get; init; } = ToolProfile.Core;
    public ServerTransport Transport { get; init; } = ServerTransport.Stdio;
    public Uri HttpUrl { get; init; } = new(DefaultHttpUrl);
    public string? HttpToken { get; init; }
    public int HyperVPort { get; init; } = DefaultHyperVPort;

    /// <summary>Set on the host: connect to the server in this VM instead of running a server.</summary>
    public Guid? HyperVVmId { get; init; }

    /// <summary>With <see cref="HyperVVmId"/>: the host folder to which the server maps its shared folder.</summary>
    public string? SharedFolder { get; init; }
    public string? ArtifactDirectory { get; init; }

    /// <summary>Delete files in <see cref="ArtifactDirectory"/> that are older than this number of days. Null: keep all.</summary>
    public int? ArtifactDays { get; init; }
    public IReadOnlyList<PathMapping> PathMappings { get; init; } = [];
    public string[] HostArgs { get; init; } = [];

    /// <summary>True when the HTTP endpoint accepts connections from other machines.</summary>
    public bool HttpListensBeyondLoopback => !IsLoopback(HttpUrl);

    public static ServerOptions Parse(string[] args, Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        var remaining = new List<string>(args.Length);
        string? profile = null;
        string? transport = null;
        string? httpUrl = null;
        string? tokenFile = null;
        string? artifactDirectory = null;
        string? artifactDays = null;
        string? hyperVPort = null;
        string? hyperVVmId = null;
        string? sharedFolder = null;
        var pathMaps = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (TryReadValue(args, ref i, "--tool-profile", out var value))
            {
                profile = value;
            }
            else if (TryReadValue(args, ref i, "--transport", out value))
            {
                transport = value;
            }
            else if (TryReadValue(args, ref i, "--http-url", out value))
            {
                httpUrl = value;
            }
            else if (TryReadValue(args, ref i, "--http-token-file", out value))
            {
                tokenFile = value;
            }
            else if (TryReadValue(args, ref i, "--artifact-dir", out value))
            {
                artifactDirectory = value;
            }
            else if (TryReadValue(args, ref i, "--artifact-days", out value))
            {
                artifactDays = value;
            }
            else if (TryReadValue(args, ref i, "--hyperv-port", out value))
            {
                hyperVPort = value;
            }
            else if (TryReadValue(args, ref i, "--connect-hyperv-vm", out value))
            {
                hyperVVmId = value;
            }
            else if (TryReadValue(args, ref i, "--shared-folder", out value))
            {
                sharedFolder = value;
            }
            else if (TryReadValue(args, ref i, "--path-map", out value))
            {
                pathMaps.Add(value);
            }
            else
            {
                remaining.Add(arg);
            }
        }

        if (pathMaps.Count == 0 && getEnvironmentVariable("WPF_TOOLS_MCP_PATH_MAP") is { } pathMapVariable)
        {
            // '|' cannot occur in Windows paths, so it separates entries.
            pathMaps.AddRange(pathMapVariable.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        artifactDirectory ??= getEnvironmentVariable(ArtifactLocations.ArtifactDirectoryVariable);
        var options = new ServerOptions
        {
            Profile = ToolProfileOptions.ParseProfile(profile ?? getEnvironmentVariable("WPF_TOOLS_MCP_TOOL_PROFILE")),
            Transport = ParseTransport(transport ?? getEnvironmentVariable("WPF_TOOLS_MCP_TRANSPORT")),
            HttpUrl = ParseHttpUrl(httpUrl ?? getEnvironmentVariable("WPF_TOOLS_MCP_HTTP_URL") ?? DefaultHttpUrl),
            ArtifactDirectory = string.IsNullOrWhiteSpace(artifactDirectory) ? null : artifactDirectory,
            ArtifactDays = artifactDays is null ? null : ParseDays("--artifact-days", artifactDays),
            HyperVPort = hyperVPort is null ? DefaultHyperVPort : ParsePort("--hyperv-port", hyperVPort),
            HyperVVmId = hyperVVmId is null ? null : ParseVmId(hyperVVmId),
            SharedFolder = sharedFolder,
            PathMappings = pathMaps.Select(ClientPathMap.ParseMapping).ToArray(),
            HostArgs = remaining.ToArray()
        };

        if (options.ArtifactDays is not null && (options.ArtifactDirectory is null || options.Transport == ServerTransport.Stdio))
        {
            throw new ArgumentException("--artifact-days requires --artifact-dir, and --transport http or hyperv.");
        }

        if (options.HyperVVmId is null != options.SharedFolder is null)
        {
            throw new ArgumentException("--connect-hyperv-vm and --shared-folder require each other.");
        }

        if (options.Transport == ServerTransport.HyperV && options.PathMappings.Count != 1)
        {
            throw new ArgumentException(
                "--transport hyperv requires one --path-map, which maps the shared folder of the VM to a host folder.");
        }

        if (httpUrl is not null && options.Transport != ServerTransport.Http)
        {
            throw new ArgumentException("--http-url requires --transport http.");
        }

        if (options.Transport == ServerTransport.Stdio && options.HyperVVmId is null)
        {
            if (tokenFile is not null || hyperVPort is not null)
            {
                throw new ArgumentException("--http-token-file and --hyperv-port require --transport http or hyperv, or --connect-hyperv-vm.");
            }

            return options;
        }

        var token = tokenFile is not null
            ? ReadTokenFile(tokenFile)
            : getEnvironmentVariable("WPF_TOOLS_MCP_HTTP_TOKEN")?.Trim();
        if (string.IsNullOrEmpty(token))
        {
            token = null;
        }

        if (token is not null && token.Length < MinimumTokenLength)
        {
            throw new ArgumentException(
                $"The HTTP access token must have at least {MinimumTokenLength} characters.");
        }

        if (token is null && (options.Transport == ServerTransport.HyperV || options.HyperVVmId is not null))
        {
            throw new ArgumentException(
                "A Hyper-V socket requires an access token, because every user of the host can connect to it. " +
                "Use --http-token-file <path> or set WPF_TOOLS_MCP_HTTP_TOKEN.");
        }

        if (token is null && !IsLoopback(options.HttpUrl))
        {
            throw new ArgumentException(
                $"--http-url {options.HttpUrl} accepts connections from other machines, so it requires an access token. " +
                "Use --http-token-file <path> or set WPF_TOOLS_MCP_HTTP_TOKEN.");
        }

        return options with { HttpToken = token };
    }

    private static bool TryReadValue(string[] args, ref int index, string name, out string value)
    {
        var arg = args[index];
        if (arg.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
        {
            value = arg[(name.Length + 1)..];
            return true;
        }

        if (arg.Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 >= args.Length)
            {
                throw new ArgumentException($"{name} requires a value.");
            }

            value = args[++index];
            return true;
        }

        value = "";
        return false;
    }

    private static ServerTransport ParseTransport(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Equals("stdio", StringComparison.OrdinalIgnoreCase))
        {
            return ServerTransport.Stdio;
        }

        if (value.Trim().Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            return ServerTransport.Http;
        }

        if (value.Trim().Equals("hyperv", StringComparison.OrdinalIgnoreCase))
        {
            return ServerTransport.HyperV;
        }

        throw new ArgumentException($"Unknown transport '{value}'. Valid values: stdio, http, hyperv.");
    }

    private static int ParsePort(string name, string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and <= IPEndPoint.MaxPort
            ? port
            : throw new ArgumentException($"{name} '{value}' is not a port number.");

    private static int ParseDays(string name, string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days is > 0 and <= 36_500
            ? days
            : throw new ArgumentException($"{name} '{value}' is not a number of days.");

    private static Guid ParseVmId(string value) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new ArgumentException($"--connect-hyperv-vm '{value}' is not a VM ID. Get it with (Get-VM <name>).Id.");

    private static Uri ParseHttpUrl(string value)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var url) ||
            !string.Equals(url.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"HTTP URL '{value}' is not valid. Use http://<address>:<port>/<path>, for example {DefaultHttpUrl}. " +
                "HTTPS is not supported; use an SSH tunnel for connections over untrusted networks.");
        }

        if (!string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
        {
            throw new ArgumentException($"HTTP URL '{value}' cannot have a query or fragment.");
        }

        if (url.HostNameType is not (UriHostNameType.IPv4 or UriHostNameType.IPv6) &&
            !url.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"HTTP URL '{value}' must use an IP address or localhost, for example 0.0.0.0 to listen on all addresses.");
        }

        return url;
    }

    private static bool IsLoopback(Uri url) =>
        url.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(url.Host, out var address) && IPAddress.IsLoopback(address));

    /// <summary>Reads the password from a PSCredential that Export-Clixml saved. DPAPI encrypts it for the Windows user.</summary>
    private static string DecryptToken(string xml)
    {
        var secret = XDocument.Parse(xml).Descendants().FirstOrDefault(element => element.Name.LocalName == "SS")?.Value
            ?? throw new FormatException("The file holds no credential.");
        return Encoding.Unicode.GetString(ProtectedData.Unprotect(Convert.FromHexString(secret), null, DataProtectionScope.CurrentUser));
    }

    /// <summary>Reads a plain text token, or an encrypted one from the VM setup.</summary>
    private static string ReadTokenFile(string path)
    {
        try
        {
            var text = File.ReadAllText(path).Trim();
            return text.StartsWith('<') ? DecryptToken(text) : text;
        }
        catch (Exception ex) when (ex is XmlException or FormatException or CryptographicException)
        {
            throw new ArgumentException(
                $"Cannot decrypt the HTTP token file '{path}'. Only the Windows user who ran setup can read it. {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"Cannot read the HTTP token file '{path}': {ex.Message}", ex);
        }
    }
}
