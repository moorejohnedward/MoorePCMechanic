using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MoorePCMechanic.Services;

/// <summary>One lighting look: an effect, a color (hex RRGGBB), speed and brightness (0-100).</summary>
public sealed record LightLook(string Effect, string Color, int Speed = 50, int Brightness = 100)
{
    public string Describe() => LightingService.UsesColor(Effect) ? $"{Effect}, #{Color.ToUpperInvariant()}" : Effect;
}

/// <summary>One row of the schedule: from this time of day (minutes after midnight) use this look.</summary>
public sealed record LightSlot(int Minute, LightLook Look);

/// <summary>Saved in Documents\Moore PC Mechanic\lights.json.</summary>
public sealed class LightsConfig
{
    public bool Enabled { get; set; }
    public List<LightSlot> Slots { get; set; } = new();
    public LightLook LastLook { get; set; } = new("Solid color", "00FF00");

    public static LightsConfig Default() => new()
    {
        Enabled = false,
        Slots = new() { new(7 * 60, new("Solid color", "00FF00")), new(19 * 60, new("Off", "000000")) },
    };
}

/// <summary>A device as OpenRGB reports it (its index in this run, its name and the effects it supports).</summary>
public sealed record RgbDevice(int Index, string Name, List<string> Modes);

/// <summary>
/// RGB lights through OpenRGB (free, open source: motherboard light headers, Razer, Logitech, Corsair and more).
///
/// How it works, and why: some controllers (the motherboard's ARGB headers on SHOP-DESK) only hold a color while
/// OpenRGB keeps running. So OpenRGB runs in the tray with its local server on ("--server --startminimized"), and the
/// app sends it commands through OpenRGB's own command line, which connects to that running copy instead of starting a
/// second one. The schedule is one Windows task that runs "MoorePCMechanic.exe --lights-auto" at every scheduled time,
/// after sign-in and after the PC wakes; each run reads lights.json and applies whichever look belongs to the current time.
/// </summary>
public static class LightingService
{
    public const string TaskName = @"Moore PC Mechanic\Lights schedule";
    public const string DownloadPage = "https://openrgb.org/releases.html";
    public const int ServerPort = 6742;

    /// <summary>The effects offered in the app, in menu order.</summary>
    public static readonly string[] Effects = { "Solid color", "Breathing", "Color cycle", "Rainbow wave", "Flashing", "Starlight", "Off" };

    /// <summary>Quick color swatches: name and hex.</summary>
    public static readonly (string Name, string Hex)[] Swatches =
    {
        ("Red", "FF0000"), ("Orange", "FF6000"), ("Yellow", "FFD000"), ("Green", "00FF00"), ("Cyan", "00FFFF"),
        ("Blue", "0000FF"), ("Purple", "8000FF"), ("Pink", "FF00A0"), ("White", "FFFFFF"),
    };

