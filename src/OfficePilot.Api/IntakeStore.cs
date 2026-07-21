using System.Text.Json;

namespace OfficePilot;

public sealed class IntakeStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;
    private StoreState _state;

    public IntakeStore(IWebHostEnvironment environment)
    {
        _path = Path.Combine(environment.ContentRootPath, "App_Data", "intakes.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        _state = Load();
    }

    public (ProjectIntake Intake, bool Duplicate) Add(ProjectIntake intake)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(intake.ExternalId))
            {
                var existing = _state.Intakes.FirstOrDefault(item =>
                    item.Source.Equals(intake.Source, StringComparison.OrdinalIgnoreCase) &&
                    item.ExternalId?.Equals(intake.ExternalId, StringComparison.OrdinalIgnoreCase) == true);
                if (existing is not null) return (Clone(existing), true);
            }

            intake.IntakeNumber = $"IN-{DateTimeOffset.UtcNow:yyMMdd}-{_state.NextSequence:000}";
            _state.NextSequence++;
            // A possible project has no project code yet. Contracts owns the
            // authoritative R-number and supplies it after contract creation.
            intake.ProjectCode = string.Empty;
            _state.Intakes.Add(intake);
            AddAuditUnsafe("NoonArch Office Hub", "intake.received", intake.Id, intake.IntakeNumber, $"Source={intake.Source}", "Received");
            Save();
            return (Clone(intake), false);
        }
    }

    public ProjectIntake? Get(Guid id)
    {
        lock (_gate)
        {
            var value = _state.Intakes.FirstOrDefault(item => item.Id == id);
            return value is null ? null : Clone(value);
        }
    }

    public ProjectIntake? FindExternal(string source, string externalId)
    {
        lock (_gate)
        {
            var value = _state.Intakes.FirstOrDefault(item =>
                item.Source.Equals(source, StringComparison.OrdinalIgnoreCase) &&
                item.ExternalId?.Equals(externalId, StringComparison.OrdinalIgnoreCase) == true);
            return value is null ? null : Clone(value);
        }
    }

    internal ProjectIntake? GetMutable(Guid id)
    {
        lock (_gate) return _state.Intakes.FirstOrDefault(item => item.Id == id);
    }

    public IReadOnlyList<ProjectIntake> List(string? status = null, int limit = 100)
    {
        lock (_gate)
        {
            var query = _state.Intakes.AsEnumerable();
            if (Enum.TryParse<IntakeStatus>(status, true, out var parsed)) query = query.Where(item => item.Status == parsed);
            return query.OrderByDescending(item => item.CreatedAt).Take(Math.Clamp(limit, 1, 250)).Select(Clone).ToArray();
        }
    }

    public bool Mutate(Guid id, Action<ProjectIntake> mutation)
    {
        lock (_gate)
        {
            var intake = _state.Intakes.FirstOrDefault(item => item.Id == id);
            if (intake is null) return false;
            mutation(intake);
            intake.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
            return true;
        }
    }

    public void AddAudit(string actor, string eventName, Guid? intakeId, string target, string detail, string outcome)
    {
        lock (_gate)
        {
            AddAuditUnsafe(actor, eventName, intakeId, target, detail, outcome);
            Save();
        }
    }

    public IReadOnlyList<AuditEvent> Audit(int limit = 100)
    {
        lock (_gate) return _state.Audit.OrderByDescending(item => item.Timestamp).Take(Math.Clamp(limit, 1, 500)).ToArray();
    }

    private StoreState Load()
    {
        if (!File.Exists(_path)) return new StoreState();
        try
        {
            return JsonSerializer.Deserialize<StoreState>(File.ReadAllText(_path), JsonOptions) ?? new StoreState();
        }
        catch (JsonException)
        {
            File.Copy(_path, _path + ".invalid", overwrite: true);
            return new StoreState();
        }
    }

    private void Save()
    {
        File.WriteAllText(_path, JsonSerializer.Serialize(_state, JsonOptions));
    }

    private void AddAuditUnsafe(string actor, string eventName, Guid? intakeId, string target, string detail, string outcome)
    {
        _state.Audit.Add(new AuditEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, actor, eventName, intakeId, target, detail, outcome));
        if (_state.Audit.Count > 1000) _state.Audit.RemoveRange(0, _state.Audit.Count - 1000);
    }

    private static ProjectIntake Clone(ProjectIntake value) =>
        JsonSerializer.Deserialize<ProjectIntake>(JsonSerializer.Serialize(value, JsonOptions), JsonOptions)!;

    private sealed class StoreState
    {
        public int NextSequence { get; set; } = 1;
        public int NextProjectSequence { get; set; } = 1;
        public List<ProjectIntake> Intakes { get; set; } = [];
        public List<AuditEvent> Audit { get; set; } = [];
    }
}
