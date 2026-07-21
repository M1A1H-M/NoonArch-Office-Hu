using System.Globalization;
using System.Text.Json;

namespace OfficePilot;

public sealed class ClickUpIntakeWorker(
    IServiceProvider services,
    ConfigurationStore configuration,
    IntakeStore store,
    IHttpClientFactory clients,
    ILogger<ClickUpIntakeWorker> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await PollAsync(stoppingToken); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "ClickUp intake polling did not complete");
            }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        var snapshot = configuration.Snapshot();
        var connector = snapshot.Connectors.GetValueOrDefault("clickup");
        if (connector is null || !connector.Enabled || !connector.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase)) return;
        var listId = connector.Settings.GetValueOrDefault("intakeListId");
        if (string.IsNullOrWhiteSpace(listId)) return;
        var endpoint = (connector.Settings.GetValueOrDefault("endpoint") ?? "http://127.0.0.1:4177").TrimEnd('/');
        var backlogApprovalMinutes = int.TryParse(connector.Settings.GetValueOrDefault("backlogApprovalMinutes"), out var parsedMinutes)
            ? Math.Clamp(parsedMinutes, 1, 10_080)
            : 10;
        using var response = await clients.CreateClient().GetAsync($"{endpoint}/api/officepilot/intakes?listId={Uri.EscapeDataString(listId)}", cancellationToken);
        if (!response.IsSuccessStatusCode) return;
        var payload = JsonSerializer.Deserialize<ClickUpIntakesResponse>(await response.Content.ReadAsStringAsync(cancellationToken), JsonOptions);
        foreach (var task in (payload?.Tasks ?? []).OrderBy(item => item.DateCreated))
        {
            if (task.Attachments.Count == 0)
            {
                using var attachmentResponse = await clients.CreateClient().GetAsync(
                    $"{endpoint}/api/officepilot/intakes/{Uri.EscapeDataString(task.Id)}/attachments", cancellationToken);
                if (attachmentResponse.IsSuccessStatusCode)
                {
                    var attachmentPayload = JsonSerializer.Deserialize<ClickUpAttachmentsResponse>(
                        await attachmentResponse.Content.ReadAsStringAsync(cancellationToken), JsonOptions);
                    task.Attachments = attachmentPayload?.Attachments ?? [];
                }
            }
            var requireInitialApproval = RequiresBacklogApproval(task.DateCreated, backlogApprovalMinutes, DateTimeOffset.UtcNow);
            await ProcessTaskAsync(task, requireInitialApproval, cancellationToken);
        }
    }

    private async Task ProcessTaskAsync(ClickUpIntakeTask task, bool requireInitialApproval, CancellationToken cancellationToken)
    {
        const string source = "ClickUp Form · New Project";
        var existing = store.FindExternal(source, task.Id);
        IFormFile? drawing = null;
        MemoryStream? stream = null;
        var attachment = task.Attachments.FirstOrDefault(item =>
            item.Name.Contains("Land Bound", StringComparison.OrdinalIgnoreCase) ||
            item.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ||
            item.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase));
        if (attachment is not null && (existing is null || existing.Attachments.Count == 0))
        {
            var bytes = await clients.CreateClient().GetByteArrayAsync(attachment.Url, cancellationToken);
            stream = new MemoryStream(bytes);
            drawing = new FormFile(stream, 0, bytes.Length, "drawing", attachment.Name)
            {
                Headers = new HeaderDictionary(),
                ContentType = NormalizeContentType(attachment)
            };
        }

        try
        {
            using var scope = services.CreateScope();
            var intakeService = scope.ServiceProvider.GetRequiredService<IntakeService>();
            var mapped = Map(task, source);
            if (existing is null)
            {
                await intakeService.CreateAsync(mapped, drawing, cancellationToken, requireInitialApproval);
            }
            else
            {
                if (!Equivalent(existing, mapped)) intakeService.Update(existing.Id, mapped);
                if (drawing is not null) await intakeService.AddAttachmentAsync(existing.Id, drawing, cancellationToken);
            }
        }
        finally { stream?.Dispose(); }
    }

    private static IntakeCreateRequest Map(ClickUpIntakeTask task, string source)
    {
        string Field(params string[] names)
        {
            foreach (var name in names)
                if (task.CustomFields.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)) return value.Trim();
            return string.Empty;
        }
        return new IntakeCreateRequest
        {
            Source = source,
            ExternalId = task.Id,
            ProjectName = Field("Project Name") is { Length: > 0 } projectName ? projectName : task.Name,
            ClientName = Field("Client Name"),
            ContactName = Field("Contact Name"),
            ContactEmail = Field("Contact Email", "Email"),
            ContactPhone = Field("Contact Phone", "Phone"),
            ProjectType = Field("Project Type"),
            Location = FormattedLocation(Field("Project Location", "Location")),
            Services = Split(Field("Services Required", "Services")),
            LandAreaSquareMeters = Decimal(Field("Land Area (m²)", "Land Area (m2)", "Land Area")),
            BasementFloors = Integer(Field("Basement Floors")),
            GroundFloors = Integer(Field("Ground Floors"), 1),
            NonTypicalFloors = Integer(Field("Non-Typical Floors", "Non Typical Floors")),
            TypicalFloors = Integer(Field("Typical Floors")),
            ContractDurationWorkingDays = Integer(Field("Contract Duration (working days)", "Contract Duration"), 60),
            Notes = string.Join("\n\n", new[] { Field("Project Notes", "Notes"), task.Description }.Where(value => !string.IsNullOrWhiteSpace(value)))
        };
    }

    private static List<string> Split(string value) => value.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    public static bool RequiresBacklogApproval(string dateCreated, int minutes, DateTimeOffset now) =>
        !long.TryParse(dateCreated, out var created) ||
        now.ToUnixTimeMilliseconds() - created > TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 10_080)).TotalMilliseconds;
    private static bool Equivalent(ProjectIntake intake, IntakeCreateRequest request) =>
        string.Equals(intake.Source, request.Source, StringComparison.Ordinal) &&
        string.Equals(intake.ExternalId, request.ExternalId, StringComparison.Ordinal) &&
        string.Equals(intake.ClientName, request.ClientName, StringComparison.Ordinal) &&
        string.Equals(intake.ContactName, request.ContactName, StringComparison.Ordinal) &&
        string.Equals(intake.ContactEmail, request.ContactEmail, StringComparison.Ordinal) &&
        string.Equals(intake.ContactPhone, request.ContactPhone, StringComparison.Ordinal) &&
        string.Equals(intake.ProjectName, request.ProjectName, StringComparison.Ordinal) &&
        string.Equals(intake.ProjectType, request.ProjectType, StringComparison.Ordinal) &&
        string.Equals(intake.Location, request.Location, StringComparison.Ordinal) &&
        intake.Services.SequenceEqual(request.Services, StringComparer.OrdinalIgnoreCase) &&
        intake.LandAreaSquareMeters == request.LandAreaSquareMeters &&
        intake.BasementFloors == request.BasementFloors &&
        intake.GroundFloors == request.GroundFloors &&
        intake.NonTypicalFloors == request.NonTypicalFloors &&
        intake.TypicalFloors == request.TypicalFloors &&
        intake.ContractDurationWorkingDays == request.ContractDurationWorkingDays &&
        string.Equals(intake.Notes, request.Notes, StringComparison.Ordinal);
    private static string FormattedLocation(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.TrimStart().StartsWith('{')) return value;
        try
        {
            using var document = JsonDocument.Parse(value);
            return document.RootElement.TryGetProperty("formatted_address", out var address) && !string.IsNullOrWhiteSpace(address.GetString())
                ? address.GetString()!
                : value;
        }
        catch (JsonException) { return value; }
    }
    private static decimal Decimal(string value) => decimal.TryParse(value.Replace(",", string.Empty, StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    private static int Integer(string value, int fallback = 0) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;
    private static string NormalizeContentType(ClickUpAttachment value)
    {
        if (value.ContentType.Contains('/')) return value.ContentType;
        return Path.GetExtension(value.Name).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".dxf" => "application/dxf",
            _ => "application/octet-stream"
        };
    }

    private sealed class ClickUpIntakesResponse { public List<ClickUpIntakeTask> Tasks { get; set; } = []; }
    private sealed class ClickUpAttachmentsResponse { public List<ClickUpAttachment> Attachments { get; set; } = []; }
    private sealed class ClickUpIntakeTask
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string DateCreated { get; set; } = string.Empty;
        public Dictionary<string, string> CustomFields { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<ClickUpAttachment> Attachments { get; set; } = [];
    }
    private sealed class ClickUpAttachment
    {
        public string Name { get; set; } = string.Empty;
        public string ContentType { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
    }
}
