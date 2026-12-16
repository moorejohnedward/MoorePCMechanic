using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MoorePCMechanic.Services;

/// <summary>Saved in Documents\Moore PC Mechanic\screensaver.json. Times are minutes after midnight.</summary>
public sealed class ScreensaverConfig
{
    public bool Enabled { get; set; }
    public int OnMinute { get; set; } = 19 * 60;
    public int OffMinute { get; set; } = 7 * 60;
    public int IdleMinutes { get; set; } = 5;
    /// <summary>Full path of the .scr file, or empty to use whatever Windows has now.</summary>
    public string Saver { get; set; } = "";
    public bool KeepAwake { get; set; }
    /// <summary>False until the settings are saved from the tab once, so the Keep awake box can start ticked the first time.</summary>
    public bool SavedOnce { get; set; }
    /// <summary>Sleep and hibernate timeouts (seconds, plugged in) from before Keep awake was ticked, so unticking puts them back.</summary>
    public uint? SleepBefore { get; set; }
    public uint? HibernateBefore { get; set; }
    /// <summary>The power plan those two belong to.</summary>
    public string? PlanBefore { get; set; }
    public bool RemoteOn { get; set; }
    public int RemotePort { get; set; } = 8791;
}

/// <summary>A hand-made "on" or "off" (from the tab or the phone page). It wins until the next scheduled time.</summary>
public sealed record ScreensaverOverride(bool On, DateTime At);

/// <summary>What the screensaver is doing right now.</summary>
public sealed record ScreensaverStatus(bool Enabled, bool Running, bool Locked, bool PasswordOnResume, string? Saver, int IdleMinutes);

/// <summary>
/// The Windows screensaver on a timetable, with on/off from a phone (see ScreensaverService.Remote.cs).
///
/// "On" means Windows' own screensaver is allowed to start after N minutes without mouse or keyboard. "Off" means it's
/// stopped and not allowed to start. The schedule only flips that switch, so it never covers the screen while someone
/// is working (in person or through remote desktop): their mouse and keyboard keep resetting Windows' idle clock.
/// Nothing here can get past the lock screen: if Windows asks for a password after the screensaver, it still does.
/// </summary>
public static partial class ScreensaverService
{
    public const string TaskName = @"Moore PC Mechanic\Screensaver schedule";

    private static string ConfigFile => Path.Combine(AppEnv.DataFolder, "screensaver.json");
    private static string HistoryFile => Path.Combine(AppEnv.DataFolder, "screensaver-history.txt");

    /// <summary>Things that belong to this PC only and shouldn't be in a backed-up Documents folder (the phone key, the last override).</summary>
    private static string LocalFolder
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moore PC Mechanic");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>Exists while a change waits for the PC to be unlocked; holds "on" or "off".</summary>
    private static string PendingFile => Path.Combine(LocalFolder, "screensaver-pending.txt");
    private static string OverrideFile => Path.Combine(LocalFolder, "screensaver-override.json");

