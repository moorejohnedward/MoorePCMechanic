using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MoorePCMechanic.Services;

namespace MoorePCMechanic;

/// <summary>Screensaver tab: daily on and off times, on/off now, staying reachable for remote desktop, and the phone page.</summary>
public partial class MainWindow
{
    private bool _saverLoading = true;
    private bool _saverBusy;
    private DispatcherTimer? _saverTimer;

    /// <summary>Called from Window_Loaded.</summary>
    private async void InitScreensaver()
    {
        _saverLoading = true;
        var times = Enumerable.Range(0, 48).Select(i => LightingService.Hhmm(i * 30)).ToList();
        SaverOnTime.ItemsSource = times;
        SaverOffTime.ItemsSource = times;
        SaverIdle.ItemsSource = new[] { "1", "2", "3", "5", "10", "15", "20", "30", "60" };
        try
        {
            var c = ScreensaverService.LoadConfig();
            var (installed, status, taskOn) = await Task.Run(() =>
                (ScreensaverService.Installed(), ScreensaverService.Status(), ScreensaverService.ScheduleTaskExists()));

            SaverOnTime.Text = LightingService.Hhmm(c.OnMinute);
            SaverOffTime.Text = LightingService.Hhmm(c.OffMinute);
            SaverIdle.Text = c.IdleMinutes.ToString();
            SaverPick.ItemsSource = installed.Select(s => new ComboBoxItem { Content = s.Name, Tag = s.Path }).ToList();
            var wanted = Path.GetFileName(c.Saver.Length > 0 ? c.Saver : status.Saver ?? "");
            int at = installed.FindIndex(s => Path.GetFileName(s.Path).Equals(wanted, StringComparison.OrdinalIgnoreCase));
            SaverPick.SelectedIndex = installed.Count == 0 ? -1 : Math.Max(0, at);
            SaverAutoCheck.IsChecked = c.Enabled && taskOn;
            // First time here: keep awake starts ticked, since sleep is what cuts off remote desktop. Nothing changes until Save.
            SaverAwakeCheck.IsChecked = c.KeepAwake || !c.SavedOnce;
            SaverPasswordCheck.IsChecked = status.PasswordOnResume;
            SaverRemoteCheck.IsChecked = c.RemoteOn;
            SaverSaveInfo.Text = c.Enabled && !taskOn ? "The schedule's Windows task is missing. Tick the box and save to put it back." : "";
            if (c.RemoteOn) await Task.Run(ScreensaverService.StartRemote); // also brings it back right after an update
        }
        catch (Exception ex) { SaySaver("Couldn't read the screensaver setup: " + ex.Message); }
        _saverLoading = false;
        await RefreshSaverAsync();

        // Keep "showing now / waiting / off" fresh while the tab is open (the phone can change it too).
        _saverTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _saverTimer.Tick += async (_, _) => { if (SaverTab.IsSelected && !_saverBusy && WindowState != WindowState.Minimized) await RefreshSaverAsync(); };
        _saverTimer.Start();
    }

