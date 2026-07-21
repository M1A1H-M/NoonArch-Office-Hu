using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using OfficePilot;

var runtimeRoot = AppContext.BaseDirectory;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = runtimeRoot,
    WebRootPath = Path.Combine(runtimeRoot, "wwwroot")
});
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 16 * 1024 * 1024);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddDataProtection()
    .SetApplicationName("OfficePilot.V3")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "App_Data", "keys")));
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("ClickUpBridge", client => client.Timeout = TimeSpan.FromMinutes(4));
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins("http://localhost:5173")
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "OfficePilot.Admin";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddSingleton<AdminAuthStore>();
builder.Services.AddSingleton<ConfigurationStore>();
builder.Services.AddSingleton<IntakeStore>();
builder.Services.AddSingleton<ArtifactStore>();
builder.Services.AddSingleton<AttachmentStore>();
builder.Services.AddSingleton<ConnectorRegistry>();
builder.Services.AddSingleton<CadIntelligenceService>();
builder.Services.AddSingleton<WorkflowExecutor>();
builder.Services.AddSingleton<IntakeOrchestrator>();
builder.Services.AddSingleton<IntakeService>();
builder.Services.AddHostedService<ClickUpIntakeWorker>();

var app = builder.Build();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    var anonymous = HttpMethods.IsOptions(context.Request.Method) ||
        path.StartsWithSegments("/api/auth") ||
        path.Equals("/api/health") ||
        path.StartsWithSegments("/api/intakes/webhook");
    if (path.StartsWithSegments("/api") && !anonymous && context.User.Identity?.IsAuthenticated != true)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "Administrator sign-in required." });
        return;
    }
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/auth/status", (HttpContext context, AdminAuthStore auth) => Results.Ok(new
{
    configured = auth.IsConfigured,
    authenticated = context.User.Identity?.IsAuthenticated == true,
    username = context.User.Identity?.IsAuthenticated == true ? context.User.Identity.Name : null
}));

app.MapPost("/api/auth/setup", async (AdminCredentialsRequest request, HttpContext context, AdminAuthStore auth) =>
{
    try
    {
        auth.Setup(request.Username, request.Password);
        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Administrator(request.Username));
        return Results.Ok(new { configured = true, authenticated = true, username = request.Username.Trim() });
    }
    catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
    catch (InvalidOperationException exception) { return Results.Conflict(new { error = exception.Message }); }
});

app.MapPost("/api/auth/login", async (AdminCredentialsRequest request, HttpContext context, AdminAuthStore auth) =>
{
    if (!auth.Verify(request.Username, request.Password)) return Results.Unauthorized();
    await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Administrator(auth.Username ?? request.Username));
    return Results.Ok(new { configured = true, authenticated = true, username = auth.Username });
});

app.MapPost("/api/auth/logout", async (HttpContext context) =>
{
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.NoContent();
});

app.MapGet("/api/health", (ConfigurationStore configuration) => Results.Ok(new
{
    status = "healthy",
    service = "NoonArch Office Hub",
    mode = configuration.PublicSnapshot().DemoMode ? "Demo" : "Connected",
    timestamp = DateTimeOffset.UtcNow
}));

