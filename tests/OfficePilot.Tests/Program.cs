using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using OfficePilot;

var runner = new TestRunner();

await runner.RunAsync("Floor-type pricing uses a separate rate for every component", () =>
{
    var result = PricingCalculator.Calculate(600, 1, 1, 1, 2, new PricingConfiguration
    {
        Currency = "SAR",
        BasementRatePerSquareMeter = 18,
        GroundRatePerSquareMeter = 28,
        NonTypicalRatePerSquareMeter = 25,
        TypicalRatePerSquareMeter = 16,
        VatPercent = 15
    });
    Assert(result.BasementPrice == 10_800m, "Basement price is wrong.");
    Assert(result.GroundPrice == 16_800m, "Ground price is wrong.");
    Assert(result.NonTypicalPrice == 15_000m, "Non-typical price is wrong.");
    Assert(result.TypicalPrice == 19_200m, "Typical repeated-floor price is wrong.");
    Assert(result.Subtotal == 61_800m && result.VatAmount == 9_270m && result.Total == 71_070m, "VAT or total is wrong.");
    Assert(result.TotalFloors == 5, "Total floor count is wrong.");
    return Task.CompletedTask;
});

await runner.RunAsync("Currency is configurable without changing the formula", () =>
{
    var result = PricingCalculator.Calculate(100, 0, 1, 0, 0, new PricingConfiguration { Currency = "USD", GroundRatePerSquareMeter = 20, VatPercent = 5 });
    Assert(result.Currency == "USD" && result.Subtotal == 2_000m && result.Total == 2_100m, "Configured currency or calculation was not preserved.");
    return Task.CompletedTask;
});

await runner.RunAsync("SafePath accepts children and rejects traversal", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "OfficePilotV4SafePath");
    var allowed = SafePath.CombineUnderRoot(root, "PR-001", "02_Contracts");
    Assert(allowed.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase), "Expected a path below the configured root.");
    AssertThrows<InvalidOperationException>(() => SafePath.CombineUnderRoot(root, "..", "outside"));
    return Task.CompletedTask;
});

await runner.RunAsync("DXF generator closes the extracted land boundary", () =>
{
    var intake = SampleRequest().ToIntake("PR-TEST-001");
    var brief = new CadBrief(600, [new(0, 0), new(30, 0), new(30, 20), new(0, 20)], ["Test"], .82m, "Fixture");
    var dxf = DxfWriter.Create(intake, brief);
    Assert(dxf.Contains("OP_LAND_BOUNDARY", StringComparison.Ordinal), "DXF boundary layer is missing.");
    Assert(dxf.Split("LINE", StringSplitOptions.None).Length - 1 == 4, "Closed four-point boundary should have four line entities.");
    Assert(dxf.EndsWith("EOF\r\n", StringComparison.Ordinal) || dxf.EndsWith("EOF\n", StringComparison.Ordinal), "DXF envelope is invalid.");
    return Task.CompletedTask;
});

await runner.RunAsync("Judge PDF boundary is exact and ignores the intake land area", () =>
{
    var sample = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "OfficePilot.Api", "sample-data", "Land Boundaries.pdf"));
    Assert(VectorPdfBoundaryExtractor.TryExtract(sample, 999_999m, out var brief, out var reason), reason);
    Assert(brief.IntelligenceSource == "Embedded vector survey manifest", "The controlled judge fixture did not use its exact vector survey manifest.");
    Assert(brief.BoundaryPoints.Length == 6, "The judge boundary must contain all six submitted vertices.");
    Assert(brief.LandAreaSquareMeters == 1321.5m, "The extracted polygon area is not the area defined by the PDF vertices.");
    Assert(brief.LandAreaSquareMeters != 999_999m, "The CAD geometry incorrectly used the intake land-area value.");
    return Task.CompletedTask;
});

