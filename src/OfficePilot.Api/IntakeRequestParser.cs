using System.Globalization;

namespace OfficePilot;

public static class IntakeRequestParser
{
    public static async Task<(IntakeCreateRequest Request, IFormFile? Drawing)> ReadAsync(HttpRequest http, CancellationToken cancellationToken)
    {
        if (!http.HasFormContentType)
        {
            var request = await http.ReadFromJsonAsync<IntakeCreateRequest>(cancellationToken)
                ?? throw new ArgumentException("Provide an intake request.");
            return (request, null);
        }

        var form = await http.ReadFormAsync(cancellationToken);
        var services = form["services"].SelectMany(value => (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
        return (new IntakeCreateRequest
        {
            Source = Value(form, "source", "Office Hub form"),
            ExternalId = Value(form, "externalId", string.Empty),
            ClientName = Value(form, "clientName"),
            ContactName = Value(form, "contactName"),
            ContactEmail = Value(form, "contactEmail"),
            ContactPhone = Value(form, "contactPhone"),
            ProjectName = Value(form, "projectName"),
            ProjectType = Value(form, "projectType"),
            Location = Value(form, "location"),
            Services = services,
            LandAreaSquareMeters = Decimal(form, "landAreaSquareMeters"),
            BasementFloors = Integer(form, "basementFloors", 0),
            GroundFloors = Integer(form, "groundFloors", 1),
            NonTypicalFloors = Integer(form, "nonTypicalFloors", 0),
            TypicalFloors = Integer(form, "typicalFloors", 0),
            ContractDurationWorkingDays = Integer(form, "contractDurationWorkingDays", 60),
            Notes = Value(form, "notes")
        }, form.Files.GetFile("drawing") ?? form.Files.FirstOrDefault());
    }

    private static string Value(IFormCollection form, string key, string fallback = "") => form[key].FirstOrDefault()?.Trim() ?? fallback;
    private static decimal Decimal(IFormCollection form, string key) => decimal.TryParse(Value(form, key), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : 0;
    private static int Integer(IFormCollection form, string key, int fallback) => int.TryParse(Value(form, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