app.MapGet("/api/bootstrap", (ConfigurationStore configuration, ConnectorRegistry connectors, IntakeStore store) =>
{
    var intakes = store.List(limit: 50);
    var settings = configuration.PublicSnapshot();
    return Results.Ok(new
    {
        settings,
        connectors = connectors.DescribeAll(),
        intakes,
        metrics = new
        {
            possibleProjects = intakes.Count,
            needsInformation = intakes.Count(item => item.Status == IntakeStatus.NeedsInformation),
            processing = intakes.Count(item => item.Status == IntakeStatus.Processing),
            paused = intakes.Count(item => item.Status == IntakeStatus.Paused),
            stopped = intakes.Count(item => item.Status == IntakeStatus.Stopped),
            approvals = intakes.Sum(item => item.Workflow.Count(action => action.Status == WorkItemStatus.AwaitingApproval)),
            completed = intakes.Count(item => item.Status == IntakeStatus.Completed),
            failed = intakes.Count(item => item.Status == IntakeStatus.Failed),
            automaticActions = settings.ActionPolicies.Count(policy => policy.Mode == AutomationMode.Automatic)
        },
        demoIntake = new
        {
            clientName = "Riyadh Development Company",
            contactName = "Sara Ahmed",
            contactEmail = "sara@example.com",
            contactPhone = "+966 55 010 2026",
            projectName = "Al Narjis Family Villa",
            projectType = "Residential villa",
            location = "Al Narjis, Riyadh",
            services = new[] { "Architectural design", "Authority drawings" },
            landAreaSquareMeters = 600,
            basementFloors = 1,
            groundFloors = 1,
            nonTypicalFloors = 1,
            typicalFloors = 2,
            contractDurationWorkingDays = 75,
            notes = "Demo intake with the original Land Boundaries PDF."
        }
    });
});

app.MapGet("/api/intake-schema", () => Results.Ok(new
{
    source = "ClickUp Form · New Project",
    language = "English",
    immediate = true,
    fields = new object[]
    {
        new { name = "Project Name", type = "task_name", required = true },
        new { name = "Client Name", type = "text", required = true },
        new { name = "Contact Name", type = "text", required = false },
        new { name = "Contact Email", type = "email", required = true },
        new { name = "Contact Phone", type = "phone", required = false },
        new { name = "Project Type", type = "dropdown", required = true },
        new { name = "Project Location", type = "text", required = true },
        new { name = "Services Required", type = "labels", required = true },
        new { name = "Land Area (m²)", type = "number", required = true },
        new { name = "Basement Floors", type = "number", required = true },
        new { name = "Ground Floors", type = "number", required = true },
        new { name = "Non-Typical Floors", type = "number", required = true },
        new { name = "Typical Floors", type = "number", required = true },
        new { name = "Contract Duration (working days)", type = "number", required = true },
        new { name = "Project Notes", type = "long_text", required = false },
        new { name = "Land Boundaries", type = "attachment", required = true }
    },
    calculated = new[] { "Total Floors", "Floor-type price breakdown", "Subtotal", "VAT", "Contract Total", "Currency" }
}));

app.MapGet("/api/intakes", (IntakeStore store, string? status, int? limit) => Results.Ok(store.List(status, limit ?? 100)));
app.MapGet("/api/intakes/{id:guid}", (Guid id, IntakeStore store) => store.Get(id) is { } intake ? Results.Ok(intake) : Results.NotFound(new { error = "Intake not found" }));

app.MapPost("/api/intakes", async (HttpRequest http, IntakeService service, CancellationToken cancellationToken) =>
{
    try
    {
        var parsed = await IntakeRequestParser.ReadAsync(http, cancellationToken);
        var result = await service.CreateAsync(parsed.Request, parsed.Drawing, cancellationToken);
        return result.Duplicate
            ? Results.Ok(new { duplicate = true, intake = result.Intake })
            : Results.Created($"/api/intakes/{result.Intake.Id}", new { duplicate = false, intake = result.Intake });
    }
    catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
});

app.MapPost("/api/intakes/webhook/{source}", async (string source, IntakeCreateRequest request, HttpRequest http, IntakeService service, ConfigurationStore configuration, CancellationToken cancellationToken) =>
{
    var settings = configuration.Snapshot();
    var connector = settings.Connectors.GetValueOrDefault("intake") ?? new ConnectorConfiguration();
    if (connector.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase))
    {
        var expected = configuration.GetConnectorSecret("intake");
        var supplied = http.Headers["X-OfficePilot-Webhook"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(supplied) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied)))
            return Results.Unauthorized();
    }
    request.Source = string.IsNullOrWhiteSpace(source) ? "Webhook" : source.Trim();
    var result = await service.CreateAsync(request, null, cancellationToken);
    return result.Duplicate
        ? Results.Ok(new { duplicate = true, intake = result.Intake })
        : Results.Created($"/api/intakes/{result.Intake.Id}", new { duplicate = false, intake = result.Intake });
});