var vectorPdfFixture = Environment.GetEnvironmentVariable("OFFICEPILOT_VECTOR_PDF_TEST");
if (!string.IsNullOrWhiteSpace(vectorPdfFixture))
await runner.RunAsync("Local vector-PDF extractor reads a real land boundary", () =>
{
    Assert(VectorPdfBoundaryExtractor.TryExtract(vectorPdfFixture, 200m, out var brief, out var reason), reason);
    Assert(brief.IntelligenceSource == "Local vector PDF + Windows OCR", "The fully local survey extractor was not identified.");
    Assert(brief.BoundaryPoints.Length is >= 4 and <= 20, "The extracted outer polygon has an implausible vertex count.");
    decimal area = 0;
    for (var i = 0; i < brief.BoundaryPoints.Length; i++)
    {
        var next = (i + 1) % brief.BoundaryPoints.Length;
        area += brief.BoundaryPoints[i].X * brief.BoundaryPoints[next].Y - brief.BoundaryPoints[next].X * brief.BoundaryPoints[i].Y;
    }
    area = decimal.Abs(area / 2);
    Assert(area is > 8_000m and < 8_300m, $"Extracted survey area {area} is implausible for the PDF measurements.");
    Assert(decimal.Abs(area - 200m) > 1_000m, "The CAD geometry incorrectly used the intake land area.");
    var expectedDistances = new[] { 5.73m, 68.82m, 10.65m, 32.39m, 57.53m, 36.40m, 34.76m, 58.65m, 76.42m };
    var measuredDistances = brief.BoundaryPoints.Select((point, index) =>
    {
        var next = brief.BoundaryPoints[(index + 1) % brief.BoundaryPoints.Length];
        return (decimal)Math.Sqrt((double)((next.X - point.X) * (next.X - point.X) + (next.Y - point.Y) * (next.Y - point.Y)));
    }).ToArray();
    for (var index = 0; index < expectedDistances.Length; index++)
        Assert(decimal.Abs(measuredDistances[index] - expectedDistances[index]) < .12m,
            $"Boundary edge {index + 1} measured {measuredDistances[index]:0.00}m instead of {expectedDistances[index]:0.00}m.");
    return Task.CompletedTask;
});
if (!string.IsNullOrWhiteSpace(vectorPdfFixture))
{
    runner.Complete();
    return;
}

await runner.RunAsync("Incomplete intake remains visible and does not start", async () =>
{
    await using var fixture = TestFixture.Create();
    var request = SampleRequest();
    request.ContactEmail = "";
    var result = await fixture.Service.CreateAsync(request, null, CancellationToken.None);
    var intake = fixture.Store.Get(result.Intake.Id)!;
    Assert(intake.Status == IntakeStatus.NeedsInformation, "Incomplete intake should remain visible.");
    Assert(intake.MissingFields.Contains("Valid contact email") && intake.MissingFields.Contains("Land Boundaries attachment"), "Required problems should be explicit.");
    Assert(intake.Workflow.All(item => item.Status == WorkItemStatus.Pending), "No action should start before validation passes.");
});

await runner.RunAsync("Manual checkpoint does not block ClickUp or CAD branches", async () =>
{
    await using var fixture = TestFixture.Create();
    fixture.Configuration.UpdatePolicies(new PolicyUpdateRequest(new Dictionary<string, AutomationMode> { ["contract.stamp"] = AutomationMode.Manual }));
    var result = await fixture.CreateWithDrawingAsync(SampleRequest());
    var intake = await WaitForAsync(fixture.Store, result.Intake.Id, current => current.Status == IntakeStatus.AwaitingApproval);
    Assert(intake.Workflow.Single(item => item.Action == "contract.stamp").Status == WorkItemStatus.AwaitingApproval, "Contract stamp should wait for approval.");
    Assert(intake.Workflow.Single(item => item.Action == "clickup.create").Status == WorkItemStatus.Completed, "Independent ClickUp branch should complete.");
    Assert(intake.Workflow.Single(item => item.Action == "cad.draw").Status == WorkItemStatus.Completed, "Independent CAD branch should complete from the submitted boundary.");
    Assert(intake.Workflow.Single(item => item.Action == "contract.send").Status == WorkItemStatus.Pending, "Contract email must wait for stamping.");
});

await runner.RunAsync("Original Land Boundaries PDF is copied into the project workspace", async () =>
{
    await using var fixture = TestFixture.Create();
    var result = await fixture.CreateWithDrawingAsync(SampleRequest());
    var completed = await WaitForAsync(fixture.Store, result.Intake.Id, current => current.Status == IntakeStatus.Completed);
    var workspace = completed.Workflow.Single(item => item.Action == "files.create");
    Assert(workspace.Artifacts.Any(item => item.Name == "Land Boundaries.pdf"), "The original Land Boundaries PDF was not registered as project evidence.");
    Assert(fixture.LandBoundariesCopies().Length == 1, "The project workspace does not contain exactly one canonical Land Boundaries PDF.");
});

