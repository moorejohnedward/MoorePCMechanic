using System.Windows;
using System.Windows.Controls;
using MoorePCMechanic.Services;

namespace MoorePCMechanic;

/// <summary>Printers tab: "Fix printer" (fixes everything on its own) and Printer guard (the same fixes every 5 minutes).</summary>
public partial class MainWindow
{
    private bool _printBusy;
    private bool _printGuardLoading;

    /// <summary>Called from Window_Loaded: reads whether Printer guard is on, then looks at the printers.</summary>
    private async void InitPrinters()
    {
        _printGuardLoading = true;
        try { PrintGuardCheck.IsChecked = await Task.Run(PrinterService.GuardIsOn); } catch { }
        _printGuardLoading = false;
        ShowPrinterHistory();
        await PrinterScanAsync();
    }

    private void ShowPrinterHistory()
    {
        var last = PrinterService.LastHistory();
        PrintGuardLast.Text = last == null ? "No printer fixes yet." : "Last fix: " + last;
    }

    private void SetPrintBusy(bool busy, string? status = null)
    {
        _printBusy = busy;
        BtnPrintFix.IsEnabled = BtnPrintScan.IsEnabled = BtnFixPrinter.IsEnabled = !busy;
        PrintProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (status != null) PrintStatus.Text = status;
    }

    private async void BtnPrintScan_Click(object sender, RoutedEventArgs e) => await PrinterScanAsync();

    private async Task PrinterScanAsync()
    {
        if (_printBusy) return;
        SetPrintBusy(true, "Checking printers…");
        try
        {
            var scan = await Task.Run(PrinterService.Scan);
            PrintList.ItemsSource = scan.Printers;
            var real = scan.Printers.Where(p => p.IsReal).ToList();
            var bad = real.Where(p => p.Level == 1).ToList();
            var off = real.Where(p => p.Level == 2).ToList();
            string text;
            if (!scan.SpoolerRunning) text = "The Windows print service isn't running, so nothing can print. Click Fix printer.";
            else if (real.Count == 0) text = "No printers are set up on this PC.";
            else if (bad.Count > 0) text = $"{bad.Count} printer{(bad.Count == 1 ? " needs" : "s need")} fixing. Click Fix printer.";
            else if (off.Count > 0) text = $"{string.Join(", ", off.Select(p => p.Name))} isn't answering. Turn it on, then click Fix printer (or let Printer guard handle it).";
            else text = $"All {real.Count} printer{(real.Count == 1 ? " is" : "s are")} connected and ready.";
            SetPrintBusy(false, text);
        }
        catch (Exception ex)
        {
            SetPrintBusy(false, "Couldn't check the printers: " + ex.Message);
        }
    }

    /// <summary>Header button: jump to the Printers tab and fix.</summary>
    private async void BtnFixPrinter_Click(object sender, RoutedEventArgs e)
    {
        Tabs.SelectedItem = PrintTab;
        await PrinterFixAsync();
    }

    private async void BtnPrintFix_Click(object sender, RoutedEventArgs e) => await PrinterFixAsync();

    private async Task PrinterFixAsync()
    {
        if (_printBusy) return;
        if (!EnsureAdminFor("fix printers")) return;
        SetPrintBusy(true, "Fixing printers…");
        var progress = new Progress<string>(s => PrintStatus.Text = s);
        try
        {
            var done = await Task.Run(() => PrinterService.FixAll(progress, waitForPrinters: true));
            PrintLog.Text = $"{DateTime.Now:HHmm}\n" + string.Join("\n", done.Select(d => "• " + d));
            SetPrintBusy(false);
        }
        catch (Exception ex)
        {
            SetPrintBusy(false, "Fixing stopped: " + ex.Message);
            return;
        }
        ShowPrinterHistory();
        await PrinterScanAsync();
    }

    private async void PrintGuard_Changed(object sender, RoutedEventArgs e)
    {
        if (_printGuardLoading) return;
        bool on = PrintGuardCheck.IsChecked == true;
        if (!AppEnv.IsAdmin())
        {
            _printGuardLoading = true;
            PrintGuardCheck.IsChecked = !on; // put the box back until we're admin
            _printGuardLoading = false;
            EnsureAdminFor("turn Printer guard on or off");
            return;
        }
        try
        {
            PrintStatus.Text = await Task.Run(() => PrinterService.SetGuard(on));
        }
        catch (Exception ex)
        {
            _printGuardLoading = true;
            PrintGuardCheck.IsChecked = !on;
            _printGuardLoading = false;
            PrintStatus.Text = "Couldn't set up Printer guard: " + ex.Message;
        }
    }

    private void PrintQueue_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string name }) PrinterService.OpenQueue(name);
    }

    private void PrintSettings_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string name }) PrinterService.OpenSettings(name);
    }
}
