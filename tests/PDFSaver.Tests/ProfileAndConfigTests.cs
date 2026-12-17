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
        Assert.Equal("PrintDrop", new AppSettings().PrinterName);
        Assert.EndsWith(Path.Combine("PrintDrop", "PrintDrop.exe"), new AppPaths().InstalledExePath);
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

    [Fact]
    public void CustomSizeAndLayoutRoundTripAndLegacyJsonDefaultsSafely()
    {
        using var scope = new TempTestScope();
        var custom = new PrintProfile
        {
            Id = Guid.NewGuid().ToString("D"),
            Name = "Label 100x150",
            IppDefaults = new IppDefaults
            {
                PaperPreset = PaperPresets.CustomName,
                CustomWidthMm = 100.5,
                CustomHeightMm = 150.2,
            },
            Layout = new PageLayoutOptions
            {
                ResizeMode = PageLayoutOptions.ResizeModeFit,
                OffsetXMm = -3.5,
                OffsetYMm = 7.5,
            },
            Output = new OutputOptions { Folder = scope.OutputDir },
        };
        scope.ProfileManager.UpsertProfile(custom);

        var reloaded = scope.ConfigStore.LoadAllProfiles().Single(p => p.Id == custom.Id);
        Assert.Equal(PaperPresets.CustomName, reloaded.IppDefaults.PaperPreset);
        Assert.Equal(100.5, reloaded.IppDefaults.CustomWidthMm);
        Assert.Equal(150.2, reloaded.IppDefaults.CustomHeightMm);
        Assert.Equal(PageLayoutOptions.ResizeModeFit, reloaded.Layout.ResizeMode);
        Assert.Equal(-3.5, reloaded.Layout.OffsetXMm);
        Assert.Equal(7.5, reloaded.Layout.OffsetYMm);

        // Legacy profile JSON without custom dimensions or layout object
        const string legacyJson = """
            {
              "id": "11111111-1111-1111-1111-111111111111",
              "name": "Legacy",
              "ippDefaults": { "paperPreset": "A4" }
            }
            """;
        var parsedLegacy = ConfigStore.DeserializeProfile(legacyJson);
        var cloned = parsedLegacy.Clone();
        Assert.Equal(210.0, cloned.IppDefaults.CustomWidthMm);
        Assert.Equal(297.0, cloned.IppDefaults.CustomHeightMm);
        Assert.Equal(PageLayoutOptions.ResizeModePreserve, cloned.Layout.ResizeMode);
        Assert.Equal(0.0, cloned.Layout.OffsetXMm);
        Assert.Equal(0.0, cloned.Layout.OffsetYMm);
    }

    [Fact]
    public void MultiPrinterCrudLegacyMigrationAndProfileBindingWork()
    {
        using var scope = new TempTestScope();

        // 1. Legacy settings.json without printers array migrates cleanly
        const string legacySettingsJson = """
            {
              "listenPort": 631,
              "printerName": "LegacyPrinter",
              "printerUuid": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"
            }
            """;
        File.WriteAllText(scope.Paths.SettingsPath, legacySettingsJson);

        var mgr = new ProfileManager(scope.ConfigStore);
        var migrated = mgr.GetPrinters();
        Assert.Single(migrated);
        Assert.Equal("LegacyPrinter", migrated[0].Name);
        Assert.Equal("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", migrated[0].Uuid);
        Assert.Equal(VirtualPrinterConfig.DefaultEndpointPath, migrated[0].EndpointPath);
        Assert.Null(migrated[0].ProfileId);

        // Cannot delete last remaining printer
        Assert.Throws<InvalidOperationException>(() => mgr.DeletePrinter(migrated[0].Id));

        // 2. Add a second printer bound to a dedicated profile
        var invoiceProfile = new PrintProfile
        {
            Id = Guid.NewGuid().ToString("D"),
            Name = "Invoice Profile",
            IppDefaults = new IppDefaults { PaperPreset = "Letter" },
            Output = new OutputOptions { Folder = scope.OutputDir },
        };
        mgr.UpsertProfile(invoiceProfile);

        var second = mgr.UpsertPrinter(new VirtualPrinterConfig
        {
            Name = "EPSON LQ-310",
            ProfileId = invoiceProfile.Id,
        });
        Assert.Equal("EPSON LQ-310", second.Name);
        Assert.NotEqual(migrated[0].Uuid, second.Uuid);
        Assert.NotEqual(migrated[0].EndpointPath, second.EndpointPath);
        Assert.StartsWith("/printers/", second.EndpointPath);
        Assert.Equal(invoiceProfile.Id, second.ProfileId);

        // Reject duplicate name (case-insensitive) and invalid characters
        Assert.Throws<InvalidOperationException>(() => mgr.UpsertPrinter(new VirtualPrinterConfig { Name = "epson lq-310" }));
        Assert.Throws<ArgumentException>(() => mgr.UpsertPrinter(new VirtualPrinterConfig { Name = "Bad\\Name" }));
        Assert.Throws<ArgumentException>(() => mgr.UpsertPrinter(new VirtualPrinterConfig { Name = "Bad,Name" }));

        // Endpoint resolution & profile snapshot resolution
        var resolvedSecond = mgr.ResolvePrinterByEndpoint(second.EndpointPath, null);
        Assert.Equal(second.Id, resolvedSecond.Id);
        Assert.Equal(invoiceProfile.Id, mgr.ResolveProfileSnapshotForPrinter(resolvedSecond).Id);

        // Unknown endpoint falls back to primary printer
        var fallback = mgr.ResolvePrinterByEndpoint("/printers/UnknownLegacy", null);
        Assert.Equal(migrated[0].Id, fallback.Id);

        // Export / import bundle preserves multiple printers & profile bindings
        var bundlePath = Path.Combine(scope.RootDir, "multi-printers.json");
        mgr.ExportBundle(bundlePath);
        using var target = new TempTestScope();
        target.ProfileManager.ImportBundle(bundlePath);
        var importedPrinters = target.ProfileManager.GetPrinters();
        Assert.Equal(2, importedPrinters.Count);
        var importedSecond = importedPrinters.Single(p => p.Name == "EPSON LQ-310");
        Assert.Equal(invoiceProfile.Id, importedSecond.ProfileId);
        Assert.Equal(second.EndpointPath, importedSecond.EndpointPath);

        // Deleting bound profile clears ProfileId gracefully back to active profile
        mgr.DeleteProfile(invoiceProfile.Id);
        var afterProfileDelete = mgr.GetPrinter(second.Id)!;
        Assert.Null(afterProfileDelete.ProfileId);
        Assert.Equal(mgr.GetSettings().ActiveProfileId, mgr.ResolveProfileSnapshotForPrinter(afterProfileDelete).Id);

        // Deleting a non-last printer succeeds
        mgr.DeletePrinter(second.Id);
        Assert.Single(mgr.GetPrinters());
    }

    [Fact]
    public void WmiReturnValueValidationToleratesNullOutParamsAndRejectsNonZero()
    {
        Assert.Null(PDFSaver.Core.SystemIntegration.PrinterService.TryGetPropertyValue(null, "ReturnValue"));
        PDFSaver.Core.SystemIntegration.PrinterService.ValidateWmiReturnValue(null, "MSFT_Printer.AddByAdaptivePort");
        PDFSaver.Core.SystemIntegration.PrinterService.ValidateWmiReturnValue(0u, "MSFT_Printer.AddByAdaptivePort");
        Assert.Throws<InvalidOperationException>(() =>
            PDFSaver.Core.SystemIntegration.PrinterService.ValidateWmiReturnValue(5u, "MSFT_Printer.AddByAdaptivePort"));
    }
}