app.MapPut("/api/intakes/{id:guid}", (Guid id, IntakeCreateRequest request, IntakeService service) =>
    service.Update(id, request) is { } intake ? Results.Ok(intake) : Results.NotFound(new { error = "Intake not found" }));

app.MapPost("/api/intakes/{id:guid}/attachments", async (Guid id, HttpRequest http, IntakeService service, CancellationToken cancellationToken) =>
{
    try
    {
        if (!http.HasFormContentType) return Results.BadRequest(new { error = "Upload multipart form data." });
        var form = await http.ReadFormAsync(cancellationToken);
        var file = form.Files.GetFile("drawing") ?? form.Files.FirstOrDefault();
        if (file is null) return Results.BadRequest(new { error = "Select a drawing file." });
        return await service.AddAttachmentAsync(id, file, cancellationToken) is { } intake
            ? Results.Ok(intake)
            : Results.NotFound(new { error = "Intake not found" });
    }
    catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
});

app.MapPost("/api/intakes/{id:guid}/actions/{itemId:guid}/approve", (Guid id, Guid itemId, WorkItemDecisionRequest request, IntakeOrchestrator orchestrator) =>
{
    var actor = string.IsNullOrWhiteSpace(request.DecidedBy) ? "Administrator" : request.DecidedBy.Trim();
    return orchestrator.Approve(id, itemId, actor)
        ? Results.Accepted($"/api/intakes/{id}")
        : Results.Conflict(new { error = "Only actions awaiting approval can be approved." });
});

app.MapPost("/api/intakes/{id:guid}/actions/{itemId:guid}/reject", (Guid id, Guid itemId, WorkItemDecisionRequest request, IntakeOrchestrator orchestrator) =>
{
    var actor = string.IsNullOrWhiteSpace(request.DecidedBy) ? "Administrator" : request.DecidedBy.Trim();
    return orchestrator.Reject(id, itemId, actor, request.Reason)
        ? Results.Accepted($"/api/intakes/{id}")
        : Results.Conflict(new { error = "Only actions awaiting approval can be rejected." });
});

app.MapPost("/api/intakes/{id:guid}/actions/{itemId:guid}/retry", (Guid id, Guid itemId, WorkItemDecisionRequest request, IntakeOrchestrator orchestrator) =>
{
    var actor = string.IsNullOrWhiteSpace(request.DecidedBy) ? "Administrator" : request.DecidedBy.Trim();
    return orchestrator.Retry(id, itemId, actor)
        ? Results.Accepted($"/api/intakes/{id}")
        : Results.Conflict(new { error = "Only failed actions can be retried." });
});

app.MapPost("/api/intakes/{id:guid}/pause", (Guid id, IntakeControlRequest request, IntakeOrchestrator orchestrator) =>
{
    var actor = string.IsNullOrWhiteSpace(request.DecidedBy) ? "Administrator" : request.DecidedBy.Trim();
    return orchestrator.Pause(id, actor)
        ? Results.Accepted($"/api/intakes/{id}")
        : Results.Conflict(new { error = "Only an active possible project can be paused." });
});

app.MapPost("/api/intakes/{id:guid}/resume", (Guid id, IntakeControlRequest request, IntakeOrchestrator orchestrator) =>
{
    var actor = string.IsNullOrWhiteSpace(request.DecidedBy) ? "Administrator" : request.DecidedBy.Trim();
    return orchestrator.Resume(id, actor)
        ? Results.Accepted($"/api/intakes/{id}")
        : Results.Conflict(new { error = "Only a paused possible project can be continued." });
});

app.MapPost("/api/intakes/{id:guid}/stop", (Guid id, IntakeControlRequest request, IntakeOrchestrator orchestrator) =>
{
    var actor = string.IsNullOrWhiteSpace(request.DecidedBy) ? "Administrator" : request.DecidedBy.Trim();
    return orchestrator.Stop(id, actor, request.Reason)
        ? Results.Accepted($"/api/intakes/{id}")
        : Results.Conflict(new { error = "This possible project is already completed or stopped." });
});

