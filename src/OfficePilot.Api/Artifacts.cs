using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace OfficePilot;

public sealed class ArtifactStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _root;
    private readonly string _indexPath;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<Guid, ArtifactRecord> _records = new();

    public ArtifactStore(IWebHostEnvironment environment)
    {
        _root = Path.Combine(environment.ContentRootPath, "App_Data", "artifacts");
        _indexPath = Path.Combine(_root, "index.json");
        Directory.CreateDirectory(_root);
        if (!File.Exists(_indexPath)) return;
        try
        {
            var records = JsonSerializer.Deserialize<List<ArtifactRecord>>(File.ReadAllText(_indexPath), JsonOptions) ?? [];
            foreach (var record in records.Where(record => File.Exists(record.Path))) _records[record.Id] = record;
        }
        catch (JsonException) { }
    }

    public ArtifactInfo WriteText(Guid ownerId, string name, string content, string contentType) =>
        Write(ownerId, name, Encoding.UTF8.GetBytes(content), contentType);

    public ArtifactInfo Write(Guid ownerId, string name, byte[] content, string contentType)
    {
        var safeName = FileNames.Sanitize(name);
        var directory = Path.Combine(_root, ownerId.ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, safeName);
        File.WriteAllBytes(path, content);
        return Register(ownerId, path, safeName, contentType);
    }

    public ArtifactInfo Register(Guid ownerId, string path, string name, string contentType)
    {
        var existing = _records.Values.FirstOrDefault(record =>
            record.OwnerId == ownerId && record.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        var id = existing?.Id ?? Guid.NewGuid();
        var record = new ArtifactRecord(id, ownerId, path, FileNames.Sanitize(name), contentType);
        _records[id] = record;
        SaveIndex();
        return new ArtifactInfo(id, record.Name, contentType, new FileInfo(path).Length, $"/api/artifacts/{id}");
    }

    public ArtifactRecord? Get(Guid id) => _records.GetValueOrDefault(id);

    private void SaveIndex()
    {
        lock (_gate)
        {
            var temporary = _indexPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_records.Values.OrderBy(record => record.Name), JsonOptions));
            File.Move(temporary, _indexPath, overwrite: true);
        }
    }
}

public sealed class AttachmentStore
{
    private static readonly HashSet<string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf", "image/png", "image/jpeg", "application/dxf", "application/octet-stream"
    };
    private readonly string _root;

    public AttachmentStore(IWebHostEnvironment environment)
    {
        _root = Path.Combine(environment.ContentRootPath, "App_Data", "uploads");
        Directory.CreateDirectory(_root);
    }

    public async Task<IntakeAttachment> SaveAsync(Guid intakeId, IFormFile file, CancellationToken cancellationToken)
    {
        if (file.Length <= 0) throw new ArgumentException("The uploaded drawing is empty.");
        if (file.Length > 15 * 1024 * 1024) throw new ArgumentException("Drawing uploads are limited to 15 MB.");
        var contentType = string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType;
        if (!AllowedTypes.Contains(contentType)) throw new ArgumentException("Upload a PDF, PNG, JPEG, or DXF drawing.");
        var id = Guid.NewGuid();
        var directory = Path.Combine(_root, intakeId.ToString("N"));
        Directory.CreateDirectory(directory);
        var name = FileNames.Sanitize(Path.GetFileName(file.FileName));
        var path = Path.Combine(directory, $"{id:N}_{name}");
        await using var output = File.Create(path);
        await file.CopyToAsync(output, cancellationToken);
        return new IntakeAttachment(id, name, contentType, file.Length, path, $"/api/attachments/{intakeId}/{id}");
    }
}

public sealed record ArtifactRecord(Guid Id, Guid OwnerId, string Path, string Name, string ContentType);

public static class FileNames
{
    public static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var filtered = new string(value.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
        return string.IsNullOrWhiteSpace(filtered) ? "artifact.bin" : filtered;
    }
}

public static class SafePath
{
    public static string CombineUnderRoot(string root, params string[] segments)
    {
        var absoluteRoot = Path.GetFullPath(root);
        var candidate = Path.GetFullPath(Path.Combine([absoluteRoot, .. segments]));
        var relative = Path.GetRelativePath(absoluteRoot, candidate);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new InvalidOperationException("The requested path leaves the configured root.");
        return candidate;
    }
}

public static class SimplePdf
{
    public static byte[] Create(string title, IEnumerable<string> lines)
    {
        var contentLines = new List<string> { "BT", "/F1 18 Tf", "54 760 Td", $"({Escape(title)}) Tj", "/F1 10 Tf" };
        foreach (var line in lines.Take(29))
        {
            contentLines.Add("0 -22 Td");
            contentLines.Add($"({Escape(Plain(line))}) Tj");
        }
        contentLines.Add("ET");
        var stream = string.Join("\n", contentLines);
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {Encoding.ASCII.GetByteCount(stream)} >>\nstream\n{stream}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        };
        using var output = new MemoryStream();
        using var writer = new StreamWriter(output, Encoding.ASCII, leaveOpen: true) { NewLine = "\n" };
        writer.WriteLine("%PDF-1.4");
        writer.Flush();
        var offsets = new List<long> { 0 };
        for (var index = 0; index < objects.Length; index++)
        {
            offsets.Add(output.Position);
            writer.WriteLine($"{index + 1} 0 obj");
            writer.WriteLine(objects[index]);
            writer.WriteLine("endobj");
            writer.Flush();
        }
        var xref = output.Position;
        writer.WriteLine("xref");
        writer.WriteLine($"0 {objects.Length + 1}");
        writer.WriteLine("0000000000 65535 f ");
        foreach (var offset in offsets.Skip(1)) writer.WriteLine($"{offset:0000000000} 00000 n ");
        writer.WriteLine("trailer");
        writer.WriteLine($"<< /Size {objects.Length + 1} /Root 1 0 R >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xref);
        writer.WriteLine("%%EOF");
        writer.Flush();
        return output.ToArray();
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal);
    private static string Plain(string value) => new(value.Where(character => character is >= ' ' and <= '~').ToArray());
}
