using System.Security.Cryptography;
using System.Text.Json;

namespace OfficePilot;

public sealed class AdminAuthStore
{
    private const int Iterations = 210_000;
    private readonly object _gate = new();
    private readonly string _path;
    private AdminCredential? _credential;

    public AdminAuthStore(IWebHostEnvironment environment)
    {
        _path = Path.Combine(environment.ContentRootPath, "App_Data", "admin-auth.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        _credential = Load();
    }

    public bool IsConfigured
    {
        get { lock (_gate) return _credential is not null; }
    }

    public string? Username
    {
        get { lock (_gate) return _credential?.Username; }
    }

    public void Setup(string username, string password)
    {
        Validate(username, password);
        lock (_gate)
        {
            if (_credential is not null) throw new InvalidOperationException("Administrator access is already configured.");
            var salt = RandomNumberGenerator.GetBytes(32);
            var hash = Hash(password, salt);
            _credential = new AdminCredential(username.Trim(), Convert.ToBase64String(salt), Convert.ToBase64String(hash), Iterations);
            Save(_credential);
        }
    }

    public bool Verify(string username, string password)
    {
        AdminCredential? credential;
        lock (_gate) credential = _credential;
        if (credential is null || string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password)) return false;
        if (!string.Equals(username.Trim(), credential.Username, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var salt = Convert.FromBase64String(credential.Salt);
            var expected = Convert.FromBase64String(credential.Hash);
            return CryptographicOperations.FixedTimeEquals(expected, Hash(password, salt, credential.Iterations));
        }
        catch (FormatException) { return false; }
    }

    private AdminCredential? Load()
    {
        if (!File.Exists(_path)) return null;
        try { return JsonSerializer.Deserialize<AdminCredential>(File.ReadAllText(_path)); }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void Save(AdminCredential credential)
    {
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(credential, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, _path, overwrite: true);
    }

    private static byte[] Hash(string password, byte[] salt, int iterations = Iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);

    private static void Validate(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || username.Trim().Length < 3)
            throw new ArgumentException("Administrator username must contain at least 3 characters.");
        if (string.IsNullOrEmpty(password) || password.Length < 10)
            throw new ArgumentException("Administrator password must contain at least 10 characters.");
    }

    private sealed record AdminCredential(string Username, string Salt, string Hash, int Iterations);
}
