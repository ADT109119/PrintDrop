namespace PDFSaver.Core.Storage;

/// <summary>
/// Resolves user configuration, system workspace, and protected install directories.
/// </summary>
public sealed class AppPaths
{
    public string ConfigRoot { get; }
    public string WorkRoot { get; }
    public string InstallRoot { get; }

    public string SettingsPath => Path.Combine(ConfigRoot, "settings.json");
    public string ProfilesDir => Path.Combine(ConfigRoot, "profiles");
    public string HistoryDbPath => Path.Combine(ConfigRoot, "history.db");

    public string JobsInDir => Path.Combine(WorkRoot, "jobs", "in");
    public string FailedDir => Path.Combine(WorkRoot, "failed");
    public string RejectedDir => Path.Combine(WorkRoot, "rejected");
    public string LogsDir => Path.Combine(WorkRoot, "logs");

    public string InstalledExePath => Path.Combine(InstallRoot, "PrintDrop.exe");

    public AppPaths(
        string? configRootOverride = null,
        string? workRootOverride = null,
        string? installRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(configRootOverride))
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            ConfigRoot = Path.Combine(appData, "PrintDrop");
            MigrateLegacyConfigIfNeeded(Path.Combine(appData, "PDFSaver"), ConfigRoot);
        }
        else
        {
            ConfigRoot = configRootOverride;
        }

        WorkRoot = string.IsNullOrWhiteSpace(workRootOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PrintDrop")
            : workRootOverride;

        InstallRoot = string.IsNullOrWhiteSpace(installRootOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PrintDrop")
            : installRootOverride;
    }

    private static void MigrateLegacyConfigIfNeeded(string legacyRoot, string newRoot)
    {
        if (Directory.Exists(newRoot) || !Directory.Exists(legacyRoot))
            return;

        try
        {
            CopyDirectoryRecursive(legacyRoot, newRoot);
        }
        catch
        {
            // Non-fatal: app will initialize fresh defaults if copy fails
        }
    }

    private static void CopyDirectoryRecursive(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        foreach (var file in Directory.GetFiles(srcDir))
            File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), overwrite: true);
        foreach (var sub in Directory.GetDirectories(srcDir))
            CopyDirectoryRecursive(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
    }

    public AppPaths WithWorkRoot(string? workRootOverride)
        => string.IsNullOrWhiteSpace(workRootOverride)
            ? this
            : new AppPaths(ConfigRoot, workRootOverride, InstallRoot);

    /// <summary>
    /// Creates all user config and workspace directories if missing.
    /// </summary>
    public void EnsureDirectories()
    {
        Directory.CreateDirectory(ConfigRoot);
        Directory.CreateDirectory(ProfilesDir);
        Directory.CreateDirectory(JobsInDir);
        Directory.CreateDirectory(FailedDir);
        Directory.CreateDirectory(RejectedDir);
        Directory.CreateDirectory(LogsDir);
    }
}
