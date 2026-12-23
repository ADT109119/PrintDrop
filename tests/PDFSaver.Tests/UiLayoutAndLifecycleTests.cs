using System.Drawing;
using System.Windows.Forms;
using PDFSaver.Core.Models;
using PDFSaver.Core.SystemIntegration;
using PDFSaver.Services;
using PDFSaver.Tests.Helpers;
using PDFSaver.UI;
using Xunit;

namespace PDFSaver.Tests;

[Collection("WinFormsUi")]
public sealed class UiLayoutAndLifecycleTests
{
    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                Application.EnableVisualStyles();
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured != null)
            throw new AggregateException("STA UI test failed", captured);
    }

    private static IEnumerable<Control> EnumerateAllControls(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var child in EnumerateAllControls(c))
                yield return child;
        }
    }

    [Fact]
    public void SettingsFormButtonsAndCheckBoxesAreNeverClippedOnBothTabs()
    {
        using var scope = new TempTestScope();
        RunOnStaThread(() =>
        {
            var runtime = new AppRuntime(scope.Paths);
            try
            {
                using var form = new SettingsForm(runtime);
                form.Show();
                var tabControl = EnumerateAllControls(form).OfType<TabControl>().Single();

                foreach (TabPage tab in tabControl.TabPages)
                {
                    tabControl.SelectedTab = tab;
                    tab.PerformLayout();
                    Application.DoEvents();

                    foreach (var cb in EnumerateAllControls(tab).OfType<CheckBox>())
                    {
                        Assert.True(cb.AutoSize, $"CheckBox '{cb.Text}' must have AutoSize=true.");
                        var pref = cb.GetPreferredSize(Size.Empty);
                        Assert.True(cb.Width >= pref.Width,
                            $"CheckBox '{cb.Text}' clipped horizontally: Width={cb.Width}, Preferred={pref.Width}");
                        Assert.True(cb.Height >= pref.Height,
                            $"CheckBox '{cb.Text}' clipped vertically: Height={cb.Height}, Preferred={pref.Height}");
                    }

                    foreach (var btn in EnumerateAllControls(tab).OfType<Button>())
                    {
                        var pref = btn.GetPreferredSize(Size.Empty);
                        Assert.True(btn.Width >= pref.Width,
                            $"Button '{btn.Text}' clipped horizontally: Width={btn.Width}, Preferred={pref.Width}");
                        Assert.True(btn.Height >= pref.Height,
                            $"Button '{btn.Text}' clipped vertically: Height={btn.Height}, Preferred={pref.Height}");
                    }

                    foreach (var lbl in EnumerateAllControls(tab).OfType<Label>())
                    {
                        var constraint = lbl.MaximumSize.Width > 0 ? new Size(lbl.MaximumSize.Width, 0) : Size.Empty;
                        var pref = lbl.GetPreferredSize(constraint);
                        Assert.True(lbl.Height >= pref.Height,
                            $"Label '{lbl.Text}' clipped vertically: Height={lbl.Height}, Preferred={pref.Height}");
                    }

                    // Ensure scrollable right panels don't clip checkboxes or labels past their visible viewport width
                    foreach (var panel in EnumerateAllControls(tab).OfType<Panel>().Where(p => p.AutoScroll))
                    {
                        foreach (Control child in EnumerateAllControls(panel))
                        {
                            if (child is CheckBox or Label)
                            {
                                var rightInScroll = panel.PointToClient(child.Parent!.PointToScreen(new Point(child.Right, child.Top))).X;
                                Assert.True(rightInScroll <= panel.ClientSize.Width,
                                    $"Control '{child.Text}' clipped on right inside scrollable panel: Right={rightInScroll}, ClientWidth={panel.ClientSize.Width}");
                            }
                        }
                    }
                }

                // Verify Custom paper toggles Custom width/height and ResizeMode while Offset X/Y stay enabled
                tabControl.SelectedIndex = 0;
                Application.DoEvents();
                var paperCombo = EnumerateAllControls(tabControl.TabPages[0])
                    .OfType<ComboBox>()
                    .First(c => c.Items.Contains(PaperPresets.CustomName));
                var numControls = EnumerateAllControls(tabControl.TabPages[0]).OfType<NumericUpDown>().ToList();
                var customWidthBox = numControls.First(n => n.DecimalPlaces == 1 && n.Maximum == (decimal)PaperPresets.MaxDimensionMm);
                var offsetXBox = numControls.First(n => n.Minimum == -500m && n.Maximum == 500m);

                paperCombo.SelectedItem = "A4";
                Application.DoEvents();
                Assert.False(customWidthBox.Enabled);
                Assert.True(offsetXBox.Enabled);

                paperCombo.SelectedItem = PaperPresets.CustomName;
                Application.DoEvents();
                Assert.True(customWidthBox.Enabled);
                Assert.True(offsetXBox.Enabled);

                // Verify KeepPhysicalFiles checkbox defaults to unchecked and disables cleanup mode when checked
                var keepFilesCheckBox = EnumerateAllControls(tabControl.TabPages[0])
                    .OfType<CheckBox>()
                    .Single(c => c.Text.Contains("永不自動刪除實體檔案"));
                var retModeCombo = EnumerateAllControls(tabControl.TabPages[0])
                    .OfType<ComboBox>()
                    .Single(c => c.Items.Contains("recycle") && c.Items.Contains("delete"));
                Assert.False(keepFilesCheckBox.Checked);
                Assert.True(retModeCombo.Enabled);

                keepFilesCheckBox.Checked = true;
                Application.DoEvents();
                Assert.False(retModeCombo.Enabled);

                keepFilesCheckBox.Checked = false;
                Application.DoEvents();
                Assert.True(retModeCombo.Enabled);

                form.Close();
            }
            finally
            {
                runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void SettingsFormCanBeClosedAndReopenedFromBothTrayAndMainWindow()
    {
        using var scope = new TempTestScope();
        RunOnStaThread(() =>
        {
            var runtime = new AppRuntime(scope.Paths);
            using var guard = new SingleInstanceGuard();
            using var tray = new TrayApplicationContext(runtime, guard, startMinimized: true);
            try
            {
                // 1. Modeless from tray (MainWindow hidden): open -> close -> reopen
                tray.ShowSettingsForm();
                Application.DoEvents();
                var firstModeless = Application.OpenForms.OfType<SettingsForm>().Single();
                Assert.True(firstModeless.Visible);
                firstModeless.Close();
                Application.DoEvents();
                Assert.Empty(Application.OpenForms.OfType<SettingsForm>());

                tray.ShowSettingsForm();
                Application.DoEvents();
                var secondModeless = Application.OpenForms.OfType<SettingsForm>().Single();
                Assert.True(secondModeless.Visible);
                Assert.NotSame(firstModeless, secondModeless);
                secondModeless.Close();
                Application.DoEvents();

                // 2. Modal from MainWindow (ShowDialog path): open -> close -> reopen
                tray.ShowMainWindow();
                Application.DoEvents();

                for (int round = 0; round < 2; round++)
                {
                    bool sawOpen = false;
                    using var closeTimer = new System.Windows.Forms.Timer { Interval = 50 };
                    closeTimer.Tick += (_, _) =>
                    {
                        var open = Application.OpenForms.OfType<SettingsForm>().FirstOrDefault();
                        if (open != null)
                        {
                            sawOpen = open.Visible;
                            closeTimer.Stop();
                            open.Close();
                        }
                    };
                    closeTimer.Start();
                    tray.ShowSettingsForm();
                    Assert.True(sawOpen, $"Modal SettingsForm failed to open on round {round + 1}.");
                }
            }
            finally
            {
                runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void AboutTabDisplaysVersionPathsLicenseAndEmbeddedLogoWithoutOverlap()
    {
        using var scope = new TempTestScope();
        RunOnStaThread(() =>
        {
            var runtime = new AppRuntime(scope.Paths);
            try
            {
                using var form = new SettingsForm(runtime);
                form.Show();

                var tabControl = EnumerateAllControls(form).OfType<TabControl>().Single();
                Assert.Equal(4, tabControl.TabPages.Count);

                var aboutTab = tabControl.TabPages.Cast<TabPage>().Single(t => t.Text == "關於");
                tabControl.SelectedTab = aboutTab;
                aboutTab.PerformLayout();
                Application.DoEvents();

                var logo = EnumerateAllControls(aboutTab).OfType<PictureBox>().Single();
                Assert.NotNull(logo.Image);

                var allLabelTexts = string.Join("\n", EnumerateAllControls(aboutTab).OfType<Label>().Select(l => l.Text));
                Assert.Contains("PrintDrop", allLabelTexts);
                Assert.Contains("v1.2.0", allLabelTexts);
                Assert.Contains("Pure IPP 2.0", allLabelTexts);
                Assert.Contains("空白鍵", allLabelTexts);
                Assert.Contains("PdfPig", allLabelTexts);

                var textBoxes = EnumerateAllControls(aboutTab).OfType<TextBox>().Select(t => t.Text).ToList();
                Assert.Contains(textBoxes, t => t == scope.Paths.ConfigRoot);
                Assert.Contains(textBoxes, t => t == scope.Paths.LogsDir);
                Assert.Contains(textBoxes, t => t == scope.Paths.WorkRoot);
                Assert.Contains(textBoxes, t => t == scope.Paths.InstallRoot);
                Assert.Contains(textBoxes, t => t.Contains("MIT License") && t.Contains("Copyright (c) 2026 ADT109119"));

                foreach (var grp in EnumerateAllControls(aboutTab).OfType<GroupBox>())
                {
                    foreach (Control child in grp.Controls)
                    {
                        Assert.True(child.Top >= grp.DisplayRectangle.Top,
                            $"GroupBox '{grp.Text}' child overlaps caption: Top={child.Top}, DisplayTop={grp.DisplayRectangle.Top}");
                    }
                }

                form.Close();
            }
            finally
            {
                runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void ApplicationIconsAndEmbeddedAssetsUsePrintDropBrandingWithTransparentCorners()
    {
        var names = typeof(PDFSaver.UI.AppIcons).Assembly.GetManifestResourceNames();
        Assert.Contains("PrintDrop.app.ico", names);
        Assert.Contains("PrintDrop.icon.png", names);

        using var normal = PDFSaver.UI.AppIcons.CreateNormalIcon();
        using var warning = PDFSaver.UI.AppIcons.CreateWarningIcon();

        Assert.True(normal.Width >= 32 && normal.Height >= 32);
        Assert.True(warning.Width >= 32 && warning.Height >= 32);

        using var bmp = normal.ToBitmap();
        Assert.Equal(0, bmp.GetPixel(0, 0).A);
        var blueEdge = bmp.GetPixel(5, bmp.Height / 2);
        Assert.True(blueEdge.B > blueEdge.R + 40, $"Expected blue squircle edge pixel, got {blueEdge}");
    }

    [Fact]
    public void PrintersTabAndMainWindowDisplayMultiplePrintersWithoutOverlap()
    {
        using var scope = new TempTestScope();
        RunOnStaThread(() =>
        {
            var runtime = new AppRuntime(scope.Paths);
            try
            {
                var labelProfile = PrintProfile.CreateDefault(scope.OutputDir);
                labelProfile.Name = "標籤專用";
                runtime.ProfileManager.UpsertProfile(labelProfile);

                var secondPrinter = runtime.ProfileManager.UpsertPrinter(new VirtualPrinterConfig
                {
                    Name = "EPSON LQ-310",
                    ProfileId = labelProfile.Id,
                });

                using var settings = new SettingsForm(runtime);
                settings.Show();

                var tabControl = EnumerateAllControls(settings).OfType<TabControl>().Single();
                var printersTab = tabControl.TabPages.Cast<TabPage>().Single(t => t.Text == "印表機管理");
                tabControl.SelectedTab = printersTab;
                printersTab.PerformLayout();
                Application.DoEvents();

                var listBox = EnumerateAllControls(printersTab).OfType<ListBox>().Single();
                Assert.Equal(2, listBox.Items.Count);
                Assert.Contains("EPSON LQ-310", listBox.Items[1].ToString());

                listBox.SelectedIndex = 1;
                Application.DoEvents();

                var textBoxes = EnumerateAllControls(printersTab).OfType<TextBox>().ToList();
                Assert.Contains(textBoxes, tb => tb.Text == "EPSON LQ-310");
                Assert.Contains(textBoxes, tb => tb.Text.EndsWith(secondPrinter.EndpointPath, StringComparison.Ordinal));

                var profileCombo = EnumerateAllControls(printersTab).OfType<ComboBox>().Single();
                Assert.Equal("標籤專用", profileCombo.SelectedItem?.ToString());

                foreach (var grp in EnumerateAllControls(printersTab).OfType<GroupBox>())
                {
                    foreach (Control child in grp.Controls)
                    {
                        Assert.True(child.Top >= grp.DisplayRectangle.Top,
                            $"GroupBox '{grp.Text}' child overlaps caption: Top={child.Top}, DisplayTop={grp.DisplayRectangle.Top}");
                    }
                }
                settings.Close();

                // Verify MainWindow displays the Printer column
                using var main = new MainWindow(runtime, () => { });
                var lv = EnumerateAllControls(main).OfType<ListView>().Single();
                Assert.Contains(lv.Columns.Cast<ColumnHeader>(), c => c.Text == "印表機");
                main.PrepareForExit();
                main.Close();
            }
            finally
            {
                runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
