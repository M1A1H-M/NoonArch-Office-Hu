using System.Text.Json.Serialization;

namespace OfficePilot;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AutomationMode
{
    Automatic,
    Manual,
    Disabled
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IntakeStatus
{
    Received,
    NeedsInformation,
    Processing,
    AwaitingApproval,
    Paused,
    Stopped,
    Completed,
    Failed
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WorkItemStatus
{
    Pending,
    Running,
    AwaitingApproval,
    Completed,
    Skipped,
    Rejected,
    Failed
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RiskLevel
{
    Read,
    Low,
    Medium,
    High,
    Critical
}

public sealed class ProjectIntake
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string IntakeNumber { get; set; } = string.Empty;
    public string Source { get; set; } = "Office Hub form";
    public string? ExternalId { get; set; }
    public string ClientName { get; set; } = string.Empty;
    public string ContactName { get; set; } = string.Empty;
    public string ContactEmail { get; set; } = string.Empty;
    public string ContactPhone { get; set; } = string.Empty;
    public string ProjectName { get; set; } = string.Empty;
    public string ProjectType { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public List<string> Services { get; set; } = [];
    public decimal LandAreaSquareMeters { get; set; }
    public int BasementFloors { get; set; }
    public int GroundFloors { get; set; } = 1;
    public int NonTypicalFloors { get; set; }
    public int TypicalFloors { get; set; }
    public int ContractDurationWorkingDays { get; set; } = 60;
    public PricingSnapshot Pricing { get; set; } = new();
    public string Notes { get; set; } = string.Empty;
    public string? ProjectCode { get; set; }
    public IntakeStatus Status { get; set; } = IntakeStatus.Received;
    public List<string> MissingFields { get; set; } = [];
    public List<IntakeAttachment> Attachments { get; set; } = [];
    public List<WorkflowItem> Workflow { get; set; } = [];
    public Dictionary<string, string> ExternalReferences { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public string? Failure { get; set; }
}

public sealed record IntakeAttachment(
    Guid Id,
    string Name,
    string ContentType,
    long Size,
    string StoredPath,
    string DownloadUrl);

public sealed class WorkflowItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Action { get; init; } = string.Empty;
    public string ConnectorId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public int Order { get; init; }
    public RiskLevel Risk { get; init; }
    public AutomationMode Mode { get; set; }
    public List<string> DependsOn { get; init; } = [];
    public WorkItemStatus Status { get; set; } = WorkItemStatus.Pending;
    public int Attempts { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public string? ApprovedBy { get; set; }
    public string? Result { get; set; }
    public string? Detail { get; set; }
    public List<ArtifactInfo> Artifacts { get; set; } = [];
}

public sealed record WorkflowDefinition(
    int Order,
    string Action,
    string ConnectorId,
    string Title,
    string Description,
    RiskLevel Risk,
    string[] DependsOn,
    AutomationMode DefaultMode);

public sealed record ArtifactInfo(
    Guid Id,
    string Name,
    string ContentType,
    long Size,
    string DownloadUrl);

public sealed record ActionPolicy(
    string Action,
    string Title,
    string ConnectorId,
    RiskLevel Risk,
    AutomationMode Mode,
    string[] DependsOn);

public sealed record ConfigField(
    string Key,
    string Label,
    string Type,
    string Placeholder,
    bool Required = false,
    bool Secret = false);

public sealed class ConnectorDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Icon { get; init; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public string Mode { get; set; } = "Demo";
    public string Health { get; set; } = "Ready";
    public string HealthDetail { get; set; } = "Demo adapter available";
    public bool SecretConfigured { get; set; }
    public List<string> Actions { get; init; } = [];
    public List<ConfigField> Fields { get; init; } = [];
    public Dictionary<string, string> Settings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class OfficePilotConfiguration
{
    public string OrganizationName { get; set; } = "Noon Architectural Engineering";
    public bool DemoMode { get; set; } = true;
    public string PlannerMode { get; set; } = "Demo";
    public string Model { get; set; } = "gpt-5.6-sol";
    public string ReasoningEffort { get; set; } = "medium";
    public Dictionary<string, string> NamedPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ConnectorConfiguration> Connectors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, AutomationMode> ActionPolicies { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public PricingConfiguration Pricing { get; set; } = new();
    public string? OpenAiSecretCipher { get; set; }
}

public sealed class PricingConfiguration
{
    public string Currency { get; set; } = "SAR";
    public decimal BasementRatePerSquareMeter { get; set; } = 18m;
    public decimal GroundRatePerSquareMeter { get; set; } = 28m;
    public decimal NonTypicalRatePerSquareMeter { get; set; } = 25m;
    public decimal TypicalRatePerSquareMeter { get; set; } = 16m;
    public decimal VatPercent { get; set; } = 15m;
}

public sealed class PricingSnapshot
{
    public string Currency { get; set; } = "SAR";
    public decimal LandAreaSquareMeters { get; set; }
    public decimal BasementRatePerSquareMeter { get; set; }
    public decimal GroundRatePerSquareMeter { get; set; }
    public decimal NonTypicalRatePerSquareMeter { get; set; }
    public decimal TypicalRatePerSquareMeter { get; set; }
    public decimal BasementPrice { get; set; }
    public decimal GroundPrice { get; set; }
    public decimal NonTypicalPrice { get; set; }
    public decimal TypicalPrice { get; set; }
    public decimal Subtotal { get; set; }
    public decimal VatPercent { get; set; }
    public decimal VatAmount { get; set; }
    public decimal Total { get; set; }
    public int TotalFloors { get; set; }
    public DateTimeOffset CalculatedAt { get; set; }
}

public sealed class ConnectorConfiguration
{
    public bool Enabled { get; set; } = true;
    public string Mode { get; set; } = "Demo";
    public Dictionary<string, string> Settings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? SecretCipher { get; set; }
}

public sealed record PublicSettings(
    string OrganizationName,
    bool DemoMode,
    string PlannerMode,
    string Model,
    string ReasoningEffort,
    Dictionary<string, string> NamedPaths,
    bool OpenAiConfigured,
    IReadOnlyList<ActionPolicy> ActionPolicies,
    PricingConfiguration Pricing);

public sealed class IntakeCreateRequest
{
    public string Source { get; set; } = "Office Hub form";
    public string? ExternalId { get; set; }
    public string ClientName { get; set; } = string.Empty;
    public string ContactName { get; set; } = string.Empty;
    public string ContactEmail { get; set; } = string.Empty;
    public string ContactPhone { get; set; } = string.Empty;
    public string ProjectName { get; set; } = string.Empty;
    public string ProjectType { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public List<string> Services { get; set; } = [];
    public decimal LandAreaSquareMeters { get; set; }
    public int BasementFloors { get; set; }
    public int GroundFloors { get; set; } = 1;
    public int NonTypicalFloors { get; set; }
    public int TypicalFloors { get; set; }
    public int ContractDurationWorkingDays { get; set; } = 60;
    public string Notes { get; set; } = string.Empty;
}

public sealed record WorkItemDecisionRequest(string? DecidedBy, string? Reason);
public sealed record IntakeControlRequest(string? DecidedBy, string? Reason);
public sealed record AdminCredentialsRequest(string Username, string Password);
public sealed record PolicyUpdateRequest(Dictionary<string, AutomationMode> Policies);
public sealed record ConnectorUpdateRequest(bool Enabled, string Mode, Dictionary<string, string>? Settings, string? Secret);
public sealed record SettingsUpdateRequest(
    string OrganizationName,
    bool DemoMode,
    string PlannerMode,
    string Model,
    string ReasoningEffort,
    Dictionary<string, string> NamedPaths,
    PricingConfiguration Pricing,
    string? OpenAiApiKey);

public sealed record AuditEvent(
    Guid Id,
    DateTimeOffset Timestamp,
    string Actor,
    string Event,
    Guid? IntakeId,
    string Target,
    string Detail,
    string Outcome);

public sealed record WorkExecutionResult(
    string Summary,
    string Detail,
    IReadOnlyList<ArtifactInfo> Artifacts,
    IReadOnlyDictionary<string, string>? ExternalReferences = null);

public sealed record CadPoint(decimal X, decimal Y);

public sealed record CadBrief(
    decimal LandAreaSquareMeters,
    CadPoint[] BoundaryPoints,
    string[] Assumptions,
    decimal Confidence,
    string IntelligenceSource);
