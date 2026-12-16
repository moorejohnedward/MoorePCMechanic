// Moore PC Mechanic - protected copy for scheduled tasks
//
// The weekly tune-up, the security-pause resume, the Printer guard and the Lights schedule run from
// Windows Task Scheduler with admin rights. If those tasks started the .exe you downloaded (in a folder you can write to), any
// program running as you could swap that file and get admin rights the next time the task ran.
// So the tasks start a copy in C:\Program Files\Moore PC Mechanic instead, where only
// administrators can change files. The copy is refreshed whenever the app runs as admin.

using System;
using System.IO;
using System.Security.Cryptography;

namespace MoorePCMechanic.Services;

public static class ProtectedCopy
{
    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Moore PC Mechanic");

    public static string ExePath => Path.Combine(Folder, "MoorePCMechanic.exe");

    public static bool IsRunningFromIt =>
        string.Equals(Path.GetFullPath(UpdateService.CurrentExePath), Path.GetFullPath(ExePath), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Needs admin. Makes sure the protected copy exists and matches the running .exe, then returns its path.
    /// Scheduled tasks that run with admin rights must point at this path, never at <see cref="UpdateService.CurrentExePath"/>.
    /// </summary>
    public static string Refresh()
    {
        if (IsRunningFromIt) return ExePath;
        if (!AppEnv.IsAdmin())
            throw new UnauthorizedAccessException("Admin mode is needed to set up scheduled tasks.");

        Directory.CreateDirectory(Folder); // inherits Program Files permissions: everyone can run it, only admins can change it
        var src = UpdateService.CurrentExePath;
        if (File.Exists(ExePath) && SameFile(src, ExePath)) return ExePath;

        var tmp = ExePath + ".new";
        File.Copy(src, tmp, true);
        try
        {
            File.Move(tmp, ExePath, true);
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && File.Exists(ExePath))
        {
            // A scheduled task is running the old copy right now. Keep it; the next admin start refreshes it.
            try { File.Delete(tmp); } catch { }
        }
        return ExePath;
    }

    /// <summary>
    /// Runs at startup when the app has admin rights: moves tasks made by older versions (which pointed at the
    /// downloaded .exe) over to the protected copy, and keeps the copy up to date after an update. Never throws.
    /// </summary>
    public static void UpgradeScheduledTasks()
    {
        if (!AppEnv.IsAdmin() || IsRunningFromIt) return;
        try
        {
            var (on, day, hour) = TuneUpService.GetSchedule();
            if (on) TuneUpService.SetSchedule(true, day, hour);
        }
        catch { }
        try { SecurityService.RefreshResumeTask(); } catch { }
        try { if (PrinterService.GuardIsOn()) PrinterService.SetGuard(true); } catch { }
        try { LightingService.RefreshTask(); } catch { }
    }

    private static bool SameFile(string a, string b)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        if (fa.Length != fb.Length) return false;
        using var sa = File.OpenRead(a);
        using var sb = File.OpenRead(b);
        return SHA256.HashData(sa).AsSpan().SequenceEqual(SHA256.HashData(sb));
    }
}
