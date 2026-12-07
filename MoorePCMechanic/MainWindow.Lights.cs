using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoorePCMechanic.Services;

namespace MoorePCMechanic;

/// <summary>Lights tab: pick a look (effect, color, speed, brightness), apply it, and schedule looks by time of day.</summary>
public partial class MainWindow
{
    /// <summary>One row in the schedule list.</summary>
    public sealed class LightSlotRow
    {
        public LightSlot Slot { get; }
        public string Time => LightingService.Hhmm(Slot.Minute);
        public string Text => Slot.Look.Describe();
        public Brush Swatch { get; }
        public LightSlotRow(LightSlot slot)
        {
            Slot = slot;
            Swatch = slot.Look.Effect == "Off" ? Brushes.Black
                   : !LightingService.UsesColor(slot.Look.Effect)
                       ? new LinearGradientBrush(new GradientStopCollection
                         {
                             new GradientStop(Colors.Red, 0), new GradientStop(Colors.Yellow, 0.25), new GradientStop(Colors.Lime, 0.5),
                             new GradientStop(Colors.Blue, 0.75), new GradientStop(Colors.Magenta, 1),
                         }, 0)
                       : HexBrush(slot.Look.Color);
        }
    }

    private readonly ObservableCollection<LightSlotRow> _lightSlots = new();
    private bool _lightsBusy;
    private bool _lightsLoading = true;
    private bool _lightsDirty;

    private static Brush HexBrush(string? hex)
    {
        var h = LightingService.NormalizeHex(hex) ?? "000000";
        return new SolidColorBrush(Color.FromRgb(Convert.ToByte(h[..2], 16), Convert.ToByte(h.Substring(2, 2), 16), Convert.ToByte(h.Substring(4, 2), 16)));
    }

    /// <summary>Called from Window_Loaded.</summary>
    private async void InitLights()
    {
        _lightsLoading = true;
        LightsEffectPick.ItemsSource = LightingService.Effects;
        LightsSlotTime.ItemsSource = Enumerable.Range(0, 48).Select(i => LightingService.Hhmm(i * 30)).ToList();
        LightsSlotList.ItemsSource = _lightSlots;

        // Color swatches
        foreach (var (name, hex) in LightingService.Swatches)
        {
            var b = new Button
            {
                Width = 24, Height = 24, Margin = new Thickness(0, 0, 4, 0), Background = HexBrush(hex), BorderThickness = new Thickness(1),
                BorderBrush = (Brush)FindResource("MutedBrush"), ToolTip = name, Cursor = System.Windows.Input.Cursors.Hand, Tag = hex,
            };
            b.Click += (_, _) => LightsHex.Text = (string)b.Tag;
            LightsSwatches.Items.Add(b);
        }

        var config = LightingService.LoadConfig();
        ShowLook(config.LastLook);
        ShowSlots(config.Slots);
        LightsAutoCheck.IsChecked = config.Enabled;
        LightsSlotTime.Text = "0700";
        _lightsLoading = false;

        try
        {
            var (exe, server, taskOn, handMade) = await Task.Run(() =>
                (LightingService.FindOpenRgb(), LightingService.IsServerUp(), LightingService.ScheduleTaskExists(), LightingService.HandMadeTasks()));
            if (exe == null)
            {
                LightsStatus.Text = "OpenRGB isn't installed. It's free: click Get OpenRGB, install it, then click Set up OpenRGB.";
                BtnOpenRgbText.Text = "Get OpenRGB";
                BtnLightsApply.IsEnabled = BtnLightsOff.IsEnabled = BtnLightsSetup.IsEnabled = false;
            }
            else if (!server)
                LightsStatus.Text = "OpenRGB isn't running in the tray with its server on. Click Set up OpenRGB once; after that it starts by itself at sign-in.";
            else
                LightsStatus.Text = "OpenRGB is running. Pick a look and click Apply look.";

            _lightsLoading = true;
            LightsAutoCheck.IsChecked = config.Enabled && taskOn;
            _lightsLoading = false;
            ShowScheduleInfo(handMade);
        }
        catch (Exception ex)
        {
            LightsStatus.Text = "Couldn't read the lights setup: " + ex.Message;
        }
        ShowLightsHistory();
    }

    // ---------- The look editor ----------

