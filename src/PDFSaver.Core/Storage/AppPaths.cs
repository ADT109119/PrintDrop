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

    public string InstalledExePath => Path.Combine(InstallRoot, "PDFSaver.exe");

    public AppPaths(
        string? configRootOverride = null,
        string? workRootOverride = null,
        string? installRootOverride = null)
    {
        ConfigRoot = string.IsNullOrWhiteSpace(configRootOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PDFSaver")
            : configRootOverride;

        WorkRoot = string.IsNullOrWhiteSpace(workRootOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PDFSaver")
            : workRootOverride;

        InstallRoot = string.IsNullOrWhiteSpace(installRootOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PDFSaver")
            : installRootOverride;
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
