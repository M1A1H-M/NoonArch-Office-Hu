namespace OfficePilot;

public static class ConnectorCatalog
{
    public static readonly IReadOnlyList<ConnectorDescriptor> Descriptors =
    [
        Descriptor("intake", "Universal intake", "Sources", "Receives possible projects from the built-in form, generic webhooks, ClickUp, or another system.", "inbox",
            ["intake.validate"],
            [new("webhookToken", "Webhook token", "password", "••••••••", false, true)]),
        Descriptor("pricing", "Pricing policy", "Finance", "Calculates each floor type with its own administrator rate and snapshots the result.", "erp",
            ["pricing.calculate"], []),
        Descriptor("contracts", "Contracts", "Documents", "Uses the existing Contracts API and PDF worker to generate and stamp agreements.", "contract",
            ["contract.generate", "contract.stamp"],
            [new("endpoint", "Contracts API", "url", "http://127.0.0.1:5056/contracts"), new("username", "Contracts username", "text", "officepilot"), new("contractTypeId", "Office Hub contract type ID", "number", "1"), new("template", "Portable demo template", "text", "sample-data/templates/R_OfficePilot_V4.docx"), new("stampLabel", "Authorization mark", "text", "COMPANY STAMP"), new("secret", "Contracts password", "password", "••••••••", false, true)]),
        Descriptor("files", "Project files", "Workspace", "Creates idempotent governed project folders under the configured named root.", "folder",
            ["files.create"],
            [new("pathName", "Named path", "text", "ProjectsRoot")]),
        Descriptor("clickup", "ClickUp Control Center", "Delivery", "Reuses the configured R Projects List template and working-day scheduler without duplicating the ClickUp token.", "tasks",
            ["clickup.create"],
            [new("endpoint", "Local bridge", "url", "http://127.0.0.1:4177"), new("profileName", "Project profile", "text", "R Projects"), new("intakeListId", "ClickUp form submission List ID", "text", "Enter the List ID behind New Project"), new("backlogApprovalMinutes", "Backlog approval age (minutes)", "number", "10")]),
        Descriptor("autocad", "AI + AutoCAD", "Engineering", "Interprets uploaded PDFs and creates a DXF or validated AutoCAD entity batch.", "cad",
            ["cad.interpret", "cad.draw"],
            [new("endpoint", "Agent endpoint", "url", "http://127.0.0.1:52124"), new("executablePath", "AutoCAD executable", "text", @"C:\Program Files\Autodesk\AutoCAD 2025\acad.exe"), new("startupTimeoutSeconds", "Startup timeout (seconds)", "number", "120"), new("manualGptChatUrl", "Manual GPT chat link", "url", "https://chatgpt.com/g/..."), new("secret", "X-NoonArch-Key", "password", "••••••••", false, true)]),
        Descriptor("email", "Namecheap shared-hosting email", "Communication", "Sends the client contract and administrator completion or failure summaries over authenticated SMTP.", "email",
            ["contract.send", "email.summary"],
            [new("host", "SMTP server", "text", "server123.web-hosting.com"), new("port", "SMTP STARTTLS port", "number", "587"), new("username", "Mailbox username", "email", "projects@example.com"), new("from", "From address", "email", "projects@example.com"), new("adminEmail", "Administrator email", "email", "admin@example.com"), new("secret", "Mailbox password", "password", "••••••••", false, true)]),
        Descriptor("whatsapp", "WhatsApp Cloud API", "Available connectors", "Available for a future phase; it is deliberately not configured or used in this hackathon workflow.", "email", [], []),
        Descriptor("odoo", "Odoo invoicing", "Available connectors", "Available for a future phase; no customer, project, or invoice is created in V4.", "erp", [], [])
    ];

    private static ConnectorDescriptor Descriptor(string id, string name, string category, string description, string icon, string[] actions, ConfigField[] fields) => new()
    {
        Id = id,
        Name = name,
        Category = category,
        Description = description,
        Icon = icon,
        Actions = [.. actions],
        Fields = [.. fields]
    };
}

