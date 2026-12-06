using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MoorePCMechanic.Services;

/// <summary>What the Lights tab shows about OpenRGB and the schedule.</summary>
public sealed record LightsSchedule(bool On, int OffMinute, int OnMinute, string DayProfile, string NightProfile);

/// <summary>
/// RGB lights through OpenRGB (free, open source, one app for the motherboard, Razer, Logitech, Corsair and more).
/// The app doesn't talk to the lights itself: it runs OpenRGB's command line with a saved profile
/// ("OpenRGB.exe --noautoconnect --profile Off"), hidden. The schedule is one Windows task that runs
/// "MoorePCMechanic.exe --lights-auto ..." at the off time, the on time, after sign-in and after the PC wakes,
/// and each run works out from the clock whether the lights should be on or off right now.
/// </summary>
public static class LightingService
{
    public const string TaskName = @"Moore PC Mechanic\Lights schedule";
    public const string DefaultDayProfile = "On";
    public const string DefaultNightProfile = "Off";
    public const string DownloadPage = "https://openrgb.org/releases.html";
    private static string HistoryFile => Path.Combine(AppEnv.DataFolder, "lights-history.txt");

    // =====================================================================
    //  Finding OpenRGB and its profiles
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
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>OpenRGB keeps its settings and saved profiles here (per Windows user).</summary>
    public static string ConfigFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenRGB");

