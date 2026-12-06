using System.Windows;
using System.Windows.Controls;
using MoorePCMechanic.Services;

namespace MoorePCMechanic;

/// <summary>Lights tab: RGB on/off through OpenRGB profiles, and a daily off/on schedule.</summary>
public partial class MainWindow
{
    private bool _lightsBusy;
    private bool _lightsLoading = true;

    /// <summary>Called from Window_Loaded: finds OpenRGB, lists its profiles and reads the schedule back from Windows.</summary>
    private async void InitLights()
    {
        _lightsLoading = true;
        try
        {
            var (exe, profiles, sched, handMade) = await Task.Run(() =>
                (LightingService.FindOpenRgb(), LightingService.Profiles(), LightingService.GetSchedule(), LightingService.HandMadeTasks()));

            // Half-hour steps on a 24-hour clock, plus the saved times if they're in between.
            var times = Enumerable.Range(0, 48).Select(i => i * 30).ToList();
            foreach (var t in new[] { sched.OffMinute, sched.OnMinute }) if (!times.Contains(t)) times.Add(t);
            times.Sort();
            var labels = times.Select(LightingService.Hhmm).ToList();
            LightsOffPick.ItemsSource = labels;
            LightsOnPick.ItemsSource = labels;
            LightsOffPick.SelectedItem = LightingService.Hhmm(sched.OffMinute);
            LightsOnPick.SelectedItem = LightingService.Hhmm(sched.OnMinute);

            FillProfilePicks(profiles, sched.DayProfile, sched.NightProfile);
            LightsAutoCheck.IsChecked = sched.On;

            if (exe == null)
            {
                LightsStatus.Text = "OpenRGB isn't installed. It's free: click Get OpenRGB, install it, then save an \"On\" and an \"Off\" profile in it.";
                BtnOpenRgbText.Text = "Get OpenRGB";
                BtnLightsOn.IsEnabled = BtnLightsOff.IsEnabled = false;
            }
            else if (profiles.Count == 0)
                LightsStatus.Text = "OpenRGB is installed but has no saved looks yet. Open it, set the colors, and use Save Profile (for example \"On\" and \"Off\").";
            else
                LightsStatus.Text = $"OpenRGB is ready with {profiles.Count} saved look{(profiles.Count == 1 ? "" : "s")}.";

            ShowLightsSchedule(sched.On, handMade);
            ShowLightsHistory();
        }
        catch (Exception ex)
        {
            LightsStatus.Text = "Couldn't read the lights setup: " + ex.Message;
        }
        _lightsLoading = false;
    }

