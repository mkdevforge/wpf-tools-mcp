namespace WpfToolsMcp.Contracts;

using System.Text.Json.Serialization;

public sealed record ToolErrorResponse(ToolErrorInfo Error);

public sealed record ToolErrorInfo(string Code, string Detail)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Stage { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Retryable { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RetryAfterMs { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RecoveryActions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToolErrorContext? Context { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiagnosticCauseInfo? Cause { get; init; }

    /// <summary>
    /// True if <see cref="Detail"/> only says in words what the code says. The error text then shows the message of
    /// the cause instead, because it is more exact. The JSON does not have this value.
    /// </summary>
    [JsonIgnore]
    public bool DetailRestatesCode { get; init; }
}

public sealed record DiagnosticCauseInfo(
    [property: JsonPropertyName("type")] string Type)
{
    [JsonPropertyName("message"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }

    [JsonPropertyName("details"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Details { get; init; }

    [JsonPropertyName("messageUnavailableReason"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MessageUnavailableReason { get; init; }

    /// <summary>
    /// True if the type is an exception of this program that derives from InvalidOperationException or
    /// ArgumentException. Its message has all the information, so the error text leaves out the type. The JSON does
    /// not have this value.
    /// </summary>
    [JsonIgnore]
    public bool TypeIsOwnException { get; init; }
}

public sealed record ToolErrorContext
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SessionId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? WindowHandle { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ElementId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InspectionBackend? Backend { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReturnedCandidates { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DiscoveredCandidates { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Truncated { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TruncatedReason { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ToolErrorCandidate>? Candidates { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<ToolErrorCandidateKind>))]
public enum ToolErrorCandidateKind
{
    Process,
    Element
}

public sealed record ToolErrorCandidate(ToolErrorCandidateKind Kind, int Index)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProcessInstanceId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Pid { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? WindowHandle { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ElementId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProcessName { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StartTimeUtc { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MainWindowTitle { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExecutablePath { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExecutablePathUnavailableReason { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ElementType { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AutomationId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    [JsonPropertyName("xpath"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? XPath { get; init; }

    [JsonPropertyName("xpathOmitted"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? XPathOmitted { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Rect? Bounds { get; init; }
}