app.MapGet("/api/policies", (ConfigurationStore configuration) => Results.Ok(configuration.PublicSnapshot().ActionPolicies));
app.MapPut("/api/policies", (PolicyUpdateRequest request, ConfigurationStore configuration, IntakeStore store) =>
{
    try
    {
        var result = configuration.UpdatePolicies(request);
        store.AddAudit("Administrator", "policy.updated", null, "Workflow policies", $"{request.Policies.Count} actions changed", "Saved");
        return Results.Ok(result);
    }
    catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
});

app.MapGet("/api/connectors", (ConnectorRegistry connectors) => Results.Ok(connectors.DescribeAll()));
app.MapPost("/api/connectors/{id}/test", async (string id, ConnectorRegistry connectors, CancellationToken cancellationToken) =>
    await connectors.TestAsync(id, cancellationToken) is { } connector ? Results.Ok(connector) : Results.NotFound(new { error = "Connector not found" }));
app.MapPut("/api/connectors/{id}", (string id, ConnectorUpdateRequest request, ConnectorRegistry connectors, ConfigurationStore configuration, IntakeStore store) =>
{
    if (connectors.DescribeAll().All(connector => !connector.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) return Results.NotFound(new { error = "Connector not found" });
    configuration.UpdateConnector(id, request);
    store.AddAudit("Administrator", "connector.updated", null, id, $"Mode={request.Mode}; Enabled={request.Enabled}", "Saved");
    return Results.Ok(connectors.DescribeAll().First(connector => connector.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
});

app.MapGet("/api/settings", (ConfigurationStore configuration) => Results.Ok(configuration.PublicSnapshot()));
app.MapPut("/api/settings", (SettingsUpdateRequest request, ConfigurationStore configuration, IntakeStore store) =>
{
    try
    {
        var updated = configuration.Update(request);
        store.AddAudit("Administrator", "settings.updated", null, "NoonArch Office Hub", $"Planner={updated.PlannerMode}; Model={updated.Model}; Currency={updated.Pricing.Currency}", "Saved");
        return Results.Ok(updated);
    }
    catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
});

app.MapGet("/api/audit", (IntakeStore store, int? limit) => Results.Ok(store.Audit(limit ?? 100)));
app.MapGet("/api/artifacts/{id:guid}", (Guid id, ArtifactStore artifacts) =>
{
    var artifact = artifacts.Get(id);
    return artifact is not null && File.Exists(artifact.Path)
        ? Results.File(artifact.Path, artifact.ContentType, artifact.Name)
        : Results.NotFound(new { error = "Artifact not found" });
});
app.MapGet("/api/attachments/{intakeId:guid}/{attachmentId:guid}", (Guid intakeId, Guid attachmentId, IntakeStore store) =>
{
    var attachment = store.Get(intakeId)?.Attachments.FirstOrDefault(item => item.Id == attachmentId);
    return attachment is not null && File.Exists(attachment.StoredPath)
        ? Results.File(attachment.StoredPath, attachment.ContentType, attachment.Name)
        : Results.NotFound(new { error = "Attachment not found" });
});

app.Lifetime.ApplicationStarted.Register(() =>
{
    var store = app.Services.GetRequiredService<IntakeStore>();
    var orchestrator = app.Services.GetRequiredService<IntakeOrchestrator>();
    foreach (var intake in store.List(limit: 250)) orchestrator.RecoverSkippedDependencies(intake.Id);
    foreach (var intake in store.List(limit: 250).Where(item => item.Status is not IntakeStatus.Paused and not IntakeStatus.Stopped && item.MissingFields.Count == 0 && item.Workflow.Any(action => action.Status is WorkItemStatus.Pending or WorkItemStatus.Running)))
        orchestrator.Start(intake.Id);
});

app.MapFallbackToFile("index.html");
app.Run();

static ClaimsPrincipal Administrator(string username)
{
    var identity = new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, username.Trim()), new Claim(ClaimTypes.Role, "Administrator")],
        CookieAuthenticationDefaults.AuthenticationScheme);
    return new ClaimsPrincipal(identity);
}

public partial class Program;
