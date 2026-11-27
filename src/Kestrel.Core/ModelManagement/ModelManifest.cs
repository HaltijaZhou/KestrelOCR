using System.Text.Json;

namespace Kestrel.Core.ModelManagement;

public sealed class ModelMirrorInfo
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsDefault { get; set; }

    public override string ToString() => DisplayName;
}

public sealed class ModelFileEntry
{
    public string Id { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public long ExpectedBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public Dictionary<string, string> MirrorUrls { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ModelManifest
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public string ManifestVersion { get; set; } = "1.0.0";
    public List<ModelMirrorInfo> Mirrors { get; set; } = [];
    public List<ModelFileEntry> Files { get; set; } = [];

    public static ModelManifest LoadFromFile(string path)
    {
        var json = File.ReadAllText(path);
        return Parse(json);
    }

    public static ModelManifest Parse(string json)
    {
        var manifest = JsonSerializer.Deserialize<ModelManifest>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid models manifest JSON.");
        return manifest;
    }

    public ModelFileEntry? FindByRole(string role) =>
        Files.FirstOrDefault(f => string.Equals(f.Role, role, StringComparison.OrdinalIgnoreCase));

    public string ResolveFilePath(string modelDir, string role)
    {
        var entry = FindByRole(role)
            ?? throw new KeyNotFoundException($"Model role '{role}' not found in manifest.");
        return Path.Combine(modelDir, entry.RelativePath);
    }

    public string GetUrl(ModelFileEntry entry, string mirrorId)
    {
        if (entry.MirrorUrls.TryGetValue(mirrorId, out var url) && !string.IsNullOrWhiteSpace(url))
        {
            return url;
        }

        if (entry.MirrorUrls.Count > 0)
        {
            return entry.MirrorUrls.Values.First();
        }

        throw new InvalidOperationException($"No download URL configured for model file '{entry.Id}'.");
    }
}