    private void SaySaver(string text)
    {
        SaverStatus.Text = text;
        SaverStatus.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RefreshSaverAsync()
    {
        try
        {
            var (s, sleep, address, running, log) = await Task.Run(() =>
                (ScreensaverService.Status(), ScreensaverService.SleepTimes(), ScreensaverService.TailscaleAddress(), ScreensaverService.IsRemoteRunning(), ScreensaverService.RecentHistory()));

            SaverNow.Text = s.Running ? "Showing now"
                          : s.Enabled ? $"On: {ScreensaverService.SaverName(s.Saver)} starts after {ScreensaverService.Minutes(s.IdleMinutes)} without use"
                          : "Off: it won't start on its own";
            SaverNow.Foreground = (System.Windows.Media.Brush)FindResource(s.Enabled || s.Running ? "GoodBrush" : "TextBrush");

            SaverAwakeInfo.Text = sleep.Sleep switch
            {
                null => "Couldn't read this PC's sleep time.",
                0 when sleep.Hibernate is 0 or null => "Right now: this PC never goes to sleep on its own.",
                0 => $"Right now: this PC hibernates after {ScreensaverService.Minutes((int)(sleep.Hibernate!.Value / 60))}, which cuts off remote desktop.",
                _ => $"Right now: this PC goes to sleep after {ScreensaverService.Minutes((int)(sleep.Sleep.Value / 60))}, which cuts off remote desktop.",
            };

            bool on = ScreensaverService.LoadConfig().RemoteOn;
            BtnSaverLink.IsEnabled = BtnSaverCopy.IsEnabled = on && address != null;
            BtnSaverNewKey.IsEnabled = on;
            if (!on || address == null) HideSaverLink();
            SaverRemoteInfo.Text =
                !on ? "A private page with an on button and an off button, for your phone or home PC. It only works through your Tailscale. Tick the box to turn it on (Windows asks for admin once, for the firewall)."
                : address == null ? "On, but Tailscale isn't connected on this PC, so your phone can't reach it yet."
                : running ? "Ready. It starts by itself when you sign in to Windows; after a restart, sign in once first."
                : "Starting. This can take up to 5 minutes.";
            SaverLog.Text = log.Count == 0 ? "Nothing yet." : string.Join("\n", log);
        }
        catch (Exception ex) { SaySaver("Couldn't read the screensaver's state: " + ex.Message); }
    }

    /// <summary>Runs one change off the window's thread, shows its message and refreshes the tab. False if it failed.</summary>
    private async Task<bool> SaverDoAsync(Func<string> act, string adminReason)
    {
        if (_saverBusy) return false;
        _saverBusy = true;
        BtnSaverOn.IsEnabled = BtnSaverOff.IsEnabled = BtnSaverSave.IsEnabled = SaverRemoteCheck.IsEnabled = false;
        bool ok = false, needAdmin = false;
        try { SaySaver(await Task.Run(act)); ok = true; }
        catch (UnauthorizedAccessException ex) { needAdmin = !AppEnv.IsAdmin(); SaySaver("Windows said no: " + ex.Message); }
        catch (Exception ex) { SaySaver("That didn't work: " + ex.Message); }
        finally
        {
            _saverBusy = false;
            BtnSaverOn.IsEnabled = BtnSaverOff.IsEnabled = BtnSaverSave.IsEnabled = SaverRemoteCheck.IsEnabled = true;
        }
        await RefreshSaverAsync();
        if (needAdmin) EnsureAdminFor(adminReason);
        return ok;
    }

    private async void BtnSaverOn_Click(object sender, RoutedEventArgs e)
    {
        SaySaver("Starting in 2 seconds. Let go of the mouse…");
        await Task.Delay(2000); // the mouse move after the click would end it again
        await SaverDoAsync(() => ScreensaverService.TurnOn("You"), "change the screensaver");
    }

    private async void BtnSaverOff_Click(object sender, RoutedEventArgs e) =>
        await SaverDoAsync(() => ScreensaverService.TurnOff("You"), "change the screensaver");

    // ---------- Times and settings ----------

    private void SaverSetting_Changed(object sender, RoutedEventArgs e) => MarkSaverDirty();
    private void SaverPick_Changed(object sender, SelectionChangedEventArgs e) => MarkSaverDirty();

    private void MarkSaverDirty()
    {
        if (!_saverLoading) SaverSaveInfo.Text = "Changed. Click Save times and settings to use it.";
    }

    private async void BtnSaverSave_Click(object sender, RoutedEventArgs e)
    {
        int on = LightingService.ParseHhmm(SaverOnTime.Text), off = LightingService.ParseHhmm(SaverOffTime.Text);
        if (on < 0 || off < 0) { SaverSaveInfo.Text = "Type the times as 24-hour, like 1900 or 0700."; return; }
        if (!int.TryParse(SaverIdle.Text.Trim(), out var idle) || idle is < 1 or > 120) { SaverSaveInfo.Text = "The wait has to be a whole number of minutes from 1 to 120."; return; }

        var c = ScreensaverService.LoadConfig();
        (c.Enabled, c.OnMinute, c.OffMinute, c.IdleMinutes) = (SaverAutoCheck.IsChecked == true, on, off, idle);
        if (SaverPick.SelectedItem is ComboBoxItem { Tag: string path }) c.Saver = path;
        bool awake = SaverAwakeCheck.IsChecked == true;
        SaverSaveInfo.Text = "Saving…";
        bool ok = await SaverDoAsync(() => ScreensaverService.SaveSchedule(c, awake), "save the screensaver schedule");
        SaverSaveInfo.Text = ok ? (c.Enabled ? "Saved." : "Saved. Tick \"Use these times every day\" to run the times.") : "Not saved. The reason is at the top of this tab.";
    }

    private async void SaverPassword_Click(object sender, RoutedEventArgs e)
    {
        bool on = SaverPasswordCheck.IsChecked == true;
        if (!on && MessageBox.Show(this, "Without a password, anyone who walks up to this PC while the screensaver is on can use it.\n\nTurn the password off anyway?",
                "Screensaver password", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            SaverPasswordCheck.IsChecked = true;
            return;
        }
        bool ok = await SaverDoAsync(() =>
        {
            ScreensaverService.SetPasswordOnResume(on);
            return on ? "Windows asks for your password when the screensaver ends." : "Windows doesn't ask for a password when the screensaver ends.";
        }, "change the screensaver password setting");
        if (!ok) SaverPasswordCheck.IsChecked = !on;
    }

    // ---------- Phone page ----------

    private async void SaverRemote_Click(object sender, RoutedEventArgs e)
    {
        bool on = SaverRemoteCheck.IsChecked == true;
        if (!AppEnv.IsAdmin())
        {
            SaverRemoteCheck.IsChecked = !on;
            EnsureAdminFor("change the firewall for the phone page");
            return;
        }
        if (!await SaverDoAsync(() => ScreensaverService.SetRemote(on), "change the firewall for the phone page")) SaverRemoteCheck.IsChecked = !on;
    }

    private void HideSaverLink()
    {
        SaverLinkPanel.Visibility = Visibility.Collapsed;
        BtnSaverLink.Content = "Show phone link";
        SaverLinkText.Text = "";
        SaverQr.Source = null;
    }

    private void BtnSaverLink_Click(object sender, RoutedEventArgs e)
    {
        if (SaverLinkPanel.Visibility == Visibility.Visible) { HideSaverLink(); return; }
        ShowSaverLink();
    }

    private void ShowSaverLink()
    {
        if (ScreensaverService.RemoteLink(ScreensaverService.LoadConfig()) is not { } link) { SaySaver("Tailscale isn't connected on this PC, so there's no link yet."); return; }
        SaverLinkText.Text = link;
        SaverQr.Source = QrImage(link);
        SaverLinkPanel.Visibility = Visibility.Visible;
        BtnSaverLink.Content = "Hide phone link";
    }

    private static BitmapImage QrImage(string text)
    {
        using var gen = new QRCoder.QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCoder.QRCodeGenerator.ECCLevel.M);
        var png = new QRCoder.PngByteQRCode(data).GetGraphic(8);
        var img = new BitmapImage();
        using var ms = new MemoryStream(png);
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    private void BtnSaverCopy_Click(object sender, RoutedEventArgs e)
    {
        if (ScreensaverService.RemoteLink(ScreensaverService.LoadConfig()) is not { } link) { SaySaver("Tailscale isn't connected on this PC, so there's no link yet."); return; }
        try { Clipboard.SetText(link); SaySaver("Link copied. Paste it into a browser on a device that has your Tailscale on."); }
        catch { SaySaver("Another program is using the clipboard. Try again."); }
    }

    private void BtnSaverNewKey_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Make a new link? Links and codes you've already scanned or saved stop working, so you'll have to scan the new one.",
                "New phone link", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try { ScreensaverService.NewRemoteKey(); ShowSaverLink(); SaySaver("New link made. The old one doesn't work any more."); }
        catch (Exception ex) { SaySaver("Couldn't make a new link: " + ex.Message); }
    }
}
