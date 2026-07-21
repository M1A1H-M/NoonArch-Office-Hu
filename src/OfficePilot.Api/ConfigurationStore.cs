using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;

namespace OfficePilot;

public sealed class ConfigurationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;
    private readonly IDataProtector _protector;
    private OfficePilotConfiguration _configuration;

    public ConfigurationStore(IConfiguration source, IWebHostEnvironment environment, IDataProtectionProvider protection)
    {
        _path = Path.Combine(environment.ContentRootPath, "App_Data", "configuration.json");
        _protector = protection.CreateProtector("OfficePilot.Configuration.Secrets.v3");
        _configuration = Load(source, environment.ContentRootPath);
    }

    public OfficePilotConfiguration Snapshot()
    {
        lock (_gate) return Clone(_configuration);
    }

    public PublicSettings PublicSnapshot()
    {
        lock (_gate) return PublicSnapshotUnsafe();
    }

    public PublicSettings Update(SettingsUpdateRequest request)
    {
        var allowedModels = new[] { "gpt-5.6-sol", "gpt-5.6-terra", "gpt-5.6-luna" };
        var allowedEffort = new[] { "none", "low", "medium", "high", "xhigh", "max" };
        var model = request.Model ?? string.Empty;
        var reasoningEffort = request.ReasoningEffort ?? string.Empty;
        if (!allowedModels.Contains(model, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Select a supported GPT-5.6 model.");
        if (!allowedEffort.Contains(reasoningEffort, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Select a supported reasoning effort.");

        lock (_gate)
        {
            _configuration.OrganizationName = string.IsNullOrWhiteSpace(request.OrganizationName)
                ? "NoonArch"
                : request.OrganizationName.Trim();
            _configuration.DemoMode = request.DemoMode;
            _configuration.PlannerMode = string.Equals(request.PlannerMode, "OpenAI", StringComparison.OrdinalIgnoreCase) ? "OpenAI" : "Demo";
            _configuration.Model = model;
            _configuration.ReasoningEffort = reasoningEffort;
            _configuration.NamedPaths = (request.NamedPaths ?? new Dictionary<string, string>())
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value.Trim(), StringComparer.OrdinalIgnoreCase);
            _configuration.Pricing = NormalizePricing(request.Pricing ?? new PricingConfiguration());
            if (!string.IsNullOrWhiteSpace(request.OpenAiApiKey))
                _configuration.OpenAiSecretCipher = _protector.Protect(request.OpenAiApiKey.Trim());
            Save();
            return PublicSnapshotUnsafe();
        }
    }

    public IReadOnlyList<ActionPolicy> UpdatePolicies(PolicyUpdateRequest request)
    {
        if (request.Policies is null) throw new ArgumentException("Provide at least one workflow policy.");
        lock (_gate)
        {
            var known = WorkflowCatalog.Definitions.Select(definition => definition.Action).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in request.Policies)
            {
                if (!known.Contains(pair.Key)) throw new ArgumentException($"Unknown workflow action '{pair.Key}'.");
                _configuration.ActionPolicies[pair.Key] = pair.Value;
            }
            Save();
            return WorkflowCatalog.Policies(_configuration);
        }
    }

    public ConnectorConfiguration UpdateConnector(string id, ConnectorUpdateRequest request)
    {
        lock (_gate)
        {
            if (!_configuration.Connectors.TryGetValue(id, out var connector))
            {
                connector = new ConnectorConfiguration();
                _configuration.Connectors[id] = connector;
            }
            connector.Enabled = request.Enabled;
            connector.Mode = string.Equals(request.Mode, "Live", StringComparison.OrdinalIgnoreCase) ? "Live" : "Demo";
            connector.Settings = request.Settings ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(request.Secret)) connector.SecretCipher = _protector.Protect(request.Secret.Trim());
            Save();
            return Clone(connector);
        }
    }

    public string? GetOpenAiKey()
    {
        var environmentKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (!string.IsNullOrWhiteSpace(environmentKey)) return environmentKey;
        lock (_gate) return Unprotect(_configuration.OpenAiSecretCipher);
    }

    public string? GetConnectorSecret(string id)
    {
        lock (_gate)
        {
            return _configuration.Connectors.TryGetValue(id, out var connector)
                ? Unprotect(connector.SecretCipher)
                : null;
        }
    }

    private OfficePilotConfiguration Load(IConfiguration source, string contentRoot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        OfficePilotConfiguration result;
        if (File.Exists(_path))
        {
            try
            {
                result = JsonSerializer.Deserialize<OfficePilotConfiguration>(File.ReadAllText(_path), JsonOptions)
                    ?? FromAppSettings(source);
                ApplyDefaults(result, contentRoot);
                return result;
            }
            catch (JsonException)
            {
                File.Copy(_path, _path + ".invalid", overwrite: true);
            }
        }

        result = FromAppSettings(source);
        ApplyDefaults(result, contentRoot);
        _configuration = result;
        Save();
        return result;
    }

    private static OfficePilotConfiguration FromAppSettings(IConfiguration source)
    {
        var section = source.GetSection("OfficePilot");
        var result = new OfficePilotConfiguration
        {
            OrganizationName = section["organizationName"] ?? "Noon Architectural Engineering",
            DemoMode = section.GetValue("demoMode", true),
            PlannerMode = section["plannerMode"] ?? "Demo",
            Model = section["model"] ?? "gpt-5.6-sol",
            ReasoningEffort = section["reasoningEffort"] ?? "medium"
        };
        foreach (var child in section.GetSection("namedPaths").GetChildren())
            if (child.Value is { Length: > 0 } value) result.NamedPaths[child.Key] = value;
        source.GetSection("OfficePilot:pricing").Bind(result.Pricing);
        return result;
    }

    private static void ApplyDefaults(OfficePilotConfiguration configuration, string contentRoot)
    {
        var defaultPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ProjectsRoot"] = "App_Data/workspace/Projects",
            ["TemplatesRoot"] = "sample-data/templates",
            ["ExportsRoot"] = "App_Data/workspace/Exports",
            ["ContractsToolRoot"] = @"D:\Folder accessed by AI\GPT\Contracts",
            ["ContractTemplate"] = "sample-data/templates/R_OfficePilot_V4.docx",
            ["ClickUpToolRoot"] = @"D:\Folder accessed by AI\GPT\ClickUp\New App",
            ["AutoCadToolRoot"] = @"D:\Folder accessed by AI\GPT\Autocad\NoonArchAutoCADAgent"
        };
        foreach (var pair in defaultPaths)
            if (!configuration.NamedPaths.ContainsKey(pair.Key)) configuration.NamedPaths[pair.Key] = pair.Value;
        foreach (var key in configuration.NamedPaths.Keys.ToArray())
            if (!Path.IsPathRooted(configuration.NamedPaths[key]))
                configuration.NamedPaths[key] = Path.GetFullPath(Path.Combine(contentRoot, configuration.NamedPaths[key]));
        foreach (var definition in WorkflowCatalog.Definitions)
            if (!configuration.ActionPolicies.ContainsKey(definition.Action))
                configuration.ActionPolicies[definition.Action] = definition.DefaultMode;
        foreach (var connector in ConnectorCatalog.Descriptors)
            if (!configuration.Connectors.ContainsKey(connector.Id))
                configuration.Connectors[connector.Id] = new ConnectorConfiguration
                {
                    Enabled = connector.Id is not ("odoo" or "whatsapp"),
                    Mode = "Demo"
                };
        ApplyConnectorSetting(configuration, "contracts", "endpoint", "http://127.0.0.1:5056/contracts");
        ApplyConnectorSetting(configuration, "contracts", "stampLabel", "COMPANY STAMP");
        ApplyConnectorSetting(configuration, "files", "pathName", "ProjectsRoot");
        ApplyConnectorSetting(configuration, "clickup", "endpoint", "http://127.0.0.1:4177");
        ApplyConnectorSetting(configuration, "clickup", "profileName", "R Projects");
        ApplyConnectorSetting(configuration, "autocad", "endpoint", "http://127.0.0.1:52124");
        ApplyConnectorSetting(configuration, "email", "port", "587");
        configuration.Pricing = NormalizePricing(configuration.Pricing);
    }

    private static void ApplyConnectorSetting(OfficePilotConfiguration configuration, string connectorId, string key, string value)
    {
        var connector = configuration.Connectors[connectorId];
        if (!connector.Settings.ContainsKey(key)) connector.Settings[key] = value;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_configuration, JsonOptions));
        File.Move(temporary, _path, overwrite: true);
    }

    private PublicSettings PublicSnapshotUnsafe() => new(
        _configuration.OrganizationName,
        _configuration.DemoMode,
        _configuration.PlannerMode,
        _configuration.Model,
        _configuration.ReasoningEffort,
        Clone(_configuration.NamedPaths),
        HasOpenAiKey(_configuration),
        WorkflowCatalog.Policies(_configuration),
        Clone(_configuration.Pricing));

    private static PricingConfiguration NormalizePricing(PricingConfiguration value) => new()
    {
        Currency = string.IsNullOrWhiteSpace(value.Currency) ? "SAR" : value.Currency.Trim().ToUpperInvariant(),
        BasementRatePerSquareMeter = Math.Max(0, value.BasementRatePerSquareMeter),
        GroundRatePerSquareMeter = Math.Max(0, value.GroundRatePerSquareMeter),
        NonTypicalRatePerSquareMeter = Math.Max(0, value.NonTypicalRatePerSquareMeter),
        TypicalRatePerSquareMeter = Math.Max(0, value.TypicalRatePerSquareMeter),
        VatPercent = Math.Clamp(value.VatPercent, 0, 100)
    };

    private bool HasOpenAiKey(OfficePilotConfiguration value) =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENAI_API_KEY")) ||
        !string.IsNullOrWhiteSpace(value.OpenAiSecretCipher);

    private string? Unprotect(string? cipher)
    {
        if (string.IsNullOrWhiteSpace(cipher)) return null;
        try { return _protector.Unprotect(cipher); }
        catch { return null; }
    }

    private static OfficePilotConfiguration Clone(OfficePilotConfiguration value) =>
        JsonSerializer.Deserialize<OfficePilotConfiguration>(JsonSerializer.Serialize(value, JsonOptions), JsonOptions)!;

    private static ConnectorConfiguration Clone(ConnectorConfiguration value) =>
        JsonSerializer.Deserialize<ConnectorConfiguration>(JsonSerializer.Serialize(value, JsonOptions), JsonOptions)!;

    private static Dictionary<string, string> Clone(Dictionary<string, string> value) => new(value, StringComparer.OrdinalIgnoreCase);
    private static PricingConfiguration Clone(PricingConfiguration value) => JsonSerializer.Deserialize<PricingConfiguration>(JsonSerializer.Serialize(value, JsonOptions), JsonOptions)!;
}
