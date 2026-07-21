namespace OfficePilot;

public static class WorkflowCatalog
{
    public static readonly IReadOnlyList<WorkflowDefinition> Definitions =
    [
        new(10, "intake.validate", "intake", "Validate ClickUp intake", "Validate the required English form fields, land boundary attachment, and working-day duration.", RiskLevel.Read, [], AutomationMode.Automatic),
        new(20, "pricing.calculate", "pricing", "Calculate contract price", "Apply the saved rate for each floor type, then calculate VAT and the configured currency total.", RiskLevel.Low, ["intake.validate"], AutomationMode.Automatic),
        new(30, "files.create", "files", "Create project workspace", "Create the governed project folder structure using the R project code returned by Contracts.", RiskLevel.Low, ["contract.generate"], AutomationMode.Automatic),
        new(40, "contract.generate", "contracts", "Generate contract", "Send the intake and pricing snapshot to the Contracts tool and create DOCX evidence.", RiskLevel.Medium, ["pricing.calculate"], AutomationMode.Automatic),
        new(50, "contract.stamp", "contracts", "Create stamped PDF", "Wait for the Contracts PDF worker and collect the company-stamped agreement.", RiskLevel.Critical, ["contract.generate"], AutomationMode.Automatic),
        new(60, "contract.send", "email", "Email contract to client", "Send the stamped contract PDF through the configured Namecheap shared-hosting mailbox.", RiskLevel.High, ["contract.stamp"], AutomationMode.Automatic),
        new(70, "clickup.create", "clickup", "Create ClickUp project", "Create the R Projects List using the Contracts R-number, start now, and fit adjustable tasks into the contract working days.", RiskLevel.Medium, ["contract.generate"], AutomationMode.Automatic),
        new(80, "cad.interpret", "autocad", "Interpret land boundary", "Extract vector geometry and survey measurements locally; stop safely when local measurement validation is incomplete.", RiskLevel.Medium, ["contract.generate"], AutomationMode.Automatic),
        new(90, "cad.draw", "autocad", "Draw land boundary", "Always create the CAD boundary and review PDF; low confidence is recorded as a warning, not a blocker.", RiskLevel.High, ["cad.interpret"], AutomationMode.Automatic),
        new(100, "email.summary", "email", "Email administrator summary", "Send the administrator the project references, artifacts, and any non-blocking warnings.", RiskLevel.High, ["contract.send", "clickup.create", "cad.draw"], AutomationMode.Automatic)
    ];

    public static IReadOnlyList<ActionPolicy> Policies(OfficePilotConfiguration configuration) => Definitions
        .Select(definition => new ActionPolicy(
            definition.Action,
            definition.Title,
            definition.ConnectorId,
            definition.Risk,
            configuration.ActionPolicies.GetValueOrDefault(definition.Action, definition.DefaultMode),
            definition.DependsOn))
        .ToArray();

    public static List<WorkflowItem> CreateWorkflow(OfficePilotConfiguration configuration) => Definitions
        .Select(definition => new WorkflowItem
        {
            Order = definition.Order,
            Action = definition.Action,
            ConnectorId = definition.ConnectorId,
            Title = definition.Title,
            Description = definition.Description,
            Risk = definition.Risk,
            Mode = configuration.ActionPolicies.GetValueOrDefault(definition.Action, definition.DefaultMode),
            DependsOn = [.. definition.DependsOn]
        })
        .ToList();

    public static WorkflowDefinition Get(string action) => Definitions.FirstOrDefault(definition =>
        definition.Action.Equals(action, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"Workflow action '{action}' is not registered.");
}
