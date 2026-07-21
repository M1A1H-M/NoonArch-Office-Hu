using System.Net.Mail;

namespace OfficePilot;

public sealed class IntakeService(
    IntakeStore store,
    ConfigurationStore configuration,
    AttachmentStore attachments,
    IntakeOrchestrator orchestrator)
{
    public async Task<(ProjectIntake Intake, bool Duplicate)> CreateAsync(
        IntakeCreateRequest request,
        IFormFile? drawing,
        CancellationToken cancellationToken,
        bool requireInitialApproval = false)
    {
        var intake = Map(request);
        intake.Workflow = WorkflowCatalog.CreateWorkflow(configuration.Snapshot());
        if (requireInitialApproval)
            intake.Workflow.First(item => item.Action == "intake.validate").Mode = AutomationMode.Manual;
        var added = store.Add(intake);
        if (added.Duplicate) return added;

        if (drawing is not null)
        {
            var saved = await attachments.SaveAsync(added.Intake.Id, drawing, cancellationToken);
            store.Mutate(added.Intake.Id, current => current.Attachments.Add(saved));
            store.AddAudit("NoonArch Office Hub", "intake.attachment.saved", added.Intake.Id, saved.Name, $"{saved.Size} bytes", "Saved");
        }

        ValidateAndStart(added.Intake.Id);
        return (store.Get(added.Intake.Id)!, false);
    }

    public ProjectIntake? Update(Guid id, IntakeCreateRequest request)
    {
        var updated = store.Mutate(id, current =>
        {
            var replacement = Map(request);
            current.Source = replacement.Source;
            current.ExternalId = replacement.ExternalId;
            current.ClientName = replacement.ClientName;
            current.ContactName = replacement.ContactName;
            current.ContactEmail = replacement.ContactEmail;
            current.ContactPhone = replacement.ContactPhone;
            current.ProjectName = replacement.ProjectName;
            current.ProjectType = replacement.ProjectType;
            current.Location = replacement.Location;
            current.Services = replacement.Services;
            current.LandAreaSquareMeters = replacement.LandAreaSquareMeters;
            current.BasementFloors = replacement.BasementFloors;
            current.GroundFloors = replacement.GroundFloors;
            current.NonTypicalFloors = replacement.NonTypicalFloors;
            current.TypicalFloors = replacement.TypicalFloors;
            current.ContractDurationWorkingDays = replacement.ContractDurationWorkingDays;
            current.Pricing = PricingCalculator.Calculate(replacement, configuration.Snapshot().Pricing);
            current.Notes = replacement.Notes;
        });
        if (!updated) return null;
        store.AddAudit("Administrator", "intake.updated", id, id.ToString(), "Intake information updated", "Saved");
        ValidateAndStart(id);
        return store.Get(id);
    }

    public async Task<ProjectIntake?> AddAttachmentAsync(Guid id, IFormFile file, CancellationToken cancellationToken)
    {
        if (store.Get(id) is null) return null;
        var saved = await attachments.SaveAsync(id, file, cancellationToken);
        store.Mutate(id, current => current.Attachments.Add(saved));
        store.AddAudit("Administrator", "intake.attachment.saved", id, saved.Name, $"{saved.Size} bytes", "Saved");
        ValidateAndStart(id);
        return store.Get(id);
    }

    private void ValidateAndStart(Guid id)
    {
        var intake = store.Get(id) ?? throw new InvalidOperationException("Intake not found.");
        var held = intake.Status is IntakeStatus.Paused or IntakeStatus.Stopped;
        var missing = Validate(intake);
        store.Mutate(id, current =>
        {
            current.MissingFields = missing;
            current.Failure = null;
            if (held) return;
            if (missing.Count > 0)
            {
                current.Status = IntakeStatus.NeedsInformation;
                return;
            }
            if (current.Workflow.Count == 0) current.Workflow = WorkflowCatalog.CreateWorkflow(configuration.Snapshot());
            if (current.Status is IntakeStatus.Received or IntakeStatus.NeedsInformation or IntakeStatus.Failed)
                current.Status = IntakeStatus.Processing;
        });

        if (held) return;
        if (missing.Count > 0)
        {
            store.AddAudit("Validation engine", "intake.needs_information", id, intake.IntakeNumber, string.Join(", ", missing), "Waiting");
            return;
        }

        store.AddAudit("Validation engine", "intake.validated", id, intake.IntakeNumber, "Required intake fields are present", "Ready");
        orchestrator.Start(id);
    }

    public static List<string> Validate(ProjectIntake intake)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(intake.ClientName)) missing.Add("Client name");
        if (!IsEmail(intake.ContactEmail)) missing.Add("Valid contact email");
        if (string.IsNullOrWhiteSpace(intake.ProjectName)) missing.Add("Project name");
        if (string.IsNullOrWhiteSpace(intake.ProjectType)) missing.Add("Project type");
        if (string.IsNullOrWhiteSpace(intake.Location)) missing.Add("Location");
        if (intake.Services.Count == 0) missing.Add("At least one service");
        if (intake.LandAreaSquareMeters <= 0) missing.Add("Land area");
        if (intake.BasementFloors < 0 || intake.GroundFloors < 0 || intake.NonTypicalFloors < 0 || intake.TypicalFloors < 0)
            missing.Add("Valid floor counts");
        if (intake.BasementFloors + intake.GroundFloors + intake.NonTypicalFloors + intake.TypicalFloors <= 0)
            missing.Add("At least one floor");
        if (intake.ContractDurationWorkingDays <= 0) missing.Add("Contract duration in working days");
        if (intake.Attachments.Count == 0) missing.Add("Land Boundaries attachment");
        return missing;
    }

    private static bool IsEmail(string value)
    {
        try { return new MailAddress(value).Address.Equals(value, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private ProjectIntake Map(IntakeCreateRequest request)
    {
        var intake = new ProjectIntake
        {
        Source = string.IsNullOrWhiteSpace(request.Source) ? "Office Hub form" : request.Source.Trim(),
        ExternalId = string.IsNullOrWhiteSpace(request.ExternalId) ? null : request.ExternalId.Trim(),
        ClientName = Clean(request.ClientName),
        ContactName = Clean(request.ContactName),
        ContactEmail = Clean(request.ContactEmail),
        ContactPhone = Clean(request.ContactPhone),
        ProjectName = Clean(request.ProjectName),
        ProjectType = Clean(request.ProjectType),
        Location = Clean(request.Location),
        Services = (request.Services ?? []).Where(service => !string.IsNullOrWhiteSpace(service)).Select(service => service.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        LandAreaSquareMeters = request.LandAreaSquareMeters,
        BasementFloors = request.BasementFloors,
        GroundFloors = request.GroundFloors,
        NonTypicalFloors = request.NonTypicalFloors,
        TypicalFloors = request.TypicalFloors,
        ContractDurationWorkingDays = request.ContractDurationWorkingDays,
        Notes = Clean(request.Notes)
        };
        intake.Pricing = PricingCalculator.Calculate(intake, configuration.Snapshot().Pricing);
        return intake;
    }

    private static string Clean(string? value) => value?.Trim() ?? string.Empty;
}
