namespace OfficePilot;

public sealed class CadIntelligenceService(
    ConfigurationStore configuration,
    ILogger<CadIntelligenceService> logger)
{
    public Task<CadBrief> InterpretAsync(ProjectIntake intake, CancellationToken cancellationToken)
    {
        var settings = configuration.Snapshot();
        var liveCad = settings.Connectors.GetValueOrDefault("autocad") is { Enabled: true, Mode: var mode } &&
            mode.Equals("Live", StringComparison.OrdinalIgnoreCase);
        var attachment = intake.Attachments.FirstOrDefault(item => File.Exists(item.StoredPath) &&
            (item.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ||
             item.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)));

        var localReason = "No Land Boundaries PDF was attached.";
        if (attachment is not null && attachment.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            if (VectorPdfBoundaryExtractor.TryExtract(attachment.StoredPath, intake.LandAreaSquareMeters, out var localBrief, out localReason))
                return Task.FromResult(localBrief);
            logger.LogInformation("Local vector-PDF extraction did not produce a validated boundary: {Reason}", localReason);
        }

        if (attachment is null)
            throw new InvalidOperationException("CAD requires the original Land Boundaries PDF attachment.");
        if (!attachment.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Local CAD requires a vector Land Boundaries PDF; image attachments are not used to guess survey geometry.");
        throw new InvalidOperationException($"{localReason} No boundary was invented from the intake land-area value; configure the prepared GPT handoff for this document.");
    }

}
