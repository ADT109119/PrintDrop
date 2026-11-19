using PDFSaver.Core.Models;

namespace PDFSaver.Core.Storage;

/// <summary>
/// Thread-safe manager for GUID-keyed print profiles and application settings.
/// </summary>
public sealed class ProfileManager
{
    private readonly ConfigStore _store;
    private readonly object _sync = new();
    private AppSettings _settings;
    private readonly List<PrintProfile> _profiles;

    public event Action? Changed;

    public ProfileManager(ConfigStore store)
    {
        _store = store;
        _settings = _store.LoadSettings();
        _profiles = _store.LoadAllProfiles();

        bool dirty = false;
        if (string.IsNullOrWhiteSpace(_settings.PrinterUuid))
        {
            _settings.PrinterUuid = Guid.NewGuid().ToString("D");
            dirty = true;
        }

        if (_profiles.Count == 0)
        {
            var def = PrintProfile.CreateDefault();
            _profiles.Add(def);
            _store.SaveProfile(def);
            _settings.ActiveProfileId = def.Id;
            dirty = true;
        }
        else if (!_profiles.Any(p => p.Id == _settings.ActiveProfileId))
        {
            _settings.ActiveProfileId = _profiles[0].Id;
            dirty = true;
        }

        if (dirty)
            _store.SaveSettings(_settings);
    }

    public AppSettings GetSettings()
    {
        lock (_sync)
            return _settings.Clone();
    }

    public void UpdateSettings(Action<AppSettings> mutator)
    {
        lock (_sync)
        {
            var copy = _settings.Clone();
            mutator(copy);
            _settings = copy;
            _store.SaveSettings(_settings);
        }
        Changed?.Invoke();
    }

    public IReadOnlyList<PrintProfile> GetProfiles()
    {
        lock (_sync)
            return _profiles.Select(p => p.Clone()).ToList();
    }

    public PrintProfile? GetProfile(string id)
    {
        lock (_sync)
            return _profiles.FirstOrDefault(p => p.Id == id)?.Clone();
    }

    public PrintProfile GetActiveProfileSnapshot()
    {
        lock (_sync)
        {
            var active = _profiles.FirstOrDefault(p => p.Id == _settings.ActiveProfileId) ?? _profiles[0];
            return active.Clone();
        }
    }

    public void SetActiveProfile(string profileId)
    {
        lock (_sync)
        {
            if (!_profiles.Any(p => p.Id == profileId))
                throw new KeyNotFoundException($"Profile '{profileId}' not found.");
            _settings.ActiveProfileId = profileId;
            _store.SaveSettings(_settings);
        }
        Changed?.Invoke();
    }

    public void UpsertProfile(PrintProfile profile)
    {
        lock (_sync)
        {
            var clone = profile.Clone();
            if (string.IsNullOrWhiteSpace(clone.Id))
                clone.Id = Guid.NewGuid().ToString("D");

            int idx = _profiles.FindIndex(p => p.Id == clone.Id);
            if (idx >= 0)
                _profiles[idx] = clone;
            else
                _profiles.Add(clone);

            _store.SaveProfile(clone);
        }
        Changed?.Invoke();
    }

    public void DeleteProfile(string profileId)
    {
        lock (_sync)
        {
            if (_profiles.Count <= 1)
                throw new InvalidOperationException("Cannot delete the last remaining profile.");

            int idx = _profiles.FindIndex(p => p.Id == profileId);
            if (idx < 0) return;

            _profiles.RemoveAt(idx);
            _store.DeleteProfileFile(profileId);

            if (_settings.ActiveProfileId == profileId)
            {
                _settings.ActiveProfileId = _profiles[0].Id;
                _store.SaveSettings(_settings);
            }
        }
        Changed?.Invoke();
    }

    public IReadOnlySet<string> GetExistingProfileIds()
    {
        lock (_sync)
            return _profiles.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public void ExportBundle(string targetPath)
    {
        lock (_sync)
            _store.ExportBundle(targetPath, _settings, _profiles);
    }

    public void ImportBundle(string sourcePath)
    {
        var bundle = _store.ImportBundle(sourcePath);
        lock (_sync)
        {
            foreach (var old in _profiles.ToList())
                _store.DeleteProfileFile(old.Id);

            _profiles.Clear();
            foreach (var p in bundle.Profiles)
            {
                var clone = p.Clone();
                if (string.IsNullOrWhiteSpace(clone.Id))
                    clone.Id = Guid.NewGuid().ToString("D");
                _profiles.Add(clone);
                _store.SaveProfile(clone);
            }

            if (_profiles.Count == 0)
            {
                var def = PrintProfile.CreateDefault();
                _profiles.Add(def);
                _store.SaveProfile(def);
            }

            var nextSettings = bundle.Settings.Clone();
            if (string.IsNullOrWhiteSpace(nextSettings.PrinterUuid))
                nextSettings.PrinterUuid = _settings.PrinterUuid;
            if (!_profiles.Any(p => p.Id == nextSettings.ActiveProfileId))
                nextSettings.ActiveProfileId = _profiles[0].Id;

            _settings = nextSettings;
            _store.SaveSettings(_settings);
        }
        Changed?.Invoke();
    }

    public void ResetToDefaults()
    {
        lock (_sync)
        {
            foreach (var old in _profiles.ToList())
                _store.DeleteProfileFile(old.Id);
            _profiles.Clear();

            var def = PrintProfile.CreateDefault();
            _profiles.Add(def);
            _store.SaveProfile(def);

            var existingUuid = _settings.PrinterUuid;
            _settings = new AppSettings
            {
                ActiveProfileId = def.Id,
                PrinterUuid = string.IsNullOrWhiteSpace(existingUuid) ? Guid.NewGuid().ToString("D") : existingUuid
            };
            _store.SaveSettings(_settings);
        }
        Changed?.Invoke();
    }
}