    /// <summary>
    /// For each app effect, the OpenRGB mode names that mean the same thing on different brands, best first
    /// (Razer says "Spectrum Cycle", Gigabyte says "Color Cycle"). Matching is case-insensitive.
    /// "Direct" comes first for Solid color because the motherboard headers only follow Direct reliably.
    /// </summary>
    private static readonly Dictionary<string, string[]> ModeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Solid color"]  = new[] { "Direct", "Static", "Custom" },
        ["Breathing"]    = new[] { "Breathing", "Breathe", "Pulse", "Pulsing" },
        ["Color cycle"]  = new[] { "Spectrum Cycle", "Color Cycle", "Colour Cycle", "Spectrum", "Cycle", "Rainbow" },
        ["Rainbow wave"] = new[] { "Rainbow Wave", "Wave", "Rainbow", "Spectrum Wave", "Color Wave", "Swirl", "Spectrum Cycle", "Color Cycle" },
        ["Flashing"]     = new[] { "Flashing", "Blinking", "Flash", "Blink", "Strobe", "Strobing" },
        ["Starlight"]    = new[] { "Starlight", "Twinkle", "Starry Night", "Random", "Stack" },
        ["Off"]          = new[] { "Direct", "Off", "Static" },
    };

    /// <summary>Effects that take the chosen color (the cycles and waves make their own colors; Off is always black).</summary>
    public static bool UsesColor(string effect) =>
        !effect.Equals("Color cycle", StringComparison.OrdinalIgnoreCase) && !effect.Equals("Rainbow wave", StringComparison.OrdinalIgnoreCase)
        && !effect.Equals("Off", StringComparison.OrdinalIgnoreCase);

    private static string HistoryFile => Path.Combine(AppEnv.DataFolder, "lights-history.txt");
    private static string ConfigFile => Path.Combine(AppEnv.DataFolder, "lights.json");

    // =====================================================================
    //  Saved settings
    // =====================================================================

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static LightsConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigFile))
            {
                var c = JsonSerializer.Deserialize<LightsConfig>(File.ReadAllText(ConfigFile), Json);
                if (c != null && c.Slots != null) return c;
            }
        }
        catch { }
        return LightsConfig.Default();
    }

    public static void SaveConfig(LightsConfig c)
    {
        Directory.CreateDirectory(AppEnv.DataFolder);
        c.Slots = c.Slots.OrderBy(s => s.Minute).ToList();
        File.WriteAllText(ConfigFile, JsonSerializer.Serialize(c, Json));
    }

    // =====================================================================
    //  Finding and starting OpenRGB
    // =====================================================================

    /// <summary>Full path of OpenRGB.exe, or null if it isn't installed.</summary>
    public static string? FindOpenRgb()
    {
        var candidates = new List<string>();
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                   Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                                   Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\Programs" })
            if (!string.IsNullOrEmpty(pf)) candidates.Add(Path.Combine(pf, "OpenRGB", "OpenRGB.exe"));

        // The installer's uninstall entry knows where it went if it isn't in the usual place.
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var un = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un == null) continue;
                foreach (var name in un.GetSubKeyNames())
                {
                    using var k = un.OpenSubKey(name);
                    if (k?.GetValue("DisplayName") is not string dn || !dn.Contains("OpenRGB", StringComparison.OrdinalIgnoreCase)) continue;
                    if (k.GetValue("InstallLocation") is string loc && loc.Length > 0) candidates.Add(Path.Combine(loc, "OpenRGB.exe"));
                    if (k.GetValue("DisplayIcon") is string icon && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) candidates.Add(icon.Trim('"'));
                }
            }
            catch { }
        }
        // With admin rights, only a copy where other programs can't have changed it.
        if (AppEnv.IsAdmin()) candidates.RemoveAll(c => !InProgramFiles(c));
        return candidates.FirstOrDefault(File.Exists);
    }

    internal static bool InProgramFiles(string path) =>
        new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(Environment.GetFolderPath)
            .Any(pf => pf.Length > 0 && Path.GetFullPath(path).StartsWith(pf + "\\", StringComparison.OrdinalIgnoreCase));

    private static string RequireOpenRgb() =>
        FindOpenRgb() ?? throw new InvalidOperationException("OpenRGB isn't installed. Click Get OpenRGB, install it, then click Set up OpenRGB.");

    /// <summary>True when OpenRGB's local server is answering on 127.0.0.1:6742.</summary>
    public static bool IsServerUp()
    {
        try
        {
            using var tcp = new TcpClient();
            return tcp.ConnectAsync("127.0.0.1", ServerPort).Wait(700) && tcp.Connected;
        }
        catch { return false; }
    }

    public static bool IsOpenRgbRunning()
    {
        var ps = Process.GetProcessesByName("OpenRGB");
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    /// <summary>
    /// Makes sure OpenRGB is running in the tray with its server on. If it's running without the server (opened from
    /// the Start menu), it's closed and started again with it, because a second copy can't take over the motherboard
    /// lights from the first. Returns a note for the history, or null if it was already fine.
    /// </summary>
    public static string? EnsureServer()
    {
        if (IsServerUp()) return null;
        var exe = RequireOpenRgb();
        string note;
        if (IsOpenRgbRunning())
        {
            foreach (var p in Process.GetProcessesByName("OpenRGB"))
            {
                try { p.Kill(); p.WaitForExit(5000); } catch { }
                finally { p.Dispose(); }
            }
            Thread.Sleep(1500);
            note = "restarted OpenRGB with its server on (it was open without it)";
        }
        else note = "started OpenRGB in the tray";

        Process.Start(new ProcessStartInfo(exe, "--server --startminimized") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(45) && !IsServerUp()) Thread.Sleep(500);
        if (!IsServerUp()) throw new InvalidOperationException("OpenRGB started but its server didn't answer within 45 seconds.");
        Thread.Sleep(8000); // the server opens before it has finished finding every device
        return note;
    }

    /// <summary>
    /// The "Set up OpenRGB" button: OpenRGB starts at sign-in, minimized to the tray, with its server on, and is
    /// started that way now. Uses OpenRGB's own --autostart-enable.
    /// </summary>
    public static string SetUpOpenRgb()
    {
        var exe = RequireOpenRgb();
        var (code, output) = Run(exe, "--noautoconnect --nodetect --autostart-enable \"--server --startminimized\"", 60);
        if (code == -1) throw new InvalidOperationException("OpenRGB didn't answer when turning on start at sign-in.");
        var note = EnsureServer();
        WriteHistory("Set up OpenRGB: starts at sign-in in the tray with its server on" + (note != null ? "; " + note : ""));
        return "OpenRGB now starts at sign-in in the tray with its server on, and it's running now.";
    }

    // =====================================================================
    //  Devices and effects
    // =====================================================================

    /// <summary>Reads "OpenRGB -ld" output: "0: Razer Firefly" then "  Modes: Direct Static \"Spectrum Cycle\" [Breathing]".</summary>
    public static List<RgbDevice> ParseDeviceList(string output)
    {
        var list = new List<RgbDevice>();
        RgbDevice? current = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var head = Regex.Match(line, @"^(\d+): (.+)$");
            if (head.Success)
            {
                current = new RgbDevice(int.Parse(head.Groups[1].Value), head.Groups[2].Value.Trim(), new List<string>());
                list.Add(current);
                continue;
            }
            var modes = Regex.Match(line, @"^\s+Modes:(.*)$");
            if (modes.Success && current != null)
                foreach (Match m in Regex.Matches(modes.Groups[1].Value, "\\[?\"([^\"]+)\"\\]?|\\[?([^\\s\\[\\]\"]+)\\]?"))
                    current.Modes.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        }
        return list;
    }

    /// <summary>The devices OpenRGB controls, with their effects (asks the running copy).</summary>
    public static List<RgbDevice> Devices()
    {
        var exe = RequireOpenRgb();
        EnsureServer();
        var (code, output) = Run(exe, "-ld", 60);
        if (code == -1) throw new InvalidOperationException("OpenRGB didn't answer when listing devices.");
        return ParseDeviceList(output);
    }

    /// <summary>The device's mode for an app effect, or null if it has nothing like it.</summary>
    public static string? PickMode(string effect, IEnumerable<string> deviceModes)
    {
        var modes = deviceModes.ToList();
        if (!ModeNames.TryGetValue(effect, out var wanted)) wanted = new[] { effect };
        foreach (var w in wanted)
        {
            var hit = modes.FirstOrDefault(m => m.Equals(w, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
        }
        return null;
    }

    /// <summary>Builds the command line for one look across all devices: -d 0 -m "Breathing" -c 00FF00 -s 50 -b 100 -d 1 ...</summary>
    public static (string Args, List<string> Fallbacks) BuildApplyArgs(LightLook look, IEnumerable<RgbDevice> devices)
    {
        var sb = new StringBuilder();
        var fallbacks = new List<string>();
        bool off = look.Effect.Equals("Off", StringComparison.OrdinalIgnoreCase);
        var color = off ? "000000" : NormalizeHex(look.Color) ?? "FFFFFF";
        foreach (var d in devices)
        {
            var mode = PickMode(look.Effect, d.Modes);
            var effect = look.Effect;
            if (mode == null) // nothing like it on this device: plain color instead
            {
                mode = PickMode("Solid color", d.Modes);
                effect = "Solid color";
                fallbacks.Add(d.Name);
            }
            sb.Append($" -d {d.Index}");
            if (mode != null) sb.Append($" -m \"{mode}\"");
            bool offMode = off && mode != null && mode.Equals("Off", StringComparison.OrdinalIgnoreCase);
            if (!offMode && (UsesColor(effect) || off)) sb.Append($" -c {color}");
            sb.Append($" -s {Math.Clamp(look.Speed, 0, 100)} -b {Math.Clamp(off ? 100 : look.Brightness, 0, 100)}");
        }
        return (sb.ToString().Trim(), fallbacks);
    }

    /// <summary>Puts one look on every device. Returns a sentence for the status line.</summary>
    public static string Apply(LightLook look, string who = "You")
    {
        var exe = RequireOpenRgb();
        var sw = Stopwatch.StartNew();
        try
        {
            var note = EnsureServer();
            if (note != null) WriteHistory($"{who}: {note}");
            var devices = Devices();
            if (devices.Count == 0) throw new InvalidOperationException("OpenRGB didn't find any lighting devices.");
            var (args, fallbacks) = BuildApplyArgs(look, devices);
            var (code, output) = Run(exe, args, 90);
            if (code == -1) throw new InvalidOperationException("OpenRGB took too long to answer.");
            var extra = fallbacks.Count == 0 ? "" : $" ({string.Join(", ", fallbacks)} can't do {look.Effect.ToLowerInvariant()}, so they show the plain color)";
            WriteHistory($"{who}: {look.Describe()} on {devices.Count} device{(devices.Count == 1 ? "" : "s")}{extra} ({sw.Elapsed.TotalSeconds:0} s)");
            return $"Lights set to {look.Describe()}.{extra}";
        }
        catch (Exception ex)
        {
            WriteHistory($"{who}: {look.Describe()} didn't work: {ex.Message}");
            throw;
        }
    }

    /// <summary>Starts OpenRGB's own window (or opens the download page if it isn't installed).</summary>
    public static void OpenOpenRgb()
    {
        var exe = FindOpenRgb();
        try
        {
            if (exe == null) Safe.Open(DownloadPage);
            else Process.Start(new ProcessStartInfo(exe, IsServerUp() ? "" : "--server") { UseShellExecute = true });
        }
        catch { }
    }

    public static string? NormalizeHex(string? s)
    {
        s = (s ?? "").Trim().TrimStart('#');
        return Regex.IsMatch(s, "^[0-9a-fA-F]{6}$") ? s.ToUpperInvariant() : null;
    }

    // =====================================================================
    //  The schedule
    // =====================================================================

    /// <summary>The slot in charge at <paramref name="now"/>: the latest one at or before now, or yesterday's last one.</summary>
    public static LightSlot? CurrentSlot(IReadOnlyList<LightSlot> slots, TimeSpan now)
    {
        if (slots.Count == 0) return null;
        var sorted = slots.OrderBy(s => s.Minute).ToList();
        double m = now.TotalMinutes % 1440;
        return sorted.LastOrDefault(s => s.Minute <= m) ?? sorted[^1];
    }

    /// <summary>"1900" -> 1140 minutes. Returns -1 when it isn't a 24-hour time.</summary>
    public static int ParseHhmm(string? s)
    {
        s = s?.Trim().Replace(":", "");
        if (s == null || !Regex.IsMatch(s, @"^\d{3,4}$")) return -1;
        int v = int.Parse(s), h = v / 100, mi = v % 100;
        return h < 24 && mi < 60 ? h * 60 + mi : -1;
    }

    public static string Hhmm(int minute) => $"{minute / 60:00}{minute % 60:00}";

    /// <summary>What the scheduled task runs, with no window: applies the look for the current time from lights.json.</summary>
    public static void RunAuto()
    {
        try
        {
            var c = LoadConfig();
            // 30 seconds of slack, so a run that starts a moment before a switch time still picks the new look.
            var slot = CurrentSlot(c.Slots, DateTime.Now.AddSeconds(30).TimeOfDay);
            if (slot == null) return;
            Apply(slot.Look, $"Schedule ({Hhmm(slot.Minute)})");
        }
        catch { } // Apply already wrote the reason to the history
    }

    public static bool ScheduleTaskExists() => Run("schtasks.exe", $"/Query /TN \"{TaskName}\"", 30).Code == 0;

    /// <summary>
    /// Saves the schedule and creates (or removes) the task. The task runs as you while you're signed in, at every
    /// scheduled time, a minute after sign-in and 15 seconds after the PC wakes. If the PC was off at a switch time, it
    /// runs as soon as it's back. Also removes hand-made tasks that run OpenRGB (the PowerShell "RGB Schedule"), so two
    /// schedules don't fight. Needs admin.
    /// </summary>
    public static string SetSchedule(LightsConfig config)
    {
        if (config.Enabled && config.Slots.Count == 0) throw new InvalidOperationException("Add at least one time to the schedule first.");
        if (config.Slots.Select(s => s.Minute).Distinct().Count() != config.Slots.Count) throw new InvalidOperationException("Two rows have the same time. Remove one.");
        SaveConfig(config);
        var replaced = RemoveHandMadeTasks();
        if (!config.Enabled)
        {
            Run("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F", 30);
            return "Schedule saved and turned off." + Replaced(replaced);
        }

        var summary = CreateTask(config);
        WriteHistory("Schedule saved: " + summary);
        return $"Schedule is on: {summary}." + Replaced(replaced);
    }

    /// <summary>Re-creates an existing schedule task. Versions before 0.10.2 ran it with admin rights, which it never needed. Used by <see cref="ProtectedCopy.UpgradeScheduledTasks"/>.</summary>
    public static void RefreshTask()
    {
        var c = LoadConfig();
        if (c.Enabled && c.Slots.Count > 0 && ScheduleTaskExists()) CreateTask(c);
    }

    /// <summary>Creates the task and returns the schedule in words. Needs admin.</summary>
    private static string CreateTask(LightsConfig config)
    {
        var exe = UpdateService.CurrentExePath; // fine here: this task runs without admin rights
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        string Esc(string s) => System.Security.SecurityElement.Escape(s) ?? "";
        var triggers = new StringBuilder();
        foreach (var s in config.Slots.OrderBy(s => s.Minute))
            triggers.Append($@"
    <CalendarTrigger>
      <StartBoundary>{DateTime.Today.AddMinutes(s.Minute):yyyy-MM-ddTHH:mm:ss}</StartBoundary>
      <Enabled>true</Enabled>
      <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>
    </CalendarTrigger>");
        var summary = string.Join(", ", config.Slots.OrderBy(s => s.Minute).Select(s => $"{Hhmm(s.Minute)} {s.Look.Describe()}"));
        var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.4"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>Lights schedule by Moore PC Mechanic: {Esc(summary)}. Also puts the right look back after sign-in and after the PC wakes. Settings: Documents\Moore PC Mechanic\lights.json. History: lights-history.txt</Description></RegistrationInfo>
  <Triggers>{triggers}
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{Esc(user)}</UserId>
      <Delay>PT1M</Delay>
    </LogonTrigger>
    <EventTrigger>
      <Enabled>true</Enabled>
      <Subscription>&lt;QueryList&gt;&lt;Query Id=""0"" Path=""System""&gt;&lt;Select Path=""System""&gt;*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1]]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;</Subscription>
      <Delay>PT15S</Delay>
    </EventTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{Esc(user)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>LeastPrivilege</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
    <Enabled>true</Enabled>
    <Hidden>true</Hidden>
    <ExecutionTimeLimit>PT5M</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec><Command>{Esc(exe)}</Command><Arguments>--lights-auto</Arguments></Exec>
  </Actions>
</Task>";
        var (code, output) = Safe.CreateTask(TaskName, xml);
        if (code != 0) throw new InvalidOperationException(output.Trim());
        return summary;
    }

    /// <summary>Names of scheduled tasks made outside the app (PowerShell) whose action runs OpenRGB, like "RGB Schedule".</summary>
    public static List<string> HandMadeTasks()
    {
        var found = new List<string>();
        var (code, csv) = Run("schtasks.exe", "/Query /FO CSV /NH /V", 60);
        if (code != 0) return found;
        foreach (var line in csv.Split('\n'))
        {
            var cols = Regex.Matches(line, "\"((?:[^\"]|\"\")*)\"").Select(c => c.Groups[1].Value).ToList();
            if (cols.Count < 9) continue;
            var name = cols[1];
            if (name.StartsWith(@"\Moore PC Mechanic\", StringComparison.OrdinalIgnoreCase)) continue;
            if (cols.Any(c => c.Contains("OpenRGB.exe", StringComparison.OrdinalIgnoreCase)) && !found.Contains(name)) found.Add(name);
        }
        return found;
    }

    private static List<string> RemoveHandMadeTasks()
    {
        var removed = new List<string>();
        foreach (var name in HandMadeTasks())
            if (Run("schtasks.exe", $"/Delete /TN \"{name}\" /F", 30).Code == 0) removed.Add(name.TrimStart('\\'));
        if (removed.Count > 0) WriteHistory("Removed the hand-made schedule task(s) " + string.Join(", ", removed) + " (the app's schedule does the same job)");
        return removed;
    }

    private static string Replaced(List<string> removed) =>
        removed.Count == 0 ? "" : $" Replaced your earlier task{(removed.Count == 1 ? "" : "s")}: {string.Join(", ", removed)}.";

    // =====================================================================
    //  History and helpers
    // =====================================================================

    private static void WriteHistory(string line)
    {
        try
        {
            Directory.CreateDirectory(AppEnv.DataFolder);
            File.AppendAllText(HistoryFile, $"{DateTime.Now:yyyy-MM-dd HHmm}  {line}{Environment.NewLine}");
        }
        catch { }
    }

    /// <summary>The last few history lines, newest first.</summary>
    public static List<string> RecentHistory(int count = 12)
    {
        try
        {
            return File.Exists(HistoryFile)
                ? File.ReadAllLines(HistoryFile).Where(l => !string.IsNullOrWhiteSpace(l)).Reverse().Take(count).ToList()
                : new List<string>();
        }
        catch { return new List<string>(); }
    }

    private static (int Code, string Output) Run(string exe, string args, int timeoutSeconds) =>
        TuneUpService.Run(exe, args, timeoutSeconds);
}