public sealed class ConnectorRegistry(ConfigurationStore configuration, IHttpClientFactory clients)
{
    public IReadOnlyList<ConnectorDescriptor> DescribeAll()
    {
        var snapshot = configuration.Snapshot();
        return ConnectorCatalog.Descriptors.Select(source =>
        {
            var descriptor = Clone(source);
            var configured = snapshot.Connectors.GetValueOrDefault(descriptor.Id) ?? new ConnectorConfiguration();
            descriptor.Enabled = configured.Enabled;
            descriptor.Mode = configured.Mode;
            descriptor.Settings = new Dictionary<string, string>(configured.Settings, StringComparer.OrdinalIgnoreCase);
            descriptor.SecretConfigured = !string.IsNullOrWhiteSpace(configured.SecretCipher);
            descriptor.Health = configured.Enabled ? (configured.Mode == "Demo" ? "Ready" : "Not tested") : "Disabled";
            descriptor.HealthDetail = configured.Enabled
                ? configured.Mode == "Demo" ? "Judge-safe demo adapter" : "Test the live connection before processing"
                : "Disabled by administrator";
            return descriptor;
        }).ToArray();
    }

    public async Task<ConnectorDescriptor?> TestAsync(string id, CancellationToken cancellationToken)
    {
        var descriptor = DescribeAll().FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (descriptor is null) return null;
        if (!descriptor.Enabled)
        {
            descriptor.Health = "Disabled";
            descriptor.HealthDetail = "Enable the connector before testing";
            return descriptor;
        }
        if (descriptor.Mode == "Demo")
        {
            descriptor.Health = "Ready";
            descriptor.HealthDetail = id == "autocad" ? "DXF generator and simulated CAD bridge ready" : "Judge-safe demo adapter ready";
            return descriptor;
        }

        try
        {
            if (id == "files")
            {
                var root = configuration.Snapshot().NamedPaths.GetValueOrDefault("ProjectsRoot");
                var healthy = !string.IsNullOrWhiteSpace(root);
                descriptor.Health = healthy ? "Ready" : "Needs attention";
                descriptor.HealthDetail = healthy ? $"ProjectsRoot mapped to {root}" : "Map ProjectsRoot in settings";
                return descriptor;
            }
            if (id == "intake" || id == "pricing")
            {
                descriptor.Health = "Ready";
                descriptor.HealthDetail = "Local workflow capability ready";
                return descriptor;
            }
            if (id == "email")
            {
                var required = new[] { "host", "username", "from", "adminEmail" };
                var missing = required.Where(key => string.IsNullOrWhiteSpace(descriptor.Settings.GetValueOrDefault(key))).ToArray();
                if (!descriptor.SecretConfigured) missing = [.. missing, "mailbox password"];
                descriptor.Health = missing.Length == 0 ? "Ready" : "Needs attention";
                descriptor.HealthDetail = missing.Length == 0
                    ? "Namecheap SMTP settings are complete; testing does not send a message"
                    : $"Configure: {string.Join(", ", missing)}";
                return descriptor;
            }

            var endpoint = descriptor.Settings.GetValueOrDefault("endpoint");
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)) throw new InvalidOperationException("Enter a valid endpoint URL");
            var healthUri = id switch
            {
                "autocad" => new Uri(uri, "/health"),
                "clickup" => new Uri(uri, "/api/officepilot/health"),
                "contracts" => new Uri(uri.ToString().TrimEnd('/') + "/api/health"),
                _ => uri
            };
            using var response = await clients.CreateClient().GetAsync(healthUri, cancellationToken);
            descriptor.Health = response.IsSuccessStatusCode ? "Ready" : "Needs attention";
            descriptor.HealthDetail = $"Endpoint returned HTTP {(int)response.StatusCode}";
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            descriptor.Health = "Needs attention";
            descriptor.HealthDetail = exception.Message;
        }
        return descriptor;
    }

    private static ConnectorDescriptor Clone(ConnectorDescriptor source) => new()
    {
        Id = source.Id,
        Name = source.Name,
        Category = source.Category,
        Description = source.Description,
        Icon = source.Icon,
        Actions = [.. source.Actions],
        Fields = [.. source.Fields]
    };
}
