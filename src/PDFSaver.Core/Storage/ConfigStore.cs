using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PDFSaver.Core.Models;

namespace PDFSaver.Core.Storage;

/// <summary>
/// Crash-safe JSON persistence for AppSettings, PrintProfiles, and settings export bundles.
/// </summary>
public sealed class ConfigStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly AppPaths _paths;

    public ConfigStore(AppPaths paths)
    {
        _paths = paths;
    }

    public AppSettings LoadSettings()
    {
        if (!File.Exists(_paths.SettingsPath))
            return new AppSettings();

        var json = File.ReadAllText(_paths.SettingsPath, Encoding.UTF8);
        return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
    }

    public void SaveSettings(AppSettings settings)
    {
        Directory.CreateDirectory(_paths.ConfigRoot);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        WriteAtomicText(_paths.SettingsPath, json);
    }

    public List<PrintProfile> LoadAllProfiles()
    {
        Directory.CreateDirectory(_paths.ProfilesDir);
        var profiles = new List<PrintProfile>();
        foreach (var file in Directory.GetFiles(_paths.ProfilesDir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var json = File.ReadAllText(file, Encoding.UTF8);
            var profile = JsonSerializer.Deserialize<PrintProfile>(json, JsonOptions);
            if (profile != null && !string.IsNullOrWhiteSpace(profile.Id))
                profiles.Add(profile);
        }
        return profiles;
    }

    public void SaveProfile(PrintProfile profile)
    {
        Directory.CreateDirectory(_paths.ProfilesDir);
        var path = GetProfilePath(profile.Id);
        var json = JsonSerializer.Serialize(profile, JsonOptions);
        WriteAtomicText(path, json);
    }

    public void DeleteProfileFile(string profileId)
    {
        var path = GetProfilePath(profileId);
        if (File.Exists(path))
            File.Delete(path);
    }

    public void ExportBundle(string targetPath, AppSettings settings, IEnumerable<PrintProfile> profiles)
    {
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var bundle = new SettingsBundle
        {
            SchemaVersion = 4,
            ExportedUtc = DateTimeOffset.UtcNow,
            Settings = settings.Clone(),
            Profiles = profiles.Select(p => p.Clone()).ToList(),
        };
        var json = JsonSerializer.Serialize(bundle, JsonOptions);
        WriteAtomicText(targetPath, json);
    }

    public SettingsBundle ImportBundle(string sourcePath)
    {
        var json = File.ReadAllText(sourcePath, Encoding.UTF8);
        return JsonSerializer.Deserialize<SettingsBundle>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid settings bundle JSON.");
    }

    public static string SerializeProfile(PrintProfile profile)
        => JsonSerializer.Serialize(profile, JsonOptions);

    public static PrintProfile DeserializeProfile(string json)
        => JsonSerializer.Deserialize<PrintProfile>(json, JsonOptions)
           ?? throw new InvalidDataException("Invalid profile snapshot JSON.");

    private string GetProfilePath(string profileId)
        => Path.Combine(_paths.ProfilesDir, $"{profileId}.json");

    private static void WriteAtomicText(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { }
            }
        }
    }
}