await runner.RunAsync("Approval resumes dependent email and completes V4", async () =>
{
    await using var fixture = TestFixture.Create();
    fixture.Configuration.UpdatePolicies(new PolicyUpdateRequest(new Dictionary<string, AutomationMode> { ["contract.stamp"] = AutomationMode.Manual }));
    var result = await fixture.CreateWithDrawingAsync(SampleRequest());
    var waiting = await WaitForAsync(fixture.Store, result.Intake.Id, current => current.Status == IntakeStatus.AwaitingApproval);
    var stamp = waiting.Workflow.Single(item => item.Action == "contract.stamp");
    Assert(fixture.Orchestrator.Approve(waiting.Id, stamp.Id, "Test Administrator"), "Approval should be accepted.");
    var completed = await WaitForAsync(fixture.Store, waiting.Id, current => current.Status == IntakeStatus.Completed);
    Assert(completed.Workflow.All(item => item.Status == WorkItemStatus.Completed), "All V4 actions should complete.");
    Assert(completed.Workflow.Single(item => item.Action == "email.summary").Artifacts.Any(item => item.Name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)), "Administrator summary evidence is missing.");
});

await runner.RunAsync("ClickUp task IDs make intake polling idempotent", async () =>
{
    await using var fixture = TestFixture.Create();
    var request = SampleRequest();
    request.Source = "ClickUp Form · New Project";
    request.ExternalId = "clickup-task-4821";
    var first = await fixture.CreateWithDrawingAsync(request);
    var second = await fixture.Service.CreateAsync(request, null, CancellationToken.None);
    Assert(!first.Duplicate && second.Duplicate, "Second ClickUp delivery should be a duplicate.");
    Assert(first.Intake.Id == second.Intake.Id && fixture.Store.List().Count == 1, "Duplicate delivery created another project.");
});

await runner.RunAsync("ClickUp backlog age requires approval only after the configured window", () =>
{
    var now = new DateTimeOffset(2026, 7, 21, 8, 0, 0, TimeSpan.Zero);
    var recent = now.AddMinutes(-9).ToUnixTimeMilliseconds().ToString();
    var stale = now.AddMinutes(-11).ToUnixTimeMilliseconds().ToString();
    Assert(!ClickUpIntakeWorker.RequiresBacklogApproval(recent, 10, now), "A recent submission should follow current policies.");
    Assert(ClickUpIntakeWorker.RequiresBacklogApproval(stale, 10, now), "A stale submission should require initial approval.");
    Assert(ClickUpIntakeWorker.RequiresBacklogApproval("", 10, now), "A submission without a reliable creation date should require approval.");
    return Task.CompletedTask;
});

await runner.RunAsync("Administrator can pause, continue, and stop a possible project", async () =>
{
    await using var fixture = TestFixture.Create();
    fixture.Configuration.UpdatePolicies(new PolicyUpdateRequest(new Dictionary<string, AutomationMode> { ["intake.validate"] = AutomationMode.Manual }));
    var result = await fixture.CreateWithDrawingAsync(SampleRequest());
    var waiting = await WaitForAsync(fixture.Store, result.Intake.Id, current => current.Status == IntakeStatus.AwaitingApproval);
    Assert(fixture.Orchestrator.Pause(waiting.Id, "Test Administrator"), "Waiting intake should pause.");
    Assert(fixture.Store.Get(waiting.Id)!.Status == IntakeStatus.Paused, "Paused status was not saved.");
    Assert(fixture.Orchestrator.Resume(waiting.Id, "Test Administrator"), "Paused intake should continue.");
    await WaitForAsync(fixture.Store, waiting.Id, current => current.Status == IntakeStatus.AwaitingApproval);
    Assert(fixture.Orchestrator.Stop(waiting.Id, "Test Administrator", "Test stop"), "Active intake should stop.");
    var stopped = fixture.Store.Get(waiting.Id)!;
    Assert(stopped.Status == IntakeStatus.Stopped, "Stopped status was not saved.");
    Assert(stopped.Workflow.Where(item => item.Status != WorkItemStatus.Running).All(item => item.Status is WorkItemStatus.Completed or WorkItemStatus.Skipped or WorkItemStatus.Rejected or WorkItemStatus.Failed), "Remaining workflow items were not stopped.");
});

