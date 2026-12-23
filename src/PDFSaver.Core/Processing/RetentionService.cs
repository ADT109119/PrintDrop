using System.Runtime.InteropServices;
using PDFSaver.Core.Models;
using PDFSaver.Core.Storage;

namespace PDFSaver.Core.Processing;

public interface IFileDeleter
{
    bool Delete(string path, bool recycle);
}

/// <summary>
/// Deletes files either permanently or via Windows Recycle Bin (SHFileOperationW).
/// </summary>
public sealed class WindowsFileDeleter : IFileDeleter
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT FileOp);

    public bool Delete(string path, bool recycle)
    {
        if (!File.Exists(path))
            return true;

        if (!recycle)
        {
            File.Delete(path);
            return true;
        }

        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI
        };
        int rc = SHFileOperationW(ref op);
        return rc == 0 && !op.fAnyOperationsAborted;
    }
}

/// <summary>
/// Applies retention policies strictly to files recorded in HistoryStore (never touches external files).
/// </summary>
public sealed class RetentionService
{
    private readonly HistoryStore _history;
    private readonly IFileDeleter _deleter;

    public RetentionService(HistoryStore history, IFileDeleter? deleter = null)
    {
        _history = history;
        _deleter = deleter ?? new WindowsFileDeleter();
    }

    public int ApplyForProfile(PrintProfile profile, DateTimeOffset? nowOverride = null)
    {
        if (!profile.Retention.Enabled)
            return 0;

        var entries = _history.GetSavedEntriesByProfile(profile.Id);
        return PruneEntries(entries, profile.Retention, nowOverride ?? DateTimeOffset.UtcNow);
    }

    public int ApplyForAll(
        IEnumerable<PrintProfile> profiles,
        RetentionOptions fallbackRetention,
        DateTimeOffset? nowOverride = null)
    {
        var now = nowOverride ?? DateTimeOffset.UtcNow;
        var profileList = profiles.ToList();
        int purged = 0;

        foreach (var profile in profileList)
        {
            if (profile.Retention.Enabled)
                purged += PruneEntries(_history.GetSavedEntriesByProfile(profile.Id), profile.Retention, now);
        }

        if (fallbackRetention.Enabled)
        {
            var existingIds = profileList.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var orphans = _history.GetSavedEntriesForDeletedProfiles(existingIds);
            purged += PruneEntries(orphans, fallbackRetention, now);
        }

        return purged;
    }

    /// <summary>
    /// Cleans up failed/*.pdf exceeding maxAgeDays (>0) or maxFiles (>0).
    /// </summary>
    public int ApplyFailedGovernance(
        string failedDir,
        int retentionDays,
        int maxFiles,
        DateTimeOffset? nowOverride = null)
    {
        if (!Directory.Exists(failedDir))
            return 0;

        var now = nowOverride ?? DateTimeOffset.UtcNow;
        var files = new DirectoryInfo(failedDir)
            .GetFiles("*.pdf")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();

        int deleted = 0;
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            bool overCount = maxFiles > 0 && i >= maxFiles;
            bool overAge = retentionDays > 0 && (now.UtcDateTime - file.LastWriteTimeUtc) > TimeSpan.FromDays(retentionDays);
            if (!overCount && !overAge)
                continue;

            try
            {
                file.Delete();
                deleted++;
            }
            catch
            {
                // Ignore transient file lock; next sweep will retry
            }
        }
        return deleted;
    }

    private int PruneEntries(List<HistoryEntry> entriesNewestFirst, RetentionOptions policy, DateTimeOffset now)
    {
        bool useRecycle = !string.Equals(policy.Mode, "delete", StringComparison.OrdinalIgnoreCase);
        int purged = 0;

        for (int i = 0; i < entriesNewestFirst.Count; i++)
        {
            var entry = entriesNewestFirst[i];
            bool overCount = policy.MaxFiles > 0 && i >= policy.MaxFiles;
            bool overAge = policy.MaxAgeDays > 0 && (now - entry.CreatedUtc) > TimeSpan.FromDays(policy.MaxAgeDays);
            if (!overCount && !overAge)
                continue;

            try
            {
                if (!policy.KeepPhysicalFiles && !string.IsNullOrWhiteSpace(entry.OutputPath) && File.Exists(entry.OutputPath))
                    _deleter.Delete(entry.OutputPath, useRecycle);

                string reason = policy.KeepPhysicalFiles
                    ? "Purged from history (file kept)"
                    : "Purged by retention policy";
                _history.UpdateHistoryStatus(entry.Id, JobStatus.Purged, reason);
                purged++;
            }
            catch
            {
                // Leave row intact if deletion failed so retention can retry later
            }
        }

        return purged;
    }
}