    /// <summary>Names of the profiles saved in OpenRGB (the .orp files), sorted.</summary>
    public static List<string> Profiles()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Directory.Exists(ConfigFolder))
                foreach (var f in Directory.EnumerateFiles(ConfigFolder, "*.orp", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }))
                    names.Add(Path.GetFileNameWithoutExtension(f));
        }
        catch { }
        return names.ToList();
    }

    // =====================================================================
    //  Switching the lights
    // =====================================================================

    /// <summary>Loads a saved OpenRGB profile onto every device in it, with no window. Returns a sentence for the status line.</summary>
    public static string Apply(string profile, string who = "You")
    {
        var exe = FindOpenRgb() ?? throw new InvalidOperationException("OpenRGB isn't installed. Get it from openrgb.org, then save an \"On\" and an \"Off\" profile in it.");
        if (string.IsNullOrWhiteSpace(profile)) throw new InvalidOperationException("Pick an OpenRGB profile first.");
        if (Profiles().Count > 0 && !Profiles().Contains(profile, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"OpenRGB has no profile called \"{profile}\". Save one in OpenRGB (Save Profile), then pick it here.");

        var sw = Stopwatch.StartNew();
        var closed = CloseOpenRgbWindow();
        if (closed) WriteHistory($"{who}: closed the open OpenRGB window first (while it's open it keeps control of the motherboard lights)");
        var (code, output) = Run(exe, $"--noautoconnect --profile \"{profile}\"", 90);
        var said = output.Trim();
        // OpenRGB prints "Profile loaded successfully" or "Profile failed to load". Its device-detection log can mention
        // other failures (a controller it can't reach) on a normal run, so only the profile line counts.
        bool failed = code == -1 || said.Contains("failed to load", StringComparison.OrdinalIgnoreCase);
        var line = failed
            ? $"{who}: \"{profile}\" didn't load ({(code == -1 ? "OpenRGB took too long" : FirstLine(said))})"
            : $"{who}: lights set to \"{profile}\" ({sw.Elapsed.TotalSeconds:0} s)";
        WriteHistory(line);
        if (failed) throw new InvalidOperationException(line);
        return $"Lights set to \"{profile}\".";
    }

    /// <summary>
    /// Closes OpenRGB's own window if it's running. While it's open it keeps sending its colors to the motherboard's
    /// light headers, so a profile loaded from the command line works on the Razer gear but not on the case fans.
    /// Asks it to close first (like clicking X); only ends it if it's still there after 5 seconds (for example
    /// minimized to the tray). Returns true if anything was closed.
    /// </summary>
    public static bool CloseOpenRgbWindow()
    {
        bool any = false;
        foreach (var p in Process.GetProcessesByName("OpenRGB"))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                any = true;
                if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow();
                if (!p.WaitForExit(5000)) { p.Kill(); p.WaitForExit(5000); }
            }
            catch { }
            finally { p.Dispose(); }
        }
        if (any) Thread.Sleep(1000); // give the USB lighting controllers a moment to be free
        return any;
    }

    /// <summary>Starts OpenRGB's own window, to make or change profiles.</summary>
    public static void OpenOpenRgb()
    {
        var exe = FindOpenRgb();
        try
        {
            Process.Start(exe != null
                ? new ProcessStartInfo(exe) { UseShellExecute = true }
                : new ProcessStartInfo(DownloadPage) { UseShellExecute = true });
        }
        catch { }
    }

    // =====================================================================
    //  The schedule
    // =====================================================================

    /// <summary>True when the lights should be off at <paramref name="now"/>. Handles windows that cross midnight (1900 to 0700).</summary>
    public static bool IsNight(TimeSpan now, int offMinute, int onMinute)
    {
        int m = (int)now.TotalMinutes % 1440;
        if (offMinute == onMinute) return false;
        return offMinute < onMinute
            ? m >= offMinute && m < onMinute           // e.g. off 0100, on 0700
            : m >= offMinute || m < onMinute;          // e.g. off 1900, on 0700 (crosses midnight)
    }

    /// <summary>"1900" -> 1140 minutes. Returns -1 when it isn't a 24-hour time.</summary>
    public static int ParseHhmm(string? s)
    {
        if (s == null || !Regex.IsMatch(s, @"^\d{3,4}$")) return -1;
        int v = int.Parse(s), h = v / 100, mi = v % 100;
        return h < 24 && mi < 60 ? h * 60 + mi : -1;
    }

    public static string Hhmm(int minute) => $"{minute / 60:00}{minute % 60:00}";

    /// <summary>Builds the task's arguments: --lights-auto --off 1900 --on 0700 --day "On" --night "Off".</summary>
    public static string BuildArgs(int offMinute, int onMinute, string day, string night) =>
        $"--lights-auto --off {Hhmm(offMinute)} --on {Hhmm(onMinute)} --day \"{day}\" --night \"{night}\"";

    /// <summary>Reads --off/--on/--day/--night back out of the command line (the task's arguments or this run's).</summary>
    public static LightsSchedule ParseArgs(IReadOnlyList<string> args)
    {
        string? Val(string key)
        {
            for (int i = 0; i < args.Count - 1; i++)
                if (args[i].Equals(key, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }
        int off = ParseHhmm(Val("--off")), on = ParseHhmm(Val("--on"));
        return new LightsSchedule(true, off < 0 ? 19 * 60 : off, on < 0 ? 7 * 60 : on,
                                  Val("--day") ?? DefaultDayProfile, Val("--night") ?? DefaultNightProfile);
    }

    /// <summary>What the scheduled task runs, with no window: picks the day or night profile from the clock and loads it.</summary>
    public static void RunAuto(IReadOnlyList<string> args)
    {
        try
        {
            var s = ParseArgs(args);
            // 30 seconds of slack, so a run that starts a moment before the switch time still picks the new look.
            bool night = IsNight(DateTime.Now.AddSeconds(30).TimeOfDay, s.OffMinute, s.OnMinute);
            Apply(night ? s.NightProfile : s.DayProfile, "Lights schedule");
        }
        catch (Exception ex)
        {
            if (!ex.Message.StartsWith("Lights schedule:")) WriteHistory("Lights schedule stopped with an error: " + ex.Message);
        }
    }

    public static LightsSchedule GetSchedule()
    {
        var (code, xml) = Run("schtasks.exe", $"/Query /TN \"{TaskName}\" /XML", 30);
        if (code != 0) return new LightsSchedule(false, 19 * 60, 7 * 60, DefaultDayProfile, DefaultNightProfile);
        var m = Regex.Match(xml, @"<Arguments>(.*?)</Arguments>", RegexOptions.Singleline);
        var argText = System.Net.WebUtility.HtmlDecode(m.Success ? m.Groups[1].Value : "");
        return ParseArgs(SplitArgs(argText));
    }

    /// <summary>
    /// Creates (or removes) the Lights schedule task. It runs as you while you're signed in, at the off time, at the on time,
    /// a minute after sign-in and 15 seconds after the PC wakes from sleep (lights often reset on wake). If the PC was off at
    /// the switch time, it runs as soon as it's back. Also removes the "RGB On/Off" tasks made by hand in PowerShell, so the
    /// two don't fight. Needs admin.
    /// </summary>
    public static string SetSchedule(bool on, int offMinute, int onMinute, string day, string night)
    {
        var replaced = RemoveHandMadeTasks();
        if (!on)
        {
            Run("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F", 30);
            return "Lights schedule turned off." + Replaced(replaced);
        }
        if (offMinute == onMinute) throw new InvalidOperationException("The off and on times are the same. Pick two different times.");

        var exe = UpdateService.CurrentExePath;
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        string Esc(string s) => System.Security.SecurityElement.Escape(s) ?? "";
        var offAt = DateTime.Today.AddMinutes(offMinute);
        var onAt = DateTime.Today.AddMinutes(onMinute);
        var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.4"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>Lights schedule by Moore PC Mechanic: loads the OpenRGB profile ""{Esc(night)}"" at {Hhmm(offMinute)} and ""{Esc(day)}"" at {Hhmm(onMinute)}, and puts the right one back after sign-in and after the PC wakes. History: Documents\Moore PC Mechanic\lights-history.txt</Description></RegistrationInfo>
  <Triggers>
    <CalendarTrigger>
      <StartBoundary>{offAt:yyyy-MM-ddTHH:mm:ss}</StartBoundary>
      <Enabled>true</Enabled>
      <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>
    </CalendarTrigger>
    <CalendarTrigger>
      <StartBoundary>{onAt:yyyy-MM-ddTHH:mm:ss}</StartBoundary>
      <Enabled>true</Enabled>
      <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>
    </CalendarTrigger>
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
      <RunLevel>HighestAvailable</RunLevel>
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
    <Exec><Command>{Esc(exe)}</Command><Arguments>{Esc(BuildArgs(offMinute, onMinute, day, night))}</Arguments></Exec>
  </Actions>
</Task>";
        var file = Path.Combine(Path.GetTempPath(), "MoorePCMechanic-lights.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        var (code, output) = Run("schtasks.exe", $"/Create /TN \"{TaskName}\" /XML \"{file}\" /F", 30);
        try { File.Delete(file); } catch { }
        if (code != 0) throw new InvalidOperationException(output.Trim());
        return $"Lights schedule is on: \"{night}\" at {Hhmm(offMinute)}, \"{day}\" at {Hhmm(onMinute)}, and the right one again after sign-in and after the PC wakes." + Replaced(replaced);
    }

    /// <summary>Names of scheduled tasks made by hand (PowerShell) that run OpenRGB, like "RGB Off 1900" / "RGB On 0700".</summary>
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
        if (removed.Count > 0) WriteHistory("Removed the hand-made schedule task(s) " + string.Join(", ", removed) + " (the app's Lights schedule does the same job)");
        return removed;
    }

    private static string Replaced(List<string> removed) =>
        removed.Count == 0 ? "" : $" Replaced your earlier task{(removed.Count == 1 ? "" : "s")}: {string.Join(", ", removed)}.";

    // =====================================================================
    //  History and helpers
    // =====================================================================

    private static void WriteHistory(string line)
    {
        try { File.AppendAllText(HistoryFile, $"{DateTime.Now:yyyy-MM-dd HHmm}  {line}{Environment.NewLine}"); } catch { }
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

    /// <summary>Splits a command line the way Windows does for simple cases (spaces, double quotes).</summary>
    public static List<string> SplitArgs(string s) =>
        Regex.Matches(s, "\"([^\"]*)\"|(\\S+)").Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).ToList();

    private static (int Code, string Output) Run(string exe, string args, int timeoutSeconds) =>
        TuneUpService.Run(exe, args, timeoutSeconds);

    private static string FirstLine(string s) => s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "unknown error";
}