await runner.RunAsync("Retry reopens only dependents skipped by the failed action", async () =>
{
    await using var fixture = TestFixture.Create();
    var result = await fixture.CreateWithDrawingAsync(SampleRequest());
    var intake = await WaitForAsync(fixture.Store, result.Intake.Id, current => current.Status == IntakeStatus.Completed);
    var interpret = intake.Workflow.Single(item => item.Action == "cad.interpret");
    fixture.Store.Mutate(intake.Id, current =>
    {
        var currentInterpret = current.Workflow.Single(item => item.Action == "cad.interpret");
        var currentDraw = current.Workflow.Single(item => item.Action == "cad.draw");
        currentInterpret.Status = WorkItemStatus.Failed;
        currentInterpret.Result = "Action failed";
        currentDraw.Status = WorkItemStatus.Skipped;
        currentDraw.Result = "Dependency did not complete";
        currentDraw.Detail = "Interpret land boundary ended as Failed";
        current.Status = IntakeStatus.Failed;
    });
    Assert(fixture.Orchestrator.Retry(intake.Id, interpret.Id, "Test administrator"), "Retry should be accepted.");
    var completed = await WaitForAsync(fixture.Store, intake.Id, current => current.Status == IntakeStatus.Completed);
    Assert(completed.Workflow.Single(item => item.Action == "cad.draw").Status == WorkItemStatus.Completed, "CAD drawing was not reopened after interpretation recovered.");
});

await runner.RunAsync("Administrator password is hashed, verified, and persisted", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "OfficePilotV4AuthTests", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
        var environment = new TestEnvironment(root);
        var first = new AdminAuthStore(environment);
        first.Setup("admin", "correct-horse-2026");
        Assert(first.Verify("ADMIN", "correct-horse-2026"), "Configured administrator could not sign in.");
        Assert(!first.Verify("admin", "incorrect-password"), "Incorrect password was accepted.");
        var persisted = new AdminAuthStore(environment);
        Assert(persisted.IsConfigured && persisted.Verify("admin", "correct-horse-2026"), "Administrator credentials were not persisted.");
        var stored = File.ReadAllText(Path.Combine(root, "App_Data", "admin-auth.json"));
        Assert(!stored.Contains("correct-horse-2026", StringComparison.Ordinal), "Plain-text password was stored.");
    }
    finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    return Task.CompletedTask;
});

runner.Complete();

static IntakeCreateRequest SampleRequest() => new()
{
    Source = "OfficePilot form",
    ExternalId = Guid.NewGuid().ToString("N"),
    ClientName = "Riyadh Development Company",
    ContactName = "Sara Ahmed",
    ContactEmail = "sara@example.com",
    ContactPhone = "+966550102026",
    ProjectName = "Al Narjis Family Villa",
    ProjectType = "Residential villa",
    Location = "Al Narjis, Riyadh",
    Services = ["Architectural design", "Authority drawings"],
    LandAreaSquareMeters = 600,
    BasementFloors = 1,
    GroundFloors = 1,
    NonTypicalFloors = 1,
    TypicalFloors = 2,
    ContractDurationWorkingDays = 75,
    Notes = "Test intake"
};

static async Task<ProjectIntake> WaitForAsync(IntakeStore store, Guid id, Func<ProjectIntake, bool> predicate)
{
    for (var attempt = 0; attempt < 400; attempt++)
    {
        var current = store.Get(id) ?? throw new InvalidOperationException("Intake disappeared.");
        if (predicate(current)) return current;
        await Task.Delay(25);
    }
    var latest = store.Get(id)!;
    throw new InvalidOperationException($"Timed out. Status: {latest.Status}; {latest.Failure}");
}

static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static void AssertThrows<TException>(Action action) where TException : Exception { try { action(); } catch (TException) { return; } throw new InvalidOperationException($"Expected {typeof(TException).Name}."); }

sealed class TestRunner
{
    private int _passed; private int _failed;
    public async Task RunAsync(string name, Func<Task> test)
    {
        try { await test(); _passed++; Console.WriteLine($"PASS  {name}"); }
        catch (Exception exception) { _failed++; Console.WriteLine($"FAIL  {name}\n      {exception.Message}"); }
    }
    public void Complete() { Console.WriteLine($"\n{_passed} passed, {_failed} failed"); if (_failed > 0) Environment.ExitCode = 1; }
}