    // =====================================================================
    //  Saved settings
    // =====================================================================

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static ScreensaverConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigFile) && JsonSerializer.Deserialize<ScreensaverConfig>(ReadWhole(ConfigFile), Json) is { } c)
            {
                c.OnMinute = Math.Clamp(c.OnMinute, 0, 1439);
                c.OffMinute = Math.Clamp(c.OffMinute, 0, 1439);
                c.IdleMinutes = Math.Clamp(c.IdleMinutes, 1, 120);
                if (c.RemotePort is < 1024 or > 65535) c.RemotePort = 8791;
                return c;
            }
        }
        catch { }
        return new ScreensaverConfig();
    }

    public static void SaveConfig(ScreensaverConfig c) => WriteWhole(ConfigFile, JsonSerializer.Serialize(c, Json));

    /// <summary>Writes through a temp file, so the background helper never reads a half-written one.</summary>
    private static void WriteWhole(string file, string text)
    {
        var tmp = $"{file}.{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, text);
        Retry(() => { File.Move(tmp, file, overwrite: true); return true; });
    }

    private static string ReadWhole(string file) => Retry(() => File.ReadAllText(file));

    /// <summary>The window and the background helper share these files; if both touch one at the same moment, try again shortly.</summary>
    private static T Retry<T>(Func<T> act)
    {
        for (int i = 0; ; i++)
        {
            try { return act(); }
            catch (Exception ex) when (i < 20 && (ex is IOException or UnauthorizedAccessException)) { Thread.Sleep(50); }
        }
    }

    public static ScreensaverOverride? LoadOverride()
    {
        try { return File.Exists(OverrideFile) ? JsonSerializer.Deserialize<ScreensaverOverride>(ReadWhole(OverrideFile), Json) : null; }
        catch { return null; }
    }

    private static void SaveOverride(ScreensaverOverride? o)
    {
        try
        {
            if (o == null) File.Delete(OverrideFile);
            else WriteWhole(OverrideFile, JsonSerializer.Serialize(o, Json));
        }
        catch { }
    }

    // =====================================================================
    //  The timetable (plain arithmetic, covered by the smoke test)
    // =====================================================================

    /// <summary>True when <paramref name="minute"/> is between the on time and the off time. Works across midnight (1900 to 0700).</summary>
    public static bool InWindow(int on, int off, double minute) =>
        on < off ? minute >= on && minute < off : minute >= on || minute < off;

    /// <summary>The latest scheduled on or off time at or before <paramref name="now"/>.</summary>
    public static DateTime LastSwitch(int on, int off, DateTime now)
    {
        DateTime Latest(int minute)
        {
            var t = now.Date.AddMinutes(minute);
            return t <= now ? t : t.AddDays(-1);
        }
        var a = Latest(on);
        var b = Latest(off);
        return a > b ? a : b;
    }

    /// <summary>
    /// Should the screensaver be on at <paramref name="now"/>? A hand-made on/off wins until the next scheduled time.
    /// Null means nothing decides it (no schedule and no override), so Windows' setting is left alone.
    /// </summary>
    public static bool? Wanted(ScreensaverConfig c, ScreensaverOverride? o, DateTime now)
    {
        if (!c.Enabled) return o?.On;
        if (o != null && o.At <= now && o.At >= LastSwitch(c.OnMinute, c.OffMinute, now)) return o.On;
        return InWindow(c.OnMinute, c.OffMinute, now.TimeOfDay.TotalMinutes);
    }

    // =====================================================================
    //  Windows' screensaver settings
    // =====================================================================

    private const uint SPI_GETSCREENSAVETIMEOUT = 0x000E, SPI_SETSCREENSAVETIMEOUT = 0x000F,
                       SPI_GETSCREENSAVEACTIVE = 0x0010, SPI_SETSCREENSAVEACTIVE = 0x0011,
                       SPI_GETSCREENSAVERRUNNING = 0x0072,
                       SPI_GETSCREENSAVESECURE = 0x0076, SPI_SETSCREENSAVESECURE = 0x0077,
                       SPIF_UPDATEINIFILE = 0x01;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref int value, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoSet(uint action, uint param, IntPtr value, uint flags);

    private static int SpiGet(uint action)
    {
        int v = 0;
        return SystemParametersInfo(action, 0, ref v, 0) ? v : 0;
    }

    private static void SpiSet(uint action, uint param, string what)
    {
        if (!SystemParametersInfoSet(action, param, IntPtr.Zero, SPIF_UPDATEINIFILE))
            throw new InvalidOperationException($"Windows refused to change {what} ({new System.ComponentModel.Win32Exception().Message})");
    }

    private const string DesktopKey = @"Control Panel\Desktop";

    /// <summary>The screensaver picked in Windows, or null for "(None)".</summary>
    public static string? CurrentSaver()
    {
        using var k = Registry.CurrentUser.OpenSubKey(DesktopKey);
        var path = k?.GetValue("SCRNSAVE.EXE") as string;
        path = string.IsNullOrWhiteSpace(path) ? null : Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        return path != null && File.Exists(path) ? path : null;
    }

    private static readonly Dictionary<string, string> FriendlyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["scrnsave"] = "Blank (black screen)", ["Bubbles"] = "Bubbles", ["Mystify"] = "Mystify",
        ["PhotoScreensaver"] = "Photos", ["Ribbons"] = "Ribbons", ["ssText3d"] = "3D Text",
    };

    public static string SaverName(string? path)
    {
        if (path == null) return "none picked";
        var n = Path.GetFileNameWithoutExtension(path);
        return FriendlyNames.TryGetValue(n, out var f) ? f : n;
    }

    /// <summary>Screensavers installed on this PC (Windows' own folder, plus the one in use if it lives somewhere else). Blank comes first.</summary>
    public static List<(string Name, string Path)> Installed()
    {
        var files = new List<string>();
        try { files.AddRange(Directory.EnumerateFiles(Environment.SystemDirectory, "*.scr")); } catch { }
        // Windows sometimes stores the short or differently-cased path, so compare by file name
        if (CurrentSaver() is { } cur && !files.Any(f => Path.GetFileName(f).Equals(Path.GetFileName(cur), StringComparison.OrdinalIgnoreCase))) files.Add(cur);
        return files.Select(f => (Name: SaverName(f), Path: f)).OrderBy(f => f.Name.StartsWith("Blank") ? 0 : 1).ThenBy(f => f.Name).ToList();
    }

    public static ScreensaverStatus Status()
    {
        var saver = CurrentSaver();
        return new ScreensaverStatus(
            saver != null && (Pending() ?? SpiGet(SPI_GETSCREENSAVEACTIVE) != 0),
            IsRunning(), IsLocked(), SpiGet(SPI_GETSCREENSAVESECURE) != 0, saver,
            Math.Max(1, (int)Math.Round(SpiGet(SPI_GETSCREENSAVETIMEOUT) / 60.0)));
    }

    /// <summary>The "ask for a password when the screensaver ends" box, the same setting as in Windows' own screensaver window.</summary>
    public static void SetPasswordOnResume(bool on)
    {
        SpiSet(SPI_SETSCREENSAVESECURE, on ? 1u : 0u, "the password setting");
        WriteHistory("You: " + (on ? "ask for a password when the screensaver ends" : "don't ask for a password when the screensaver ends"));
    }

    /// <summary>The change that waits for the PC to be unlocked, or null.</summary>
    private static bool? Pending()
    {
        try { return File.Exists(PendingFile) ? ReadWhole(PendingFile).Trim() == "on" : null; }
        catch { return null; }
    }

    /// <summary>
    /// Allows (or stops allowing) the screensaver to start by itself. Windows refuses any change to these settings while
    /// a screensaver is showing or the monitors are asleep, and keeps refusing until the mouse or keyboard is used, so the
    /// mouse is nudged. At the lock screen a nudge does nothing (Windows ignores it there, as it should). Then the change
    /// is noted, and made as soon as the PC is unlocked, by the schedule task's unlock trigger or the phone page's helper.
    /// Returns false in that case.
    /// </summary>
    private static bool SetEnabled(bool on, ScreensaverConfig c)
    {
        InvalidOperationException? refused = null;
        for (int i = 0; i < 12; i++) // right after a screensaver closes, Windows needs a second or two to switch back
        {
            try
            {
                WriteEnabled(on, c);
                try { File.Delete(PendingFile); } catch { }
                return true;
            }
            catch (InvalidOperationException ex) { refused = ex; }
            if (IsLocked()) break;
            if (!IsRunning()) NudgeMouse();
            Thread.Sleep(300);
        }
        if (!IsLocked() && !IsRunning()) throw refused!;
        WriteWhole(PendingFile, on ? "on" : "off");
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput // INPUT with its mouse member; the runtime pads it the way Windows expects on 64-bit
    {
        public uint Type;
        public MouseData Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData { public int Dx, Dy; public uint Data, Flags, Time; public IntPtr Extra; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, MouseInput[] inputs, int size);

    /// <summary>One pixel right and back, so Windows notices that its idle time is over.</summary>
    private static void NudgeMouse()
    {
        const uint MOUSEEVENTF_MOVE = 0x0001;
        SendInput(2, new[]
        {
            new MouseInput { Mouse = new MouseData { Dx = 1, Flags = MOUSEEVENTF_MOVE } },
            new MouseInput { Mouse = new MouseData { Dx = -1, Flags = MOUSEEVENTF_MOVE } },
        }, Marshal.SizeOf<MouseInput>());
    }

    private static void WriteEnabled(bool on, ScreensaverConfig c)
    {
        if (on)
        {
            var saver = File.Exists(c.Saver) ? c.Saver : CurrentSaver() ?? Installed().Select(s => s.Path).FirstOrDefault()
                ?? throw new InvalidOperationException("No screensavers were found on this PC.");
            using (var k = Registry.CurrentUser.CreateSubKey(DesktopKey)) k.SetValue("SCRNSAVE.EXE", saver, RegistryValueKind.String);
            SpiSet(SPI_SETSCREENSAVETIMEOUT, (uint)c.IdleMinutes * 60, "the screensaver's wait time");
        }
        SpiSet(SPI_SETSCREENSAVEACTIVE, on ? 1u : 0u, "the screensaver");
    }

    // =====================================================================
    //  Start and stop it now
    // =====================================================================

    private const uint WM_SYSCOMMAND = 0x0112;
    private const int SC_SCREENSAVE = 0xF140;

    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    /// <summary>Screensaver programs (*.scr) running for this Windows sign-in.</summary>
    private static List<Process> SaverProcesses()
    {
        int session;
        using (var me = Process.GetCurrentProcess()) session = me.SessionId;
        var list = new List<Process>();
        foreach (var p in Process.GetProcesses())
        {
            bool keep = false;
            try { keep = p.SessionId == session && p.ProcessName.EndsWith(".scr", StringComparison.OrdinalIgnoreCase); } catch { }
            if (keep) list.Add(p); else p.Dispose();
        }
        return list;
    }

    public static bool IsRunning()
    {
        if (SpiGet(SPI_GETSCREENSAVERRUNNING) != 0) return true;
        var ps = SaverProcesses();
        foreach (var p in ps) p.Dispose();
        return ps.Count > 0;
    }

    private static bool WaitFor(Func<bool> done, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (!done())
        {
            if (sw.ElapsedMilliseconds > ms) return false;
            Thread.Sleep(150);
        }
        return true;
    }

    /// <summary>Starts the screensaver straight away. Returns null when it worked, otherwise why not.</summary>
    private static string? StartNow()
    {
        if (IsRunning()) return null;
        if (IsLocked()) return "the PC is locked, so the lock screen is showing instead";
        PostMessage(GetDesktopWindow(), WM_SYSCOMMAND, (IntPtr)SC_SCREENSAVE, IntPtr.Zero);
        if (WaitFor(IsRunning, 4000)) return null;

        // Windows ignored the request. Run the screensaver file itself, but not when a password is wanted afterwards:
        // started this way Windows wouldn't lock the PC when it ends.
        if (SpiGet(SPI_GETSCREENSAVESECURE) != 0) return "Windows didn't start it right away; it starts on its own after the wait time";
        if (CurrentSaver() is not { } saver) return "no screensaver is picked";
        // Which file is the screensaver is a setting any program can change, so with admin rights only Windows' own are started.
        if (AppEnv.IsAdmin() && !string.Equals(Path.GetDirectoryName(Path.GetFullPath(saver)), Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase))
            return "Windows didn't start it right away; it starts on its own after the wait time";
        try { Process.Start(new ProcessStartInfo(saver, "/s") { UseShellExecute = false })?.Dispose(); }
        catch (Exception ex) { return ex.Message; }
        return WaitFor(IsRunning, 4000) ? null : "the screensaver closed again right away";
    }

    /// <summary>Ends a running screensaver. If Windows asks for a password afterwards, the lock screen shows as usual.</summary>
    private static bool StopNow()
    {
        foreach (var p in SaverProcesses())
        {
            using (p)
            {
                try
                {
                    if (!p.CloseMainWindow() || !p.WaitForExit(1500)) p.Kill();
                    p.WaitForExit(2000);
                }
                catch { }
            }
        }
        return WaitFor(() => !IsRunning(), 2000);
    }

    /// <summary>
    /// "Turn on now" from the tab or the phone: the screensaver starts and stays allowed until the next scheduled time.
    /// Returns a sentence for the status line.
    /// </summary>
    public static string TurnOn(string who, bool startNow = true)
    {
        var c = LoadConfig();
        // Already on the screen (Windows takes no changes then), and it's allowed to be: nothing to change.
        if (!(IsRunning() && Status().Enabled)) SetEnabled(true, c);
        SaveOverride(new ScreensaverOverride(true, DateTime.Now));
        var why = startNow ? StartNow() : null;
        WriteHistory($"{who}: turned on" + (why != null ? $" ({why})" : ""));
        return why != null ? $"Screensaver is on, but not showing yet: {why}."
             : "Screensaver is on" + Until(c, " until the schedule turns it off at {0}") + ".";
    }

    /// <summary>"Turn off": ends it and keeps it from starting until the next scheduled time.</summary>
    public static string TurnOff(string who)
    {
        var c = LoadConfig();
        bool stopped = StopNow(); // first: Windows takes no changes while it's showing
        bool done = SetEnabled(false, c);
        SaveOverride(new ScreensaverOverride(false, DateTime.Now));
        WriteHistory($"{who}: turned off" + (!stopped ? " (but it was still showing)" : !done ? " (the PC is at its lock screen)" : ""));
        return !stopped ? "It won't start again, but Windows didn't let the app close the one that's showing. Move the mouse to end it."
             : "Screensaver is off" + Until(c, " until the schedule turns it back on at {0}", forOn: true) + ".";
    }

    private static string Until(ScreensaverConfig c, string text, bool forOn = false) =>
        c.Enabled ? string.Format(text, LightingService.Hhmm(forOn ? c.OnMinute : c.OffMinute)) : "";

    // =====================================================================
    //  Is the PC locked?
    // =====================================================================

    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr p);

    public static bool IsLocked()
    {
        const int WTS_CURRENT_SESSION = -1, WTSSessionInfoEx = 25;
        if (!WTSQuerySessionInformation(IntPtr.Zero, WTS_CURRENT_SESSION, WTSSessionInfoEx, out var p, out var bytes)) return false;
        try
        {
            // WTSINFOEX: DWORD Level (=1), 4 bytes padding, then { ULONG SessionId; int State; LONG SessionFlags; ... }. Flags 0 = locked.
            return bytes >= 20 && Marshal.ReadInt32(p) == 1 && Marshal.ReadInt32(p, 16) == 0;
        }
        finally { WTSFreeMemory(p); }
    }

    // =====================================================================
    //  Keep the PC awake, so remote desktop can always reach it
    // =====================================================================

    private static Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static Guid SleepAfter = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    private static Guid HibernateAfter = new("9d7815a6-7ee4-497e-8888-515a05f02364");

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);

    private static Guid ActivePlan()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0) throw new InvalidOperationException("Windows didn't say which power plan is in use.");
        try { return Marshal.PtrToStructure<Guid>(p); }
        finally { LocalFree(p); }
    }

    /// <summary>Plugged-in sleep and hibernate times in seconds (0 = never, null = couldn't read).</summary>
    public static (uint? Sleep, uint? Hibernate) SleepTimes()
    {
        try
        {
            var plan = ActivePlan();
            uint? Read(ref Guid setting) => PowerReadACValueIndex(IntPtr.Zero, ref plan, ref SubSleep, ref setting, out var v) == 0 ? v : null;
            return (Read(ref SleepAfter), Read(ref HibernateAfter));
        }
        catch { return (null, null); }
    }

    private static void WriteSleepTimes(Guid plan, uint? sleep, uint? hibernate)
    {
        if (sleep is { } s && PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref SubSleep, ref SleepAfter, s) is var e && e != 0)
            throw new InvalidOperationException("Windows refused to change the sleep time: " + new System.ComponentModel.Win32Exception((int)e).Message);
        if (hibernate is { } h) PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref SubSleep, ref HibernateAfter, h); // PCs without hibernate say no; that's fine
        if (ActivePlan() == plan) PowerSetActiveScheme(IntPtr.Zero, ref plan); // makes Windows use the new values now
    }

    /// <summary>
    /// Ticked: the PC never sleeps or hibernates on its own while plugged in. Unticked: the times from before are put back.
    /// Changes <paramref name="c"/>; the caller saves it.
    /// </summary>
    private static void ApplyKeepAwake(ScreensaverConfig c, bool on)
    {
        if (on)
        {
            var (sleep, hib) = SleepTimes();
            if (sleep == 0 && hib is 0 or null) { c.KeepAwake = true; return; }
            var plan = ActivePlan();
            if (c.SleepBefore == null || c.PlanBefore != plan.ToString()) (c.SleepBefore, c.HibernateBefore, c.PlanBefore) = (sleep, hib, plan.ToString());
            WriteSleepTimes(plan, 0, 0);
            WriteHistory("Sleep turned off while plugged in, so the PC stays reachable");
        }
        else if (c.KeepAwake && c.SleepBefore != null && Guid.TryParse(c.PlanBefore, out var plan))
        {
            WriteSleepTimes(plan, c.SleepBefore, c.HibernateBefore);
            (c.SleepBefore, c.HibernateBefore, c.PlanBefore) = (null, null, null);
            WriteHistory("Sleep time put back to what it was");
        }
        c.KeepAwake = on;
    }

    // =====================================================================
    //  The schedule
    // =====================================================================

    /// <summary>What the scheduled task runs, with no window: puts the screensaver the way it should be at this time.</summary>
    public static void RunAuto()
    {
        try
        {
            var c = LoadConfig();
            // 30 seconds of slack, so a run that starts a moment before a switch time still counts as that time.
            var now = DateTime.Now.AddSeconds(30);
            if (c.Enabled) ApplyWanted(c, now, $"Schedule ({LightingService.Hhmm(now.Hour * 60 + now.Minute)})");
            if (c.KeepAwake) { ApplyKeepAwake(c, true); SaveConfig(c); } // in case the power plan was switched since
        }
        catch (Exception ex) { WriteHistory("Schedule didn't work: " + ex.Message); }
    }

    private static void ApplyWanted(ScreensaverConfig c, DateTime now, string who)
    {
        if (Wanted(c, LoadOverride(), now) is not { } on) return;
        var s = Status();
        bool already = Pending() == null && s.Enabled == on && (on
            ? s.Running || (s.IdleMinutes == c.IdleMinutes && (c.Saver == "" || string.Equals(Path.GetFileName(c.Saver), Path.GetFileName(s.Saver), StringComparison.OrdinalIgnoreCase)))
            : !s.Running);
        if (already) return; // the task also runs at every unlock, when there's usually nothing to do
        if (!on) StopNow();
        SetEnabled(on, c);
        WriteHistory($"{who}: " + (on ? $"on, starts after {Minutes(c.IdleMinutes)} without mouse or keyboard" : "off"));
    }

    /// <summary>
    /// The phone page's helper calls this every couple of seconds: makes a change that was waiting for the PC to be
    /// unlocked, and until then ends a screensaver that was turned off but started again behind the lock screen.
    /// </summary>
    public static void FinishPending()
    {
        if (Pending() is not { } on) return;
        if (!on && IsRunning()) StopNow();
        if (IsLocked() || IsRunning()) return;
        try { SetEnabled(on, LoadConfig()); } catch { } // next time
    }

    public static string Minutes(int n) => n == 1 ? "1 minute" : $"{n} minutes";

    public static bool ScheduleTaskExists() => TaskExists(TaskName);

    /// <summary>Saves the times and creates (or removes) the Windows task. Runs as you, without admin rights.</summary>
    public static string SaveSchedule(ScreensaverConfig c, bool keepAwake)
    {
        if (c.Enabled && c.OnMinute == c.OffMinute) throw new InvalidOperationException("The on and off times are the same. Change one of them.");

        // The task first: if Windows says no, nothing else has changed yet.
        if (c.Enabled)
        {
            string Daily(int minute) => $@"
    <CalendarTrigger>
      <StartBoundary>{DateTime.Today.AddMinutes(minute):yyyy-MM-ddTHH:mm:ss}</StartBoundary>
      <Enabled>true</Enabled>
      <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>
    </CalendarTrigger>";
            CreateTask(TaskName, "--screensaver-auto",
                $"Screensaver on at {LightingService.Hhmm(c.OnMinute)} and off at {LightingService.Hhmm(c.OffMinute)}, by Moore PC Mechanic. Settings: Documents\\Moore PC Mechanic\\screensaver.json. History: screensaver-history.txt",
                Daily(c.OnMinute) + Daily(c.OffMinute) + LogonTrigger("PT20S") + $@"
    <SessionStateChangeTrigger>
      <Enabled>true</Enabled>
      <StateChange>SessionUnlock</StateChange>
      <UserId>{Esc(Me)}</UserId>
    </SessionStateChangeTrigger>", "PT5M");
        }
        else if (ScheduleTaskExists()) DeleteTask(TaskName);

        ApplyKeepAwake(c, keepAwake);
        c.SavedOnce = true;
        SaveConfig(c);
        if (!c.Enabled)
        {
            WriteHistory("Schedule turned off");
            return "Saved. The schedule is off, so the screensaver stays the way it is now.";
        }
        SaveOverride(null); // new times start fresh
        var times = $"on at {LightingService.Hhmm(c.OnMinute)}, off at {LightingService.Hhmm(c.OffMinute)}";
        WriteHistory("Schedule saved: " + times);
        ApplyWanted(c, DateTime.Now, "Schedule");
        return $"Schedule is on: {times}, every day.";
    }

    // ---------- Windows tasks (always without admin rights: they run from wherever the app's .exe is) ----------

    private static string Esc(string s) => System.Security.SecurityElement.Escape(s) ?? "";
    private static string Me => System.Security.Principal.WindowsIdentity.GetCurrent().Name;

    private static string LogonTrigger(string delay) => $@"
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{Esc(Me)}</UserId>
      <Delay>{delay}</Delay>
    </LogonTrigger>";

    private static void CreateTask(string name, string args, string description, string triggers, string timeLimit)
    {
        var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.4"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>{Esc(description)}</Description></RegistrationInfo>
  <Triggers>{triggers}
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{Esc(Me)}</UserId>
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
    <ExecutionTimeLimit>{timeLimit}</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec><Command>{Esc(UpdateService.CurrentExePath)}</Command><Arguments>{Esc(args)}</Arguments></Exec>
  </Actions>
</Task>";
        var (code, output) = Safe.CreateTask(name, xml);
        if (code != 0) throw TaskProblem(output);
    }

    private static void DeleteTask(string name)
    {
        var (code, output) = TuneUpService.Run("schtasks.exe", $"/Delete /TN \"{name}\" /F", 30);
        if (code != 0) throw TaskProblem(output);
    }

    /// <summary>Without admin rights, the usual reason Windows says no is the missing rights, so the tab can offer to restart as admin.</summary>
    private static Exception TaskProblem(string output) =>
        AppEnv.IsAdmin() ? new InvalidOperationException(output.Trim()) : new UnauthorizedAccessException(output.Trim());

    private static bool TaskExists(string name) => TuneUpService.Run("schtasks.exe", $"/Query /TN \"{name}\"", 30).Code == 0;

    // =====================================================================
    //  History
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
}
