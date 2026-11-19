using PDFSaver.Core.Models;
using PDFSaver.Core.Storage;
using PDFSaver.Tests.Helpers;
using Xunit;

namespace PDFSaver.Tests;

public sealed class ProfileAndConfigTests
{
    [Fact]
    public void InitializesDefaultProfileWithStableGuid()
    {
        using var scope = new TempTestScope();
        var profiles = scope.ProfileManager.GetProfiles();

        Assert.Single(profiles);
        Assert.True(Guid.TryParse(profiles[0].Id, out _));
        Assert.Equal(profiles[0].Id, scope.ProfileManager.GetSettings().ActiveProfileId);
    }

    [Fact]
    public void SnapshotIsIsolatedFromSubsequentProfileEdits()
    {
        using var scope = new TempTestScope();
        var snapshot = scope.ProfileManager.GetActiveProfileSnapshot();
        var originalFolder = snapshot.Output.Folder;

        var edited = scope.ProfileManager.GetActiveProfileSnapshot();
        edited.Name = "Renamed";
        edited.Output.Folder = @"D:\Changed";
        scope.ProfileManager.UpsertProfile(edited);

        Assert.Equal("A4 標準彩色", snapshot.Name);
        Assert.Equal(originalFolder, snapshot.Output.Folder);
    }

    [Fact]
    public void CannotDeleteLastProfileAndDeletingActiveSwitchesToRemaining()
    {
        using var scope = new TempTestScope();
        var first = scope.ProfileManager.GetActiveProfileSnapshot();
        Assert.Throws<InvalidOperationException>(() => scope.ProfileManager.DeleteProfile(first.Id));

        var second = new PrintProfile { Id = Guid.NewGuid().ToString("D"), Name = "Second" };
        second.Output.Folder = scope.OutputDir;
        scope.ProfileManager.UpsertProfile(second);
        scope.ProfileManager.SetActiveProfile(second.Id);

        scope.ProfileManager.DeleteProfile(second.Id);

        Assert.Single(scope.ProfileManager.GetProfiles());
        Assert.Equal(first.Id, scope.ProfileManager.GetSettings().ActiveProfileId);
    }

    [Fact]
    public void ExportAndImportBundleRoundTripsSettingsAndProfiles()
    {
        using var scope = new TempTestScope();
        var extra = new PrintProfile
        {
            Id = Guid.NewGuid().ToString("D"),
            Name = "Letter Gray",
            IppDefaults = new IppDefaults { PaperPreset = "Letter", ColorMode = "gray", Dpi = 600 },
            Output = new OutputOptions { Folder = scope.OutputDir },
        };
        scope.ProfileManager.UpsertProfile(extra);
        scope.ProfileManager.UpdateSettings(s => s.ListenPort = 1631);

        var bundlePath = Path.Combine(scope.RootDir, "export.json");
        scope.ProfileManager.ExportBundle(bundlePath);

        using var target = new TempTestScope();
        target.ProfileManager.ImportBundle(bundlePath);

        Assert.Equal(1631, target.ProfileManager.GetSettings().ListenPort);
        var imported = target.ProfileManager.GetProfile(extra.Id);
        Assert.NotNull(imported);
        Assert.Equal("Letter", imported.IppDefaults.PaperPreset);
        Assert.Equal("gray", imported.IppDefaults.ColorMode);
        Assert.Equal(600, imported.IppDefaults.Dpi);
    }
}
