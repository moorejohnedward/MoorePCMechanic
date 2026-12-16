using System.IO;
using System.Windows;
using System.Windows.Threading;
using MoorePCMechanic.Services;

namespace MoorePCMechanic;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;

        // Scheduled automatic tune-up (Windows Task Scheduler runs "MoorePCMechanic.exe --tuneup"): no window.
        if (e.Args.Contains("--tuneup"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            Task.Run(TuneUpService.RunAutomatic).ContinueWith(_ => Dispatcher.Invoke(() => Shutdown()));
            return;
        }

        // Printer guard (Windows Task Scheduler runs "MoorePCMechanic.exe --fix-printers" every 5 minutes): no window.
        if (e.Args.Contains("--fix-printers"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            Task.Run(PrinterService.RunGuard).ContinueWith(_ => Dispatcher.Invoke(() => Shutdown()));
            return;
        }

        // Lights schedule (Windows Task Scheduler runs "MoorePCMechanic.exe --lights-auto"): no window.
        // Applies the look for the current time from Documents\Moore PC Mechanic\lights.json.
        if (e.Args.Contains("--lights-auto"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            Task.Run(LightingService.RunAuto).ContinueWith(_ => Dispatcher.Invoke(() => Shutdown()));
            return;
        }

        // Screensaver schedule (Windows Task Scheduler runs "MoorePCMechanic.exe --screensaver-auto"): no window.
        if (e.Args.Contains("--screensaver-auto"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            Task.Run(ScreensaverService.RunAuto).ContinueWith(_ => Dispatcher.Invoke(() => Shutdown()));
            return;
        }

        // Screensaver phone page ("MoorePCMechanic.exe --screensaver-remote"): no window, keeps running until it's
        // switched off on the Screensaver tab. Only reachable through Tailscale.
        if (e.Args.Contains("--screensaver-remote"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            Task.Run(ScreensaverService.RunRemoteAsync).ContinueWith(_ => Dispatcher.Invoke(() => Shutdown()));
            return;
        }

        // Security pause ran out (Windows Task Scheduler runs "MoorePCMechanic.exe --resume-security"): no main window.
        if (e.Args.Contains("--resume-security"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            bool resumed = false;
            try { resumed = SecurityService.ResumeIfDue(); } catch { }
            if (resumed)
            {
                var r = MessageBox.Show("Your security pause has ended: Memory integrity and the vulnerable driver blocklist are back on.\n\nRestart now to finish? (Save your work first.)",
                    "Moore PC Mechanic", MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (r == MessageBoxResult.Yes)
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown.exe", "/r /t 5") { CreateNoWindow = true, UseShellExecute = false }); } catch { }
            }
            Shutdown();
            return;
        }

        if (e.Args.Contains("--updated")) UpdateService.CloseOtherCopies(); // older copies still running would keep the old .exe locked
        UpdateService.CleanupAfterUpdate(); // remove the previous version left behind by an update
        Task.Run(ProtectedCopy.UpgradeScheduledTasks); // admin only: point admin tasks at the protected copy and keep it current
        base.OnStartup(e);
        var main = new MoorePCMechanic.MainWindow();
        MainWindow = main;
        main.Show();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            File.AppendAllText(Path.Combine(AppEnv.DataFolder, "error-log.txt"), $"{DateTime.Now}: {e.Exception}\r\n\r\n");
        }
        catch { }
        MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}\n\nDetails were saved to error-log.txt in Documents\\Moore PC Mechanic.",
            "Moore PC Mechanic", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
