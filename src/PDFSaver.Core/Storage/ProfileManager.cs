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

        if (NormalizePrinters(_settings, _profiles))
            dirty = true;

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
            string oldName = copy.PrinterName;
            string oldUuid = copy.PrinterUuid;
            mutator(copy);

            if (copy.Printers.Count > 0)
            {
                if (!string.Equals(copy.PrinterName, oldName, StringComparison.Ordinal)
                    && string.Equals(copy.Printers[0].Name, oldName, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(copy.PrinterName))
                {
                    copy.Printers[0].Name = copy.PrinterName.Trim();
                }

                if (!string.Equals(copy.PrinterUuid, oldUuid, StringComparison.Ordinal)
                    && string.Equals(copy.Printers[0].Uuid, oldUuid, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(copy.PrinterUuid))
                {
                    copy.Printers[0].Uuid = copy.PrinterUuid.Trim();
                }
            }

            NormalizePrinters(copy, _profiles);
            _settings = copy;
            _store.SaveSettings(_settings);
        }
        Changed?.Invoke();
    }

    public IReadOnlyList<VirtualPrinterConfig> GetPrinters()
    {
        lock (_sync)
            return _settings.Printers.Select(p => p.Clone()).ToList();
    }

    public VirtualPrinterConfig? GetPrinter(string id)
    {
        lock (_sync)
            return _settings.Printers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))?.Clone();
    }

    public VirtualPrinterConfig? FindPrinterByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var trimmed = name.Trim();
        lock (_sync)
            return _settings.Printers.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase))?.Clone();
    }

    public VirtualPrinterConfig UpsertPrinter(VirtualPrinterConfig printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        var trimmedName = (printer.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(trimmedName))
            throw new ArgumentException("印表機名稱不可為空白。", nameof(printer));
        if (trimmedName.Contains('\\') || trimmedName.Contains(','))
            throw new ArgumentException("印表機名稱不可包含反斜線 (\\) 或逗號 (,)。", nameof(printer));

        VirtualPrinterConfig saved;
        lock (_sync)
        {
            var clone = printer.Clone();
            clone.Name = trimmedName;
            if (string.IsNullOrWhiteSpace(clone.Id))
                clone.Id = Guid.NewGuid().ToString("D");

            int existingIdx = _settings.Printers.FindIndex(p => string.Equals(p.Id, clone.Id, StringComparison.OrdinalIgnoreCase));

            bool duplicateName = _settings.Printers.Any(p =>
                !string.Equals(p.Id, clone.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.Name, clone.Name, StringComparison.OrdinalIgnoreCase));
            if (duplicateName)
                throw new InvalidOperationException($"印表機名稱「{clone.Name}」已存在。");

            if (existingIdx >= 0)
            {
                var prev = _settings.Printers[existingIdx];
                if (string.IsNullOrWhiteSpace(clone.Uuid))
                    clone.Uuid = prev.Uuid;
                if (string.IsNullOrWhiteSpace(clone.EndpointPath))
                    clone.EndpointPath = prev.EndpointPath;
                _settings.Printers[existingIdx] = clone;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(clone.Uuid))
                    clone.Uuid = Guid.NewGuid().ToString("D");
                if (string.IsNullOrWhiteSpace(clone.EndpointPath))
                {
                    bool defaultUsed = _settings.Printers.Any(p =>
                        string.Equals(p.EndpointPath, VirtualPrinterConfig.DefaultEndpointPath, StringComparison.OrdinalIgnoreCase));
                    clone.EndpointPath = defaultUsed
                        ? VirtualPrinterConfig.CreateEndpointPathForId(clone.Id)
                        : VirtualPrinterConfig.DefaultEndpointPath;
                }
                _settings.Printers.Add(clone);
            }

            NormalizePrinters(_settings, _profiles);
            _store.SaveSettings(_settings);
            saved = _settings.Printers.First(p => string.Equals(p.Id, clone.Id, StringComparison.OrdinalIgnoreCase)).Clone();
        }
        Changed?.Invoke();
        return saved;
    }

    public void DeletePrinter(string printerId)
    {
        lock (_sync)
        {
            if (_settings.Printers.Count <= 1)
                throw new InvalidOperationException("至少須保留一台虛擬印表機，無法刪除最後一筆。");

            int idx = _settings.Printers.FindIndex(p => string.Equals(p.Id, printerId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return;

            _settings.Printers.RemoveAt(idx);
            NormalizePrinters(_settings, _profiles);
            _store.SaveSettings(_settings);
        }
        Changed?.Invoke();
    }

    public VirtualPrinterConfig ResolvePrinterByEndpoint(string? requestPath, string? printerUri)
    {
        lock (_sync)
        {
            string? normalizedReqPath = NormalizeIncomingPath(requestPath);
            if (!string.IsNullOrEmpty(normalizedReqPath))
            {
                var byReq = _settings.Printers.FirstOrDefault(p =>
                    string.Equals(p.EndpointPath, normalizedReqPath, StringComparison.OrdinalIgnoreCase));
                if (byReq != null)
                    return byReq.Clone();
            }

            if (!string.IsNullOrWhiteSpace(printerUri) && Uri.TryCreate(printerUri, UriKind.Absolute, out var parsedUri))
            {
                string? uriPath = NormalizeIncomingPath(parsedUri.AbsolutePath);
                if (!string.IsNullOrEmpty(uriPath))
                {
                    var byUri = _settings.Printers.FirstOrDefault(p =>
                        string.Equals(p.EndpointPath, uriPath, StringComparison.OrdinalIgnoreCase));
                    if (byUri != null)
                        return byUri.Clone();
                }
            }

            return _settings.Printers[0].Clone();
        }
    }

    public PrintProfile ResolveProfileSnapshotForPrinter(VirtualPrinterConfig? printer)
    {
        lock (_sync)
        {
            if (printer != null && !string.IsNullOrWhiteSpace(printer.ProfileId))
            {
                var bound = _profiles.FirstOrDefault(p => string.Equals(p.Id, printer.ProfileId, StringComparison.OrdinalIgnoreCase));
                if (bound != null)
                    return bound.Clone();
            }

            var active = _profiles.FirstOrDefault(p => p.Id == _settings.ActiveProfileId) ?? _profiles[0];
            return active.Clone();
        }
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

            bool settingsDirty = false;
            if (_settings.ActiveProfileId == profileId)
            {
                _settings.ActiveProfileId = _profiles[0].Id;
                settingsDirty = true;
            }
            foreach (var pr in _settings.Printers)
            {
                if (string.Equals(pr.ProfileId, profileId, StringComparison.OrdinalIgnoreCase))
                {
                    pr.ProfileId = null;
                    settingsDirty = true;
                }
            }
            if (settingsDirty)
                _store.SaveSettings(_settings);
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

            NormalizePrinters(nextSettings, _profiles);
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
            NormalizePrinters(_settings, _profiles);
            _store.SaveSettings(_settings);
        }
        Changed?.Invoke();
    }

    private static string? NormalizeIncomingPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var s = path.Trim();
        int qIdx = s.IndexOf('?');
        if (qIdx >= 0) s = s[..qIdx];
        s = s.TrimEnd('/');
        if (s.Length == 0) return null;
        return s.StartsWith('/') ? s : "/" + s;
    }

    private static bool NormalizePrinters(AppSettings settings, IReadOnlyList<PrintProfile> profiles)
    {
        bool dirty = false;
        settings.Printers ??= new List<VirtualPrinterConfig>();

        if (settings.Printers.Count == 0)
        {
            string defaultName = string.IsNullOrWhiteSpace(settings.PrinterName) ? "PrintDrop" : settings.PrinterName.Trim();
            string defaultUuid = string.IsNullOrWhiteSpace(settings.PrinterUuid) ? Guid.NewGuid().ToString("D") : settings.PrinterUuid.Trim();
            settings.Printers.Add(new VirtualPrinterConfig
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = defaultName,
                Uuid = defaultUuid,
                EndpointPath = VirtualPrinterConfig.DefaultEndpointPath,
                ProfileId = null,
            });
            dirty = true;
        }

        var validProfileIds = profiles.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedUuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pr in settings.Printers)
        {
            if (string.IsNullOrWhiteSpace(pr.Id) || !usedIds.Add(pr.Id))
            {
                pr.Id = Guid.NewGuid().ToString("D");
                usedIds.Add(pr.Id);
                dirty = true;
            }

            var trimmedName = (pr.Name ?? "").Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                trimmedName = "PrintDrop";
                dirty = true;
            }
            if (!string.Equals(pr.Name, trimmedName, StringComparison.Ordinal))
            {
                pr.Name = trimmedName;
                dirty = true;
            }

            if (string.IsNullOrWhiteSpace(pr.Uuid) || !usedUuids.Add(pr.Uuid))
            {
                pr.Uuid = Guid.NewGuid().ToString("D");
                usedUuids.Add(pr.Uuid);
                dirty = true;
            }

            var normalizedEp = VirtualPrinterConfig.NormalizeEndpointPath(pr.EndpointPath, pr.Id);
            if (!usedEndpoints.Add(normalizedEp))
            {
                do
                {
                    normalizedEp = VirtualPrinterConfig.CreateEndpointPathForId(Guid.NewGuid().ToString("N"));
                } while (!usedEndpoints.Add(normalizedEp));
            }
            if (!string.Equals(pr.EndpointPath, normalizedEp, StringComparison.Ordinal))
            {
                pr.EndpointPath = normalizedEp;
                dirty = true;
            }

            if (!string.IsNullOrWhiteSpace(pr.ProfileId))
            {
                if (!validProfileIds.Contains(pr.ProfileId))
                {
                    pr.ProfileId = null;
                    dirty = true;
                }
            }
            else if (pr.ProfileId != null)
            {
                pr.ProfileId = null;
                dirty = true;
            }
        }

        var primary = settings.Printers[0];
        if (!string.Equals(settings.PrinterName, primary.Name, StringComparison.Ordinal))
        {
            settings.PrinterName = primary.Name;
            dirty = true;
        }
        if (!string.Equals(settings.PrinterUuid, primary.Uuid, StringComparison.Ordinal))
        {
            settings.PrinterUuid = primary.Uuid;
            dirty = true;
        }

        return dirty;
    }
}
