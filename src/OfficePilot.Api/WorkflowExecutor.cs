using System.Globalization;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace OfficePilot;

public sealed class WorkflowExecutor(
    ConfigurationStore configurationStore,
    ArtifactStore artifacts,
    CadIntelligenceService intelligence,
    IHttpClientFactory clients)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<WorkExecutionResult> ExecuteAsync(ProjectIntake intake, WorkflowItem item, CancellationToken cancellationToken)
    {
        var configuration = configurationStore.Snapshot();
        var connector = configuration.Connectors.GetValueOrDefault(item.ConnectorId) ?? new ConnectorConfiguration();
        if (!connector.Enabled) throw new InvalidOperationException($"The {item.ConnectorId} connector is disabled.");
        return item.Action switch
        {
            "intake.validate" => Validate(intake),
            "pricing.calculate" => RecordPricing(intake),
            "files.create" => CreateWorkspace(intake, configuration),
            "contract.generate" => await GenerateContractAsync(intake, configuration, connector, cancellationToken),
            "contract.stamp" => await CollectStampedContractAsync(intake, configuration, connector, cancellationToken),
            "contract.send" => await SendContractAsync(intake, configuration, connector, cancellationToken),
            "clickup.create" => await CreateClickUpAsync(intake, connector, cancellationToken),
            "cad.interpret" => await InterpretCadAsync(intake, configuration, connector, cancellationToken),
            "cad.draw" => await DrawCadAsync(intake, configuration, connector, cancellationToken),
            "email.summary" => await SendSummaryAsync(intake, configuration, connector, cancellationToken),
            _ => throw new InvalidOperationException($"No executor is registered for '{item.Action}'.")
        };
    }

    public async Task NotifyFailureAsync(ProjectIntake intake, string failedAction, string detail, CancellationToken cancellationToken)
    {
        var configuration = configurationStore.Snapshot();
        var connector = configuration.Connectors.GetValueOrDefault("email") ?? new ConnectorConfiguration();
        var admin = Setting(connector, "adminEmail");
        var subject = $"NoonArch Office Hub warning · {intake.ProjectCode} · {failedAction}";
        var body = $"NoonArch Office Hub recorded a failed workflow step.\n\nProject: {intake.ProjectName}\nReference: {intake.ProjectCode}\nStep: {failedAction}\nDetail: {detail}\n\nIndependent automatic branches continue when their dependencies allow it.";
        artifacts.WriteText(intake.Id, $"{intake.ProjectCode}_{Slug(failedAction)}_Failure_Notice.eml", Eml(admin, subject, body), "message/rfc822");
        if (connector.Enabled && connector.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(admin))
            await SendSmtpAsync(connector, admin, subject, body, null, cancellationToken);
    }

    private static WorkExecutionResult Validate(ProjectIntake intake)
    {
        var missing = IntakeService.Validate(intake);
        if (missing.Count > 0) throw new InvalidOperationException($"Missing information: {string.Join(", ", missing)}");
        return Result($"{intake.IntakeNumber} validated", $"Project {intake.ProjectCode} accepted from {intake.Source}; work starts immediately");
    }

    private WorkExecutionResult RecordPricing(ProjectIntake intake)
    {
        if (intake.Pricing.Total <= 0) throw new InvalidOperationException("The calculated contract total must be greater than zero.");
        var priceArtifact = artifacts.WriteText(intake.Id, $"{Reference(intake)}_Pricing.json", JsonSerializer.Serialize(intake.Pricing, JsonOptions), "application/json");
        return Result(
            $"Contract total {Money(intake.Pricing.Total)} {intake.Pricing.Currency}",
            $"{intake.Pricing.TotalFloors} floor(s) · subtotal {Money(intake.Pricing.Subtotal)} · VAT {Money(intake.Pricing.VatAmount)}",
            priceArtifact);
    }

    private async Task<WorkExecutionResult> GenerateContractAsync(ProjectIntake intake, OfficePilotConfiguration configuration, ConnectorConfiguration connector, CancellationToken cancellationToken)
    {
        var directory = EnsureProjectFolder(intake, configuration, "02_Contracts");
        var fields = ContractFields(intake, configuration);
        if (!connector.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase))
        {
            var template = Setting(connector, "template", configuration.NamedPaths.GetValueOrDefault("ContractTemplate") ?? string.Empty);
            var contractNumber = DemoContractNumber(intake);
            fields["Contract Number / Project Code"] = contractNumber;
            fields["Contract Date"] = DateTimeOffset.Now.ToString("dd MMMM yyyy", CultureInfo.InvariantCulture);
            var docxPath = SafePath.CombineUnderRoot(directory, $"{Reference(intake)}_Service_Agreement.docx");
            DocxContentControlFiller.Fill(template, docxPath, fields);
            var draftPath = SafePath.CombineUnderRoot(directory, $"{intake.ProjectCode}_Service_Agreement_DRAFT.pdf");
            File.WriteAllBytes(draftPath, SimplePdf.Create($"SERVICE AGREEMENT · {intake.ProjectCode}", ContractLines(intake, configuration, "PDF worker pending")));
            return new WorkExecutionResult(
                "Contract DOCX generated",
                "Professional V4 template filled with the immutable pricing snapshot; PDF authorization is the next governed step",
                [artifacts.Register(intake.Id, docxPath, Path.GetFileName(docxPath), "application/vnd.openxmlformats-officedocument.wordprocessingml.document"), artifacts.Register(intake.Id, draftPath, Path.GetFileName(draftPath), "application/pdf")],
                new Dictionary<string, string> { ["contract.number"] = contractNumber, ["contract.docxPath"] = docxPath });
        }

        var token = await LoginContractsAsync(connector, cancellationToken);
        var endpoint = Setting(connector, "endpoint", "http://127.0.0.1:5056/contracts").TrimEnd('/');
        if (!int.TryParse(Setting(connector, "contractTypeId"), out var contractTypeId) || contractTypeId <= 0)
            throw new InvalidOperationException("Select the registered Hackathon contract type ID in Contracts connector settings.");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint + "/api/contracts/create");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new { contractTypeId, textPart = intake.ClientName, fields });
        using var response = await clients.CreateClient().SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Contracts create returned HTTP {(int)response.StatusCode}: {SafeError(text)}");
        var created = JsonSerializer.Deserialize<ContractCreateResponse>(text, JsonOptions) ?? throw new InvalidOperationException("Contracts returned an empty create response.");
        var createdArtifacts = new List<ArtifactInfo>();
        if (!string.IsNullOrWhiteSpace(created.DocxPath) && File.Exists(created.DocxPath))
        {
            var local = SafePath.CombineUnderRoot(directory, Path.GetFileName(created.DocxPath));
            File.Copy(created.DocxPath, local, overwrite: true);
            createdArtifacts.Add(artifacts.Register(intake.Id, local, Path.GetFileName(local), "application/vnd.openxmlformats-officedocument.wordprocessingml.document"));
        }
        return new WorkExecutionResult(
            $"Contract {created.NumberFull} created",
            "Existing Contracts API accepted the intake and queued its Word/PDF worker",
            createdArtifacts,
            new Dictionary<string, string>
            {
                ["contract.id"] = created.ContractId.ToString(CultureInfo.InvariantCulture),
                ["contract.number"] = created.NumberFull,
                ["contract.docxPath"] = created.DocxPath,
                ["contract.pdfPath"] = created.PdfPath,
                ["contract.folderPath"] = Path.GetDirectoryName(created.DocxPath) ?? string.Empty
            });
    }

    private async Task<WorkExecutionResult> CollectStampedContractAsync(ProjectIntake intake, OfficePilotConfiguration configuration, ConnectorConfiguration connector, CancellationToken cancellationToken)
    {
        var directory = EnsureProjectFolder(intake, configuration, "02_Contracts");
        var stamp = Setting(connector, "stampLabel", "COMPANY STAMP");
        if (!connector.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase))
        {
            var demoPdfPath = SafePath.CombineUnderRoot(directory, $"{intake.ProjectCode}_Service_Agreement_STAMPED.pdf");
            File.WriteAllBytes(demoPdfPath, SimplePdf.Create($"SERVICE AGREEMENT · {intake.ProjectCode}", ContractLines(intake, configuration, $"{stamp} · {DateTimeOffset.Now:dd MMM yyyy HH:mm zzz}")));
            var evidence = artifacts.WriteText(intake.Id, $"{intake.ProjectCode}_Stamp_Evidence.json", JsonSerializer.Serialize(new
            {
                intake.Id,
                intake.ProjectCode,
                authorizationMark = stamp,
                appliedAt = DateTimeOffset.UtcNow,
                statement = "Company authorization evidence; client signature is not claimed."
            }, JsonOptions), "application/json");
            return Result("Stamped contract PDF ready", "Company authorization applied; the contract remains unsigned by the client",
                artifacts.Register(intake.Id, demoPdfPath, Path.GetFileName(demoPdfPath), "application/pdf"), evidence);
        }

        if (!intake.ExternalReferences.TryGetValue("contract.id", out var contractId) || !int.TryParse(contractId, out var parsedId))
            throw new InvalidOperationException("The Contracts API did not provide a contract ID.");
        var token = await LoginContractsAsync(connector, cancellationToken);
        var endpoint = Setting(connector, "endpoint", "http://127.0.0.1:5056/contracts").TrimEnd('/');
        ContractStatusResponse? status = null;
        for (var attempt = 0; attempt < 90; attempt++)
        {
            using var statusRequest = new HttpRequestMessage(HttpMethod.Get, $"{endpoint}/api/contracts/{parsedId}/status");
            statusRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var statusResponse = await clients.CreateClient().SendAsync(statusRequest, cancellationToken);
            var statusText = await statusResponse.Content.ReadAsStringAsync(cancellationToken);
            if (!statusResponse.IsSuccessStatusCode) throw new InvalidOperationException($"Contracts status returned HTTP {(int)statusResponse.StatusCode}: {SafeError(statusText)}");
            status = JsonSerializer.Deserialize<ContractStatusResponse>(statusText, JsonOptions);
            if (status?.PdfStatus.Equals("Error", StringComparison.OrdinalIgnoreCase) == true)
                throw new InvalidOperationException($"Contracts PDF worker failed: {status.LastError}");
            if (status?.PdfStatus.Equals("Done", StringComparison.OrdinalIgnoreCase) == true && status.PdfExists) break;
            await Task.Delay(500, cancellationToken);
        }
        if (status?.PdfExists != true) throw new TimeoutException("Contracts PDF worker did not finish within 45 seconds.");
        using var pdfRequest = new HttpRequestMessage(HttpMethod.Get, $"{endpoint}/api/contracts/{parsedId}/pdf");
        pdfRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var pdfResponse = await clients.CreateClient().SendAsync(pdfRequest, cancellationToken);
        if (!pdfResponse.IsSuccessStatusCode) throw new InvalidOperationException($"Contracts PDF download returned HTTP {(int)pdfResponse.StatusCode}.");
        var pdfPath = SafePath.CombineUnderRoot(directory, $"{intake.ProjectCode}_Service_Agreement_STAMPED.pdf");
        await File.WriteAllBytesAsync(pdfPath, await pdfResponse.Content.ReadAsByteArrayAsync(cancellationToken), cancellationToken);
        return Result("Stamped contract PDF ready", $"Contracts PDF worker completed contract {status.NumberFull}", artifacts.Register(intake.Id, pdfPath, Path.GetFileName(pdfPath), "application/pdf"));
    }

    private WorkExecutionResult CreateWorkspace(ProjectIntake intake, OfficePilotConfiguration configuration)
    {
        var root = ProjectRoot(intake, configuration);
        Directory.CreateDirectory(root);
        foreach (var child in new[] { "00_Intake", "01_Admin", "02_Contracts", "03_Drawings", "04_ClickUp", "05_Correspondence", "06_Audit" })
            Directory.CreateDirectory(SafePath.CombineUnderRoot(root, child));
        var intakePath = SafePath.CombineUnderRoot(root, "00_Intake", $"{intake.IntakeNumber}_Intake.json");
        File.WriteAllText(intakePath, JsonSerializer.Serialize(new
        {
            intake.IntakeNumber,
            intake.Source,
            intake.ExternalId,
            submittedAt = intake.CreatedAt,
            intake.ClientName,
            intake.ContactName,
            intake.ContactEmail,
            intake.ContactPhone,
            intake.ProjectName,
            intake.ProjectType,
            intake.Location,
            intake.Services,
            intake.LandAreaSquareMeters,
            intake.BasementFloors,
            intake.GroundFloors,
            intake.NonTypicalFloors,
            intake.TypicalFloors,
            intake.ContractDurationWorkingDays,
            intake.Pricing,
            intake.Notes,
            attachment = intake.Attachments.FirstOrDefault()?.Name
        }, JsonOptions));
        var created = new List<ArtifactInfo>
        {
            artifacts.Register(intake.Id, intakePath, Path.GetFileName(intakePath), "application/json")
        };
        var landBoundaries = intake.Attachments.FirstOrDefault(item =>
            File.Exists(item.StoredPath) &&
            (item.Name.Contains("Land Boundaries", StringComparison.OrdinalIgnoreCase) ||
             item.Name.Contains("Land Boundary", StringComparison.OrdinalIgnoreCase)));
        landBoundaries ??= intake.Attachments.FirstOrDefault(item => File.Exists(item.StoredPath) &&
            (item.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) || item.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)));
        if (landBoundaries is not null)
        {
            var extension = Path.GetExtension(landBoundaries.Name);
            if (string.IsNullOrWhiteSpace(extension)) extension = landBoundaries.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ? ".pdf" : ".bin";
            var boundaryPath = SafePath.CombineUnderRoot(root, "00_Intake", $"Land Boundaries{extension.ToLowerInvariant()}");
            File.Copy(landBoundaries.StoredPath, boundaryPath, overwrite: true);
            created.Add(artifacts.Register(intake.Id, boundaryPath, Path.GetFileName(boundaryPath), landBoundaries.ContentType));
        }
        return new WorkExecutionResult(
            "Project workspace created",
            landBoundaries is null
                ? $"Project evidence filed under {Path.GetFileName(root)}"
                : $"Project evidence and the original Land Boundaries file were filed under {Path.GetFileName(root)}",
            created);
    }

    private async Task<WorkExecutionResult> CreateClickUpAsync(ProjectIntake intake, ConnectorConfiguration connector, CancellationToken cancellationToken)
    {
        var packagePayload = new
        {
            requestId = intake.Id.ToString("N"),
            profileName = Setting(connector, "profileName", "R Projects"),
            exactListName = intake.ProjectCode,
            contractDays = intake.ContractDurationWorkingDays,
            startDate = RiyadhToday()
        };
        if (!connector.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase))
        {
            var package = artifacts.WriteText(intake.Id, $"{intake.ProjectCode}_ClickUp_Project.json", JsonSerializer.Serialize(new
            {
                providerMode = "Demo",
                profile = "R Projects",
                idempotencyKey = intake.Id,
                request = packagePayload,
                scheduler = "Sunday–Thursday working-day critical path",
                expectedResult = "Project List created from the configured template and compressed when required"
            }, JsonOptions), "application/json");
            return Result("ClickUp project prepared", $"R Projects · starts {RiyadhToday()} · {intake.ContractDurationWorkingDays} working days", package);
        }

        var endpoint = Setting(connector, "endpoint", "http://127.0.0.1:4177").TrimEnd('/');
        var client = clients.CreateClient("ClickUpBridge");
        using var response = await client.PostAsJsonAsync(endpoint + "/api/officepilot/projects", packagePayload, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"ClickUp Control Center returned HTTP {(int)response.StatusCode}: {SafeError(text)}");
        var result = JsonSerializer.Deserialize<ClickUpBridgeResponse>(text, JsonOptions) ?? throw new InvalidOperationException("ClickUp Control Center returned an empty response.");
        if (!string.Equals(result.Status, "completed", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(result.ListId))
        {
            var statusUrl = string.IsNullOrWhiteSpace(result.StatusUrl)
                ? endpoint + "/api/officepilot/projects/" + Uri.EscapeDataString(intake.Id.ToString("N"))
                : new Uri(new Uri(endpoint + "/"), result.StatusUrl).ToString();
            var deadline = DateTimeOffset.UtcNow.AddMinutes(12);
            while (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                using var statusResponse = await client.GetAsync(statusUrl, cancellationToken);
                var statusText = await statusResponse.Content.ReadAsStringAsync(cancellationToken);
                if (!statusResponse.IsSuccessStatusCode) throw new InvalidOperationException($"ClickUp project job returned HTTP {(int)statusResponse.StatusCode}: {SafeError(statusText)}");
                result = JsonSerializer.Deserialize<ClickUpBridgeResponse>(statusText, JsonOptions) ?? throw new InvalidOperationException("ClickUp project job returned an empty response.");
                text = statusText;
                if (string.Equals(result.Status, "failed", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"ClickUp project job failed: {SafeError(result.Error)}");
                if (string.Equals(result.Status, "completed", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(result.ListId)) break;
            }
            if (string.IsNullOrWhiteSpace(result.ListId)) throw new TimeoutException("ClickUp project creation did not finish within 12 minutes.");
        }
        var artifact = artifacts.WriteText(intake.Id, $"{intake.ProjectCode}_ClickUp_Result.json", text, "application/json");
        return new WorkExecutionResult(
            $"ClickUp project {result.ListName} created",
            result.Tool2Completed ? $"Schedule fitted into {intake.ContractDurationWorkingDays} working days" : "Project created; schedule adjustment returned a warning",
            [artifact],
            new Dictionary<string, string> { ["clickup.listId"] = result.ListId, ["clickup.url"] = result.ListUrl });
    }

    private async Task<WorkExecutionResult> InterpretCadAsync(ProjectIntake intake, OfficePilotConfiguration configuration, ConnectorConfiguration connector, CancellationToken cancellationToken)
    {
        var manualGptChatUrl = Setting(connector, "manualGptChatUrl").Trim();
        if (!string.IsNullOrWhiteSpace(manualGptChatUrl))
            return await SendManualGptCadHandoffAsync(intake, configuration, connector, manualGptChatUrl, cancellationToken);

        var brief = await intelligence.InterpretAsync(intake, cancellationToken);
        var artifact = artifacts.WriteText(intake.Id, $"{intake.ProjectCode}_Land_Boundary.json", JsonSerializer.Serialize(brief, JsonOptions), "application/json");
        var warning = brief.Confidence < .7m ? " · LOW CONFIDENCE, drawing still continues" : string.Empty;
        return Result("Land boundary interpreted", $"{brief.IntelligenceSource} · {brief.BoundaryPoints.Length} vertices · confidence {brief.Confidence:P0}{warning}", artifact);
    }

    private async Task<WorkExecutionResult> DrawCadAsync(ProjectIntake intake, OfficePilotConfiguration configuration, ConnectorConfiguration connector, CancellationToken cancellationToken)
    {
        var manualGptChatUrl = Setting(connector, "manualGptChatUrl").Trim();
        if (!string.IsNullOrWhiteSpace(manualGptChatUrl))
        {
            var manualDirectory = CadOutputDirectory(intake, configuration);
            var handoffTime = intake.Workflow.FirstOrDefault(item => item.Action == "cad.interpret")?.CompletedAt ?? DateTimeOffset.UtcNow;
            var deadline = DateTimeOffset.UtcNow.AddMinutes(60);
            FileInfo[] completedFiles = [];
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                completedFiles = Directory.EnumerateFiles(manualDirectory)
                    .Select(path => new FileInfo(path))
                    .Where(file => file.Exists && file.Length > 100 && file.LastWriteTimeUtc >= handoffTime.UtcDateTime.AddSeconds(-5))
                    .Where(file => file.Extension.Equals(".dwg", StringComparison.OrdinalIgnoreCase) ||
                                   file.Extension.Equals(".dxf", StringComparison.OrdinalIgnoreCase) ||
                                   file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (completedFiles.Any(file => file.Extension.Equals(".dwg", StringComparison.OrdinalIgnoreCase) || file.Extension.Equals(".dxf", StringComparison.OrdinalIgnoreCase)))
                    break;
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }
            if (!completedFiles.Any(file => file.Extension.Equals(".dwg", StringComparison.OrdinalIgnoreCase) || file.Extension.Equals(".dxf", StringComparison.OrdinalIgnoreCase)))
                throw new TimeoutException($"The prepared GPT chat did not save a DWG or DXF in '{manualDirectory}' within 60 minutes. The email was sent; save the result there and retry this action.");

            var manualCreated = completedFiles.Select(file => artifacts.Register(
                intake.Id,
                file.FullName,
                file.Name,
                file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? "application/pdf" :
                file.Extension.Equals(".dxf", StringComparison.OrdinalIgnoreCase) ? "application/dxf" : "application/acad")).ToArray();
            var cadResult = completedFiles.First(file => file.Extension.Equals(".dwg", StringComparison.OrdinalIgnoreCase) || file.Extension.Equals(".dxf", StringComparison.OrdinalIgnoreCase));
            return new WorkExecutionResult(
                "Prepared GPT CAD result received",
                $"Validated {manualCreated.Length} non-empty CAD output file(s) saved by the prepared chat in {manualDirectory}",
                manualCreated,
                new Dictionary<string, string> { ["autocad.dwgPath"] = cadResult.FullName, ["autocad.manualGptFolder"] = manualDirectory, ["autocad.manualGptChatUrl"] = manualGptChatUrl });
        }

        var brief = await LoadCadBriefAsync(intake, cancellationToken);
        if (brief.BoundaryPoints.Length < 3) throw new InvalidOperationException("The CAD boundary requires at least three vertices.");
        var directory = CadOutputDirectory(intake, configuration);
        var dxfPath = SafePath.CombineUnderRoot(directory, $"{intake.ProjectCode}_Land_Boundary.dxf");
        File.WriteAllText(dxfPath, DxfWriter.Create(intake, brief), Encoding.ASCII);
        var previewPath = SafePath.CombineUnderRoot(directory, $"{intake.ProjectCode}_Land_Boundary.pdf");
        var warning = brief.Confidence < .7m ? "WARNING: LOW GEOMETRY CONFIDENCE — output was created as requested." : "Geometry validation passed the demonstration threshold.";
        File.WriteAllBytes(previewPath, SimplePdf.Create($"LAND BOUNDARY · {intake.ProjectCode}", new[]
        {
            $"Project: {intake.ProjectName}",
            $"Client: {intake.ClientName}",
            $"Submitted land area: {intake.LandAreaSquareMeters:0.##} m2",
            $"Boundary vertices: {brief.BoundaryPoints.Length}",
            $"Intelligence: {brief.IntelligenceSource}",
            $"Confidence: {brief.Confidence:P0}",
            warning,
            "Architect review is required before permit or construction use."
        }));
        var created = new List<ArtifactInfo>
        {
            artifacts.Register(intake.Id, dxfPath, Path.GetFileName(dxfPath), "application/dxf"),
            artifacts.Register(intake.Id, previewPath, Path.GetFileName(previewPath), "application/pdf")
        };
        var detail = brief.Confidence < .7m ? "DXF and PDF created with a visible low-confidence warning" : "DXF and PDF created from the extracted boundary";
        var references = new Dictionary<string, string>();
        if (connector.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase))
        {
            var dwgPath = SafePath.CombineUnderRoot(directory, $"{intake.ProjectCode}_Land_Boundary.dwg");
            await SendAutoCadBatchAsync(intake, brief, dxfPath, dwgPath, previewPath, configuration, connector, cancellationToken);
            if (File.Exists(dwgPath)) created.Add(artifacts.Register(intake.Id, dwgPath, Path.GetFileName(dwgPath), "application/acad"));
            references["autocad.dwgPath"] = dwgPath;
            detail += "; local AutoCAD agent accepted the polyline and save-as operation";
        }
        return new WorkExecutionResult("Land boundary drawing created", detail, created, references);
    }

    private async Task<WorkExecutionResult> SendManualGptCadHandoffAsync(ProjectIntake intake, OfficePilotConfiguration configuration, ConnectorConfiguration autoCadConnector, string chatUrl, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(chatUrl, UriKind.Absolute, out var parsedChatUrl) || parsedChatUrl.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("Configure a valid Manual GPT chat link in the AutoCAD connector.");

        var attachment = intake.Attachments.FirstOrDefault(item =>
            File.Exists(item.StoredPath) &&
            (item.Name.Contains("Land Boundaries", StringComparison.OrdinalIgnoreCase) ||
             item.Name.Contains("Land Boundary", StringComparison.OrdinalIgnoreCase)));
        attachment ??= intake.Attachments.FirstOrDefault(item => File.Exists(item.StoredPath) && item.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase));
        if (attachment is null)
            throw new InvalidOperationException("Manual GPT CAD requires the original Land Boundaries attachment.");

        var autoCadEndpoint = Setting(autoCadConnector, "endpoint", "http://127.0.0.1:52124").TrimEnd('/');
        await EnsureAutoCadReadyAsync(autoCadEndpoint, autoCadConnector, cancellationToken);
        _ = await ResolveAutoCadSecretAsync(configuration, autoCadEndpoint, cancellationToken);

        var emailConnector = configuration.Connectors.GetValueOrDefault("email") ?? new ConnectorConfiguration();
        if (!emailConnector.Enabled || !emailConnector.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Live administrator email must be enabled for Manual GPT CAD. The handoff email was not sent.");
        var admin = Setting(emailConnector, "adminEmail");
        if (string.IsNullOrWhiteSpace(admin))
            throw new InvalidOperationException("Administrator email is not configured. The GPT handoff email was not sent.");

        var outputDirectory = CadOutputDirectory(intake, configuration);
        var subject = $"NoonArch Office Hub CAD action required · {Reference(intake)}";
        var body = $"A land-boundary drawing is ready for the prepared GPT chat.\n\nProject number: {Reference(intake)}\nProject: {intake.ProjectName}\nClient: {intake.ClientName}\nLocation: {intake.Location}\nProject folder: {ProjectRoot(intake, configuration)}\nCAD output folder: {outputDirectory}\n\nOpen the prepared chat:\n{chatUrl}\n\nIn the chat, enter only this instruction:\nProcess project {Reference(intake)}\n\nThe original Land Boundaries file is attached. The prepared chat handles the remaining CAD work and saves it in the project folder. AutoCAD and its local NoonArch agent were verified before this email was sent.";
        var eml = artifacts.WriteText(intake.Id, $"{Reference(intake)}_Manual_GPT_CAD_Request.eml", Eml(admin, subject, body), "message/rfc822");
        await SendSmtpAsync(emailConnector, admin, subject, body, attachment.StoredPath, cancellationToken);
        var receipt = artifacts.WriteText(intake.Id, $"{Reference(intake)}_Manual_GPT_CAD_Request.json", JsonSerializer.Serialize(new
        {
            projectCode = Reference(intake), chatUrl, adminEmail = admin, attachment = attachment.Name,
            projectFolder = ProjectRoot(intake, configuration), cadOutputFolder = outputDirectory,
            autoCadVerified = true, sentAt = DateTimeOffset.UtcNow
        }, JsonOptions), "application/json");
        return new WorkExecutionResult(
            "Manual GPT CAD request sent",
            $"AutoCAD ready; CAD request emailed to {admin} for project {Reference(intake)}",
            [eml, receipt],
            new Dictionary<string, string> { ["autocad.manualGptFolder"] = outputDirectory, ["autocad.manualGptChatUrl"] = chatUrl });
    }

    private async Task<WorkExecutionResult> SendContractAsync(ProjectIntake intake, OfficePilotConfiguration configuration, ConnectorConfiguration connector, CancellationToken cancellationToken)
    {
        var pdf = intake.Workflow.SelectMany(item => item.Artifacts)
            .FirstOrDefault(item => item.ContentType == "application/pdf" && item.Name.Contains("STAMPED", StringComparison.OrdinalIgnoreCase));
        if (pdf is null || artifacts.Get(pdf.Id) is not { } record || !File.Exists(record.Path))
            throw new InvalidOperationException("The stamped contract PDF is unavailable.");
        var subject = $"{intake.ProjectCode} · Service Agreement";
        var body = $"Hello {intake.ContactName},\n\nPlease find the company-stamped service agreement for {intake.ProjectName} attached.\n\nContract total: {Money(intake.Pricing.Total)} {intake.Pricing.Currency}\nProject reference: {intake.ProjectCode}\n\nThe document is awaiting your review/signature; NoonArch Office Hub does not claim that you have signed it.\n\nRegards,\n{configuration.OrganizationName}";
        var eml = artifacts.WriteText(intake.Id, $"{intake.ProjectCode}_Contract_Email.eml", Eml(intake.ContactEmail, subject, body), "message/rfc822");
        if (connector.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase))
            await SendSmtpAsync(connector, intake.ContactEmail, subject, body, record.Path, cancellationToken);
        var receipt = artifacts.WriteText(intake.Id, $"{intake.ProjectCode}_Contract_Email_Receipt.json", JsonSerializer.Serialize(new
        {
            to = intake.ContactEmail,
            subject,
            attachment = record.Name,
            mode = connector.Mode,
            submittedAt = DateTimeOffset.UtcNow,
            externalDispatch = connector.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase)
        }, JsonOptions), "application/json");
        return Result("Contract email completed", connector.Mode == "Live" ? "Namecheap SMTP accepted the message" : "Judge-safe email evidence created; no external email sent", eml, receipt);
    }

    private async Task<WorkExecutionResult> SendSummaryAsync(ProjectIntake intake, OfficePilotConfiguration configuration, ConnectorConfiguration connector, CancellationToken cancellationToken)
    {
        var admin = Setting(connector, "adminEmail", "admin@example.com");
        var warning = intake.Workflow.FirstOrDefault(item => item.Action == "cad.interpret")?.Detail?.Contains("LOW CONFIDENCE", StringComparison.OrdinalIgnoreCase) == true
            ? "CAD warning: low geometry confidence; output was still produced."
            : "CAD warning: none.";
        var subject = $"NoonArch Office Hub completed · {intake.ProjectCode}";
        var body = $"NoonArch Office Hub completed the automatic intake.\n\nProject: {intake.ProjectName}\nReference: {intake.ProjectCode}\nContract: {intake.ExternalReferences.GetValueOrDefault("contract.number", "Local demonstration contract")}\nClickUp: {intake.ExternalReferences.GetValueOrDefault("clickup.url", "Local demonstration evidence")}\nCAD: {intake.ExternalReferences.GetValueOrDefault("autocad.dwgPath", "DXF + PDF evidence")}\nTotal: {Money(intake.Pricing.Total)} {intake.Pricing.Currency}\n{warning}\n\nAll activity is available in the NoonArch Office Hub audit trail.";
        var eml = artifacts.WriteText(intake.Id, $"{intake.ProjectCode}_Administrator_Summary.eml", Eml(admin, subject, body), "message/rfc822");
        if (connector.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(admin))
            await SendSmtpAsync(connector, admin, subject, body, null, cancellationToken);
        return Result("Administrator summary completed", connector.Mode == "Live" ? $"Summary sent to {admin}" : "Judge-safe administrator summary created", eml);
    }

    private async Task<string> LoginContractsAsync(ConnectorConfiguration connector, CancellationToken cancellationToken)
    {
        var endpoint = Setting(connector, "endpoint", "http://127.0.0.1:5056/contracts").TrimEnd('/');
        var username = Setting(connector, "username");
        var password = configurationStore.GetConnectorSecret("contracts") ?? throw new InvalidOperationException("Contracts password is not configured.");
        if (string.IsNullOrWhiteSpace(username)) throw new InvalidOperationException("Contracts username is not configured.");
        using var response = await clients.CreateClient().PostAsJsonAsync(endpoint + "/api/auth/login", new { userName = username, password }, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Contracts login returned HTTP {(int)response.StatusCode}: {SafeError(text)}");
        using var document = JsonDocument.Parse(text);
        return document.RootElement.TryGetProperty("accessToken", out var token) && !string.IsNullOrWhiteSpace(token.GetString())
            ? token.GetString()!
            : throw new InvalidOperationException("Contracts login returned no access token.");
    }

    private async Task SendSmtpAsync(ConnectorConfiguration connector, string to, string subject, string body, string? attachmentPath, CancellationToken cancellationToken)
    {
        var host = Setting(connector, "host");
        var username = Setting(connector, "username");
        var from = Setting(connector, "from", username);
        var password = configurationStore.GetConnectorSecret("email") ?? throw new InvalidOperationException("Namecheap mailbox password is not configured.");
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(from))
            throw new InvalidOperationException("SMTP server, username, and From address are required.");
        var port = int.TryParse(Setting(connector, "port", "587"), out var parsedPort) ? parsedPort : 587;
        var helper = Path.Combine(AppContext.BaseDirectory, "tools", "smtp-sender.js");
        if (!File.Exists(helper)) throw new InvalidOperationException($"SMTP helper is missing: {helper}");
        var node = File.Exists(@"C:\Program Files\nodejs\node.exe") ? @"C:\Program Files\nodejs\node.exe" : "node";
        var start = new ProcessStartInfo(node, $"\"{helper}\"")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the SMTP helper.");
        var payload = JsonSerializer.Serialize(new { host, port, username, password, from, to, subject, body, attachmentPath });
        await process.StandardInput.WriteAsync(payload.AsMemory(), cancellationToken);
        process.StandardInput.Close();
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var output = await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0) throw new InvalidOperationException($"SMTP delivery failed: {SafeError(error)}");
        using var receipt = JsonDocument.Parse(output);
        if (!receipt.RootElement.TryGetProperty("accepted", out var accepted) || !accepted.GetBoolean())
            throw new InvalidOperationException("SMTP server did not accept the message.");
    }

    private async Task<CadBrief> LoadCadBriefAsync(ProjectIntake intake, CancellationToken cancellationToken)
    {
        var briefArtifact = intake.Workflow.FirstOrDefault(item => item.Action == "cad.interpret")?.Artifacts
            .FirstOrDefault(item => item.ContentType == "application/json");
        if (briefArtifact is not null && artifacts.Get(briefArtifact.Id) is { } record && File.Exists(record.Path))
        {
            try
            {
                var brief = JsonSerializer.Deserialize<CadBrief>(await File.ReadAllTextAsync(record.Path, cancellationToken), JsonOptions);
                if (brief is not null && brief.BoundaryPoints.Length >= 3) return brief;
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return await intelligence.InterpretAsync(intake, cancellationToken);
    }

    private async Task SendAutoCadBatchAsync(ProjectIntake intake, CadBrief brief, string dxfPath, string dwgPath, string pdfPath, OfficePilotConfiguration configuration, ConnectorConfiguration connector, CancellationToken cancellationToken)
    {
        var endpoint = Setting(connector, "endpoint", "http://127.0.0.1:52124").TrimEnd('/');
        await EnsureAutoCadReadyAsync(endpoint, connector, cancellationToken);
        var secret = await ResolveAutoCadSecretAsync(configuration, endpoint, cancellationToken);
        using (var openRequest = new HttpRequestMessage(HttpMethod.Post, endpoint + "/v1/execute"))
        {
            openRequest.Headers.Add("X-NoonArch-Key", secret);
            openRequest.Content = JsonContent.Create(new { operation = "document.open", args = new { path = dxfPath } });
            using var openResponse = await clients.CreateClient().SendAsync(openRequest, cancellationToken);
            var openText = await openResponse.Content.ReadAsStringAsync(cancellationToken);
            if (!openResponse.IsSuccessStatusCode) throw new InvalidOperationException($"AutoCAD could not open the generated DXF: HTTP {(int)openResponse.StatusCode}: {SafeError(openText)}");
        }
        var points = brief.BoundaryPoints.Select(point => Point((double)(point.X * 1000m), (double)(point.Y * 1000m))).ToArray();
        var maxX = points.Max(point => point.X);
        var maxY = points.Max(point => point.Y);
        var steps = new object[]
        {
            new { operation = "entity.create", args = new { entityType = "polyline", points, closed = true, layer = "OP_LAND_BOUNDARY", colorIndex = 2 } },
            new { operation = "entity.create", args = new { entityType = "text", position = Point(0, maxY + Math.Max(500, maxY * .04)), text = $"{intake.ProjectCode} LAND BOUNDARY · GEOMETRY CONFIDENCE {brief.Confidence:P0}", height = Math.Max(250, Math.Max(maxX, maxY) / 45), layer = "OP_NOTES", colorIndex = brief.Confidence < .7m ? 1 : 3 } },
            new { operation = "document.saveAs", args = new { path = dwgPath } },
            new { operation = "document.plotPdf", args = new { path = pdfPath } }
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint + "/v1/execute");
        request.Headers.Add("X-NoonArch-Key", secret);
        request.Content = JsonContent.Create(new { operation = "batch", steps });
        using var response = await clients.CreateClient().SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"AutoCAD agent returned HTTP {(int)response.StatusCode}: {SafeError(text)}");
    }

    private async Task<string> ResolveAutoCadSecretAsync(OfficePilotConfiguration configuration, string endpoint, CancellationToken cancellationToken)
    {
        var candidates = new List<string>();
        var installedConfig = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Autodesk", "ApplicationPlugins", "NoonArchAutoCADAgent.bundle", "Contents", "Windows", "NoonArchAutoCADAgent.json");
        AddAutoCadConfigKey(candidates, installedConfig);

        var savedSecret = configurationStore.GetConnectorSecret("autocad");
        if (!string.IsNullOrWhiteSpace(savedSecret)) candidates.Add(savedSecret);

        if (configuration.NamedPaths.GetValueOrDefault("AutoCadToolRoot") is { Length: > 0 } toolRoot)
            AddAutoCadConfigKey(candidates, Path.Combine(toolRoot, "bin", "Release", "net8.0-windows", "NoonArchAutoCADAgent.json"));

        foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint + "/v1/capabilities");
            request.Headers.Add("X-NoonArch-Key", candidate);
            using var response = await clients.CreateClient().SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode) return candidate;
        }
        throw new InvalidOperationException("AutoCAD agent authentication failed. The installed agent configuration and NoonArch Office Hub saved key do not match the running agent.");
    }

    private static void AddAutoCadConfigKey(List<string> candidates, string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.TryGetProperty("apiKey", out var key) && !string.IsNullOrWhiteSpace(key.GetString()))
                candidates.Add(key.GetString()!);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private async Task EnsureAutoCadReadyAsync(string endpoint, ConnectorConfiguration connector, CancellationToken cancellationToken)
    {
        if (await AutoCadHealthyAsync(endpoint, cancellationToken)) return;

        var executable = Setting(connector, "executablePath", @"C:\Program Files\Autodesk\AutoCAD 2025\acad.exe");
        if (!File.Exists(executable)) throw new InvalidOperationException($"AutoCAD executable was not found at '{executable}'.");
        if (Process.GetProcessesByName("acad").Length == 0)
        {
            _ = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = "/product ACAD /language \"en-US\"",
                WorkingDirectory = @"C:\Program Files\Autodesk\AutoCAD 2025\UserDataCache",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Normal
            }) ?? throw new InvalidOperationException("Windows did not start AutoCAD.");
        }

        var timeoutSeconds = int.TryParse(Setting(connector, "startupTimeoutSeconds", "120"), out var parsed)
            ? Math.Clamp(parsed, 30, 300)
            : 120;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            if (await AutoCadHealthyAsync(endpoint, cancellationToken)) return;
        }
        throw new InvalidOperationException($"AutoCAD started but the NoonArch agent did not become ready within {timeoutSeconds} seconds.");
    }

    private async Task<bool> AutoCadHealthyAsync(string endpoint, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint + "/health");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await clients.CreateClient().SendAsync(request, timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private static string CadOutputDirectory(ProjectIntake intake, OfficePilotConfiguration configuration)
    {
        var contractFolder = intake.ExternalReferences.GetValueOrDefault("contract.folderPath");
        if (string.IsNullOrWhiteSpace(contractFolder) && intake.ExternalReferences.GetValueOrDefault("contract.docxPath") is { Length: > 0 } docxPath)
            contractFolder = Path.GetDirectoryName(docxPath);
        if (!string.IsNullOrWhiteSpace(contractFolder))
        {
            Directory.CreateDirectory(contractFolder);
            return Path.GetFullPath(contractFolder);
        }
        return EnsureProjectFolder(intake, configuration, "03_Drawings");
    }

    private static Dictionary<string, string> ContractFields(ProjectIntake intake, OfficePilotConfiguration configuration) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Client Name"] = intake.ClientName,
        ["Contact Email"] = intake.ContactEmail,
        ["Contact Phone"] = intake.ContactPhone,
        ["Project Type"] = intake.ProjectType,
        ["Project Location"] = intake.Location,
        ["Services"] = string.Join(", ", intake.Services),
        ["Land Area"] = intake.LandAreaSquareMeters.ToString("0.##", CultureInfo.InvariantCulture),
        ["Basement Floors"] = intake.BasementFloors.ToString(CultureInfo.InvariantCulture),
        ["Ground Floors"] = intake.GroundFloors.ToString(CultureInfo.InvariantCulture),
        ["Non-Typical Floors"] = intake.NonTypicalFloors.ToString(CultureInfo.InvariantCulture),
        ["Typical Floors"] = intake.TypicalFloors.ToString(CultureInfo.InvariantCulture),
        ["Contract Duration"] = $"{intake.ContractDurationWorkingDays} working days",
        ["Price"] = $"{Money(intake.Pricing.Subtotal)} {intake.Pricing.Currency}",
        ["VAT Amount"] = $"{Money(intake.Pricing.VatAmount)} {intake.Pricing.Currency}",
        ["Contract Total"] = $"{Money(intake.Pricing.Total)} {intake.Pricing.Currency}"
    };

    private static IEnumerable<string> ContractLines(ProjectIntake intake, OfficePilotConfiguration configuration, string authorization)
    {
        yield return $"Consultant: {configuration.OrganizationName}";
        yield return $"Client: {intake.ClientName}";
        yield return $"Project: {intake.ProjectName} ({intake.ProjectCode})";
        yield return $"Location: {intake.Location}";
        yield return $"Land area: {intake.LandAreaSquareMeters:0.##} m2";
        yield return $"Floors: B{intake.BasementFloors} + G{intake.GroundFloors} + N{intake.NonTypicalFloors} + T{intake.TypicalFloors} = {intake.Pricing.TotalFloors}";
        yield return $"Basement: {Money(intake.Pricing.BasementPrice)} {intake.Pricing.Currency}";
        yield return $"Ground: {Money(intake.Pricing.GroundPrice)} {intake.Pricing.Currency}";
        yield return $"Non-typical: {Money(intake.Pricing.NonTypicalPrice)} {intake.Pricing.Currency}";
        yield return $"Typical: {Money(intake.Pricing.TypicalPrice)} {intake.Pricing.Currency}";
        yield return $"Subtotal: {Money(intake.Pricing.Subtotal)} {intake.Pricing.Currency}";
        yield return $"VAT ({intake.Pricing.VatPercent:0.##}%): {Money(intake.Pricing.VatAmount)} {intake.Pricing.Currency}";
        yield return $"TOTAL: {Money(intake.Pricing.Total)} {intake.Pricing.Currency}";
        yield return $"Duration: {intake.ContractDurationWorkingDays} working days";
        yield return $"Authorization: {authorization}";
    }

    private static string ProjectRoot(ProjectIntake intake, OfficePilotConfiguration configuration)
    {
        var root = configuration.NamedPaths.GetValueOrDefault("ProjectsRoot") ?? throw new InvalidOperationException("ProjectsRoot is not configured.");
        return SafePath.CombineUnderRoot(root, $"{Reference(intake)}_{Slug(intake.ProjectName)}");
    }

    private static string EnsureProjectFolder(ProjectIntake intake, OfficePilotConfiguration configuration, string child)
    {
        var projectRoot = ProjectRoot(intake, configuration);
        Directory.CreateDirectory(projectRoot);
        var directory = SafePath.CombineUnderRoot(projectRoot, child);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string Eml(string to, string subject, string body) => $"To: {to}\r\nSubject: {subject}\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n{body.Replace("\n", "\r\n", StringComparison.Ordinal)}";
    private static string Slug(string value) => string.Concat(value.Select(character => char.IsLetterOrDigit(character) ? character : '_')).Trim('_');
    private static string Setting(ConnectorConfiguration? connector, string key, string fallback = "") => connector?.Settings.GetValueOrDefault(key) ?? fallback;
    private static WorkExecutionResult Result(string summary, string detail, params ArtifactInfo[] created) => new(summary, detail, created);
    private static string Money(decimal value) => value.ToString("N2", CultureInfo.InvariantCulture);
    private static string Reference(ProjectIntake intake) => string.IsNullOrWhiteSpace(intake.ProjectCode) ? intake.IntakeNumber : intake.ProjectCode;
    private static string DemoContractNumber(ProjectIntake intake)
    {
        var sequenceText = intake.IntakeNumber.Split('-').LastOrDefault() ?? "1";
        _ = int.TryParse(sequenceText, out var sequence);
        var now = DateTimeOffset.Now;
        var quarter = ((now.Month - 1) / 3) + 1;
        return $"R-{now:yy}{quarter}{Math.Max(1, sequence) % 100:00}";
    }
    private static string SafeError(string text) => text.Length > 500 ? text[..500] : text;
    private static string RiyadhToday() => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Arab Standard Time")).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static CadAgentPoint Point(double x, double y) => new(Math.Round(x, 2), Math.Round(y, 2), 0);

    private sealed record CadAgentPoint(double X, double Y, double Z);

    private sealed class ContractCreateResponse
    {
        public int ContractId { get; set; }
        public string NumberFull { get; set; } = string.Empty;
        public string PdfPath { get; set; } = string.Empty;
        public string DocxPath { get; set; } = string.Empty;
    }

    private sealed class ContractStatusResponse
    {
        public string NumberFull { get; set; } = string.Empty;
        public string PdfStatus { get; set; } = string.Empty;
        public string? LastError { get; set; }
        public bool PdfExists { get; set; }
    }

    private sealed class ClickUpBridgeResponse
    {
        public string Status { get; set; } = string.Empty;
        public string StatusUrl { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
        public string ListId { get; set; } = string.Empty;
        public string ListName { get; set; } = string.Empty;
        public string ListUrl { get; set; } = string.Empty;
        public bool Tool2Completed { get; set; }
    }
}

public static class DxfWriter
{
    public static string Create(ProjectIntake intake, CadBrief brief)
    {
        var points = brief.BoundaryPoints.Select(point => new CadPoint(point.X * 1000m, point.Y * 1000m)).ToArray();
        var builder = new StringBuilder();
        builder.AppendLine("0").AppendLine("SECTION").AppendLine("2").AppendLine("HEADER").AppendLine("0").AppendLine("ENDSEC");
        builder.AppendLine("0").AppendLine("SECTION").AppendLine("2").AppendLine("ENTITIES");
        for (var index = 0; index < points.Length; index++)
        {
            var start = points[index];
            var end = points[(index + 1) % points.Length];
            Line(builder, (double)start.X, (double)start.Y, (double)end.X, (double)end.Y, "OP_LAND_BOUNDARY");
        }
        var maxY = points.Max(point => (double)point.Y);
        var maxX = points.Max(point => (double)point.X);
        Text(builder, 0, maxY + Math.Max(500, maxY * .04), Math.Max(250, Math.Max(maxX, maxY) / 45), $"{intake.ProjectCode} LAND BOUNDARY - GEOMETRY CONFIDENCE {brief.Confidence:P0}", "OP_NOTES");
        builder.AppendLine("0").AppendLine("ENDSEC").AppendLine("0").AppendLine("EOF");
        return builder.ToString();
    }

    private static void Line(StringBuilder builder, double x1, double y1, double x2, double y2, string layer) => builder.AppendLine("0").AppendLine("LINE").AppendLine("8").AppendLine(layer)
        .AppendLine("10").AppendLine(F(x1)).AppendLine("20").AppendLine(F(y1)).AppendLine("30").AppendLine("0")
        .AppendLine("11").AppendLine(F(x2)).AppendLine("21").AppendLine(F(y2)).AppendLine("31").AppendLine("0");

    private static void Text(StringBuilder builder, double x, double y, double height, string text, string layer) => builder.AppendLine("0").AppendLine("TEXT").AppendLine("8").AppendLine(layer)
        .AppendLine("10").AppendLine(F(x)).AppendLine("20").AppendLine(F(y)).AppendLine("30").AppendLine("0")
        .AppendLine("40").AppendLine(F(height)).AppendLine("1").AppendLine(text.Replace("\n", " ", StringComparison.Ordinal));

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