    private LightLook CurrentLook()
    {
        var effect = LightsEffectPick.SelectedItem as string ?? "Solid color";
        var hex = LightingService.NormalizeHex(LightsHex.Text) ?? "FFFFFF";
        return new LightLook(effect, effect == "Off" ? "000000" : hex, (int)Math.Round(LightsSpeed.Value), (int)Math.Round(LightsBrightness.Value));
    }

    private void ShowLook(LightLook look)
    {
        LightsEffectPick.SelectedItem = LightingService.Effects.Contains(look.Effect) ? look.Effect : "Solid color";
        LightsHex.Text = look.Effect == "Off" ? LightsHex.Text : look.Color;
        LightsSpeed.Value = look.Speed;
        LightsBrightness.Value = look.Brightness;
        UpdateLookControls();
    }

    private void LightsEffect_Changed(object sender, SelectionChangedEventArgs e) => UpdateLookControls();

    private void LightsHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        var hex = LightingService.NormalizeHex(LightsHex.Text);
        LightsColorPreview.Background = hex != null ? HexBrush(hex) : Brushes.Transparent;
    }

    /// <summary>Grey out the color for effects that make their own colors, and everything for Off.</summary>
    private void UpdateLookControls()
    {
        var effect = LightsEffectPick.SelectedItem as string ?? "Solid color";
        bool colorUsed = effect != "Off" && LightingService.UsesColor(effect);
        LightsSwatches.IsEnabled = LightsHex.IsEnabled = colorUsed;
        LightsColorPreview.Opacity = colorUsed ? 1 : 0.3;
        LightsSpeed.IsEnabled = effect is not ("Off" or "Solid color");
        LightsBrightness.IsEnabled = effect != "Off";
    }

    private void SetLightsBusy(bool busy, string? status = null)
    {
        _lightsBusy = busy;
        BtnLightsApply.IsEnabled = BtnLightsOff.IsEnabled = BtnLightsSetup.IsEnabled = !busy;
        LightsProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (status != null) LightsStatus.Text = status;
    }

    private async void BtnLightsApply_Click(object sender, RoutedEventArgs e)
    {
        if (LightsEffectPick.SelectedItem as string != "Off" && LightingService.UsesColor(CurrentLook().Effect) && LightingService.NormalizeHex(LightsHex.Text) == null)
        {
            LightsStatus.Text = "The color isn't a 6-digit hex code. Click a swatch or type one like 00FF00.";
            return;
        }
        await ApplyLookAsync(CurrentLook(), remember: true);
    }

    private async void BtnLightsOff_Click(object sender, RoutedEventArgs e) =>
        await ApplyLookAsync(new LightLook("Off", "000000"), remember: false);

    private async Task ApplyLookAsync(LightLook look, bool remember)
    {
        if (_lightsBusy) return;
        SetLightsBusy(true, $"Setting {look.Describe()}… (the first time can take about 30 seconds while OpenRGB starts)");
        try
        {
            var msg = await Task.Run(() => LightingService.Apply(look));
            if (remember)
            {
                var c = LightingService.LoadConfig();
                c.LastLook = look;
                try { LightingService.SaveConfig(c); } catch { }
            }
            SetLightsBusy(false, msg);
        }
        catch (Exception ex)
        {
            SetLightsBusy(false, "Couldn't set the lights: " + ex.Message);
        }
        ShowLightsHistory();
    }

    private async void BtnLightsSetup_Click(object sender, RoutedEventArgs e)
    {
        if (_lightsBusy) return;
        SetLightsBusy(true, "Setting up OpenRGB to start at sign-in in the tray with its server on…");
        try { SetLightsBusy(false, await Task.Run(LightingService.SetUpOpenRgb)); }
        catch (Exception ex) { SetLightsBusy(false, "Couldn't set up OpenRGB: " + ex.Message); }
        ShowLightsHistory();
    }

    private void BtnOpenRgb_Click(object sender, RoutedEventArgs e) => LightingService.OpenOpenRgb();

    // ---------- The schedule ----------

    private void ShowSlots(IEnumerable<LightSlot> slots)
    {
        _lightSlots.Clear();
        foreach (var s in slots.OrderBy(s => s.Minute)) _lightSlots.Add(new LightSlotRow(s));
    }

    private void LightsSlotList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LightsSlotList.SelectedItem is not LightSlotRow row) return;
        ShowLook(row.Slot.Look);
        LightsSlotTime.Text = row.Time;
    }

    private void BtnLightsAddSlot_Click(object sender, RoutedEventArgs e)
    {
        int minute = LightingService.ParseHhmm(LightsSlotTime.Text);
        if (minute < 0) { LightsStatus.Text = "Type the time as 24-hour, like 0700 or 1930."; return; }
        var look = CurrentLook();
        if (look.Effect != "Off" && LightingService.UsesColor(look.Effect) && LightingService.NormalizeHex(LightsHex.Text) == null)
        {
            LightsStatus.Text = "The color isn't a 6-digit hex code. Click a swatch or type one like 00FF00.";
            return;
        }
        var slots = _lightSlots.Select(r => r.Slot).Where(s => s.Minute != minute).Append(new LightSlot(minute, look)).ToList();
        ShowSlots(slots);
        MarkLightsDirty();
    }

    private void BtnLightsRemoveSlot_Click(object sender, RoutedEventArgs e)
    {
        if (LightsSlotList.SelectedItem is not LightSlotRow row) { LightsStatus.Text = "Click a row in the schedule first."; return; }
        _lightSlots.Remove(row);
        MarkLightsDirty();
    }

    private void MarkLightsDirty()
    {
        _lightsDirty = true;
        LightsAutoInfo.Text = "Changed. Click Save schedule to keep it.";
    }

    private async void LightsAutoCheck_Click(object sender, RoutedEventArgs e) => await SaveLightsScheduleAsync(fromCheckbox: true);

    private async void BtnLightsSaveSchedule_Click(object sender, RoutedEventArgs e) => await SaveLightsScheduleAsync(fromCheckbox: false);

    private async Task SaveLightsScheduleAsync(bool fromCheckbox)
    {
        if (_lightsLoading) return;
        bool on = LightsAutoCheck.IsChecked == true;
        if (!AppEnv.IsAdmin())
        {
            if (fromCheckbox) { _lightsLoading = true; LightsAutoCheck.IsChecked = !on; _lightsLoading = false; }
            EnsureAdminFor("save the lights schedule");
            return;
        }
        var config = LightingService.LoadConfig();
        config.Enabled = on;
        config.Slots = _lightSlots.Select(r => r.Slot).ToList();
        try
        {
            var msg = await Task.Run(() => LightingService.SetSchedule(config));
            _lightsDirty = false;
            LightsStatus.Text = msg;
            ShowScheduleInfo(null);
            ShowLightsHistory();
            // Put the right look on now, so a new schedule doesn't wait for its next switch time.
            if (on && LightingService.FindOpenRgb() != null)
            {
                var slot = LightingService.CurrentSlot(config.Slots, DateTime.Now.TimeOfDay);
                if (slot != null)
                {
                    await ApplyLookAsync(slot.Look, remember: false);
                    LightsStatus.Text = msg;
                }
            }
        }
        catch (Exception ex)
        {
            if (fromCheckbox) { _lightsLoading = true; LightsAutoCheck.IsChecked = !on; _lightsLoading = false; }
            LightsStatus.Text = "Couldn't save the schedule: " + ex.Message;
        }
    }

    private void ShowScheduleInfo(List<string>? handMade)
    {
        if (_lightsDirty) return;
        if (LightsAutoCheck.IsChecked == true)
        {
            var now = LightingService.CurrentSlot(_lightSlots.Select(r => r.Slot).ToList(), DateTime.Now.TimeOfDay);
            LightsAutoInfo.Text = "On: the lights follow this list every day, and the right look comes back after sign-in and when the PC wakes."
                + (now != null ? $" Right now: {now.Look.Describe()} (since {LightingService.Hhmm(now.Minute)})." : "");
        }
        else if (handMade is { Count: > 0 })
            LightsAutoInfo.Text = $"Your lights are on a schedule made outside the app ({string.Join(", ", handMade.Select(n => n.TrimStart('\\')))}). Tick the box to let the app run this list instead; it replaces that task.";
        else
            LightsAutoInfo.Text = "Off: the lights only change when you click Apply look or Lights off. Tick the box to run the list every day.";
    }

    private void ShowLightsHistory()
    {
        var lines = LightingService.RecentHistory();
        LightsLog.Text = lines.Count == 0 ? "Nothing yet." : string.Join("\n", lines);
    }
}
