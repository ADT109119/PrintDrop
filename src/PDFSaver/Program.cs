using System.Windows.Forms;
using PDFSaver.Core.SystemIntegration;
using PDFSaver.Services;
using PDFSaver.UI;

namespace PDFSaver;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (InstallerCli.HasInstallVerb(args))
            return InstallerCli.RunAsync(args).GetAwaiter().GetResult();

        using var guard = new SingleInstanceGuard();
        if (!guard.IsPrimaryInstance)
        {
            guard.SignalExistingInstance();
            return 0;
        }

        ApplicationConfiguration.Initialize();
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        var runtime = new AppRuntime();
        try
        {
            runtime.StartAsync().GetAwaiter().GetResult();
            guard.StartActivationServer();

            bool startMinimized = args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
            using var context = new TrayApplicationContext(runtime, guard, startMinimized);
            Application.Run(context);
            return 0;
        }
        finally
        {
            runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