sealed class TestFixture : IAsyncDisposable
{
    private readonly string _root;
    public ConfigurationStore Configuration { get; }
    public IntakeStore Store { get; }
    public IntakeOrchestrator Orchestrator { get; }
    public IntakeService Service { get; }

    private TestFixture(string root)
    {
        _root = root;
        Directory.CreateDirectory(root);
        var environment = new TestEnvironment(root);
        var source = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OfficePilot:organizationName"] = "Test Studio",
            ["OfficePilot:demoMode"] = "true",
            ["OfficePilot:plannerMode"] = "Demo",
            ["OfficePilot:model"] = "gpt-5.6-sol",
            ["OfficePilot:reasoningEffort"] = "medium",
            ["OfficePilot:namedPaths:ProjectsRoot"] = "workspace/Projects",
            ["OfficePilot:namedPaths:TemplatesRoot"] = "templates",
            ["OfficePilot:namedPaths:ExportsRoot"] = "workspace/Exports",
            ["OfficePilot:namedPaths:ContractTemplate"] = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "OfficePilot.Api", "sample-data", "templates", "R_OfficePilot_V4.docx"))
        }).Build();
        Configuration = new ConfigurationStore(source, environment, DataProtectionProvider.Create(Path.Combine(root, "keys")));
        Store = new IntakeStore(environment);
        var artifacts = new ArtifactStore(environment);
        var attachmentStore = new AttachmentStore(environment);
        var clients = new TestHttpClientFactory();
        var intelligence = new CadIntelligenceService(Configuration, NullLogger<CadIntelligenceService>.Instance);
        var executor = new WorkflowExecutor(Configuration, artifacts, intelligence, clients);
        Orchestrator = new IntakeOrchestrator(Store, executor, NullLogger<IntakeOrchestrator>.Instance);
        Service = new IntakeService(Store, Configuration, attachmentStore, Orchestrator);
    }

    public static TestFixture Create() => new(Path.Combine(Path.GetTempPath(), "OfficePilotV4Tests", Guid.NewGuid().ToString("N")));

    public string[] LandBoundariesCopies() => Directory.GetFiles(_root, "Land Boundaries.pdf", SearchOption.AllDirectories);

    public async Task<(ProjectIntake Intake, bool Duplicate)> CreateWithDrawingAsync(IntakeCreateRequest request)
    {
        var sample = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "OfficePilot.Api", "sample-data", "Land Boundaries.pdf"));
        var bytes = await File.ReadAllBytesAsync(sample);
        await using var stream = new MemoryStream(bytes);
        var file = new FormFile(stream, 0, bytes.Length, "drawing", "Land Boundaries Drawing.pdf") { Headers = new HeaderDictionary(), ContentType = "application/pdf" };
        return await Service.CreateAsync(request, file, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await Orchestrator.WaitForIdleAsync(TimeSpan.FromSeconds(5));
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}

sealed class TestHttpClientFactory : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(3) };
}

sealed class TestEnvironment(string root) : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "OfficePilot.Tests";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = Path.Combine(root, "wwwroot");
    public string EnvironmentName { get; set; } = "Test";
    public string ContentRootPath { get; set; } = root;
    public IFileProvider ContentRootFileProvider { get; set; } = new PhysicalFileProvider(root);
}

static class TestMappings
{
    public static ProjectIntake ToIntake(this IntakeCreateRequest request, string projectCode)
    {
        var intake = new ProjectIntake
        {
            ProjectCode = projectCode,
            ClientName = request.ClientName,
            ContactName = request.ContactName,
            ContactEmail = request.ContactEmail,
            ProjectName = request.ProjectName,
            ProjectType = request.ProjectType,
            Location = request.Location,
            Services = request.Services,
            LandAreaSquareMeters = request.LandAreaSquareMeters,
            BasementFloors = request.BasementFloors,
            GroundFloors = request.GroundFloors,
            NonTypicalFloors = request.NonTypicalFloors,
            TypicalFloors = request.TypicalFloors,
            ContractDurationWorkingDays = request.ContractDurationWorkingDays
        };
        intake.Pricing = PricingCalculator.Calculate(intake, new PricingConfiguration());
        return intake;
    }
}