    private void FillProfilePicks(List<string> profiles, string day, string night)
    {
        var list = profiles.ToList();
        foreach (var p in new[] { day, night }) // keep the saved choices visible even if OpenRGB's list didn't have them
            if (!list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
        LightsDayPick.ItemsSource = list;
        LightsNightPick.ItemsSource = list;
        LightsDayPick.SelectedItem = list.First(p => p.Equals(day, StringComparison.OrdinalIgnoreCase));
        LightsNightPick.SelectedItem = list.First(p => p.Equals(night, StringComparison.OrdinalIgnoreCase));
    }

    private void ShowLightsSchedule(bool on, List<string>? handMade = null)
    {
        string text;
        if (on)
            text = $"On: lights go off at {LightsOffPick.SelectedItem} and come back at {LightsOnPick.SelectedItem} every day.";
        else if (handMade is { Count: > 0 })
            text = $"Your lights are on a schedule made outside the app ({string.Join(", ", handMade.Select(n => n.TrimStart('\\')))}). Tick the box to let the app run it instead; it replaces those tasks.";
        else
            text = "Off: the lights only change when you click Lights on or Lights off.";
        LightsAutoInfo.Text = text;
    }

    private void ShowLightsHistory()
    {
        var lines = LightingService.RecentHistory();
        LightsLog.Text = lines.Count == 0 ? "Nothing yet." : string.Join("\n", lines);
    }

    private void SetLightsBusy(bool busy, string? status = null)
    {
        _lightsBusy = busy;
        BtnLightsOn.IsEnabled = BtnLightsOff.IsEnabled = !busy;
        LightsProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (status != null) LightsStatus.Text = status;
    }

    private async void BtnLightsOn_Click(object sender, RoutedEventArgs e) =>
        await ApplyLookAsync(LightsDayPick.SelectedItem as string ?? LightingService.DefaultDayProfile);

    private async void BtnLightsOff_Click(object sender, RoutedEventArgs e) =>
        await ApplyLookAsync(LightsNightPick.SelectedItem as string ?? LightingService.DefaultNightProfile);

    private async Task ApplyLookAsync(string profile)
    {
        if (_lightsBusy) return;
        SetLightsBusy(true, $"Loading \"{profile}\"…");
        try
        {
            var msg = await Task.Run(() => LightingService.Apply(profile));
            SetLightsBusy(false, msg);
        }
        catch (Exception ex)
        {
            SetLightsBusy(false, ex.Message);
        }
        ShowLightsHistory();
    }

    private void BtnOpenRgb_Click(object sender, RoutedEventArgs e) => LightingService.OpenOpenRgb();

    private async void BtnLightsRefresh_Click(object sender, RoutedEventArgs e)
    {
        var day = LightsDayPick.SelectedItem as string ?? LightingService.DefaultDayProfile;
        var night = LightsNightPick.SelectedItem as string ?? LightingService.DefaultNightProfile;
        var profiles = await Task.Run(LightingService.Profiles);
        _lightsLoading = true;
        FillProfilePicks(profiles, day, night);
        _lightsLoading = false;
        LightsStatus.Text = profiles.Count == 0
            ? "OpenRGB has no saved looks yet. Open it, set the colors, and use Save Profile."
            : $"{profiles.Count} saved look{(profiles.Count == 1 ? "" : "s")}: {string.Join(", ", profiles)}.";
    }

    /// <summary>The schedule box, the two times or the two looks changed: save the task again (only when the schedule is on).</summary>
    private async void LightsSchedule_Changed(object sender, RoutedEventArgs e)
    {
        if (_lightsLoading) return;
        bool on = LightsAutoCheck.IsChecked == true;
        if (!on && sender != LightsAutoCheck) return; // changing a time or look while the schedule is off: nothing to save yet
        int off = LightingService.ParseHhmm(LightsOffPick.SelectedItem as string);
        int back = LightingService.ParseHhmm(LightsOnPick.SelectedItem as string);
        var day = LightsDayPick.SelectedItem as string;
        var night = LightsNightPick.SelectedItem as string;
        if (off < 0 || back < 0 || day == null || night == null) return;

        if (!AppEnv.IsAdmin())
        {
            if (sender == LightsAutoCheck)
            {
                _lightsLoading = true;
                LightsAutoCheck.IsChecked = !on; // put the box back until we're admin
                _lightsLoading = false;
            }
            EnsureAdminFor("set up the lights schedule");
            return;
        }
        try
        {
            LightsStatus.Text = await Task.Run(() => LightingService.SetSchedule(on, off, back, day, night));
            ShowLightsSchedule(on);
            ShowLightsHistory();
            // Put the right look on now, so turning the schedule on at night doesn't wait for tomorrow.
            if (on && LightingService.FindOpenRgb() != null)
            {
                bool night_ = LightingService.IsNight(DateTime.Now.TimeOfDay, off, back);
                var status = LightsStatus.Text;
                await ApplyLookAsync(night_ ? night : day);
                LightsStatus.Text = status;
            }
        }
        catch (Exception ex)
        {
            if (sender == LightsAutoCheck)
            {
                _lightsLoading = true;
                LightsAutoCheck.IsChecked = !on;
                _lightsLoading = false;
            }
            LightsStatus.Text = "Couldn't set up the lights schedule: " + ex.Message;
        }
    }
}
