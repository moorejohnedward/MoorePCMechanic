using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MoorePCMechanic.Services;

/// <summary>
/// The app often runs with admin rights, next to programs that don't. Everything here keeps those programs from using
/// the app to get admin rights themselves: Windows tools are started by full path, PowerShell only loads Windows' own
/// modules, files that get admin power are kept where only administrators can change them, and cleanup checks what it
/// is really deleting. Use these instead of Process.Start, the temp folder and File.Delete in anything that can run as admin.
/// </summary>
public static class Safe
{
    // =====================================================================
    //  Starting programs
    // =====================================================================

    private static string System32 => Environment.SystemDirectory;

    /// <summary>
    /// Full path of one of Windows' own tools. Started by name alone, Windows looks in the app's own folder first, so a
    /// file called sc.exe dropped into Downloads next to the app would run with the app's rights.
    /// </summary>
    public static string SystemExe(string name)
    {
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";
        if (name != Path.GetFileName(name)) throw new ArgumentException("Only the name of a Windows tool: " + name);
        var dir = name.ToLowerInvariant() switch
        {
            "powershell.exe" => Path.Combine(System32, "WindowsPowerShell", "v1.0"),
            "explorer.exe" => Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            _ => System32,
        };
        var path = Path.Combine(dir, name);
        return File.Exists(path) ? path : throw new FileNotFoundException($"Windows' {name} is missing.", path);
    }

    /// <summary>Runs a program with no window and returns its exit code and output. A bare name means one of Windows' own tools.</summary>
    public static (int Code, string Output) Run(string exe, string args, int timeoutSeconds) =>
        Run(exe, psi => psi.Arguments = args, timeoutSeconds);

    /// <summary>The same, for arguments that came from somewhere else (service, account or printer names): each is passed as one piece, whatever is in it.</summary>
    public static (int Code, string Output) RunArgs(string exe, int timeoutSeconds, params string[] args) =>
        Run(exe, psi => { foreach (var a in args) psi.ArgumentList.Add(a); }, timeoutSeconds);

    private static (int Code, string Output) Run(string exe, Action<ProcessStartInfo> addArgs, int timeoutSeconds)
    {
        bool own = !Path.IsPathFullyQualified(exe);
        var psi = new ProcessStartInfo(own ? SystemExe(exe) : exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        if (own) psi.WorkingDirectory = System32;
        addArgs(psi);
        CleanEnvironment(psi);
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutSeconds * 1000)) { try { p.Kill(true); } catch { } return (-1, "timed out"); }
        return (p.ExitCode, outTask.Result + errTask.Result);
    }

    /// <summary>Any program can set these for your account, and they make .NET programs (PowerShell is one) load extra code.</summary>
    private static void CleanEnvironment(ProcessStartInfo psi)
    {
        foreach (var name in psi.Environment.Keys.ToList())
            if (new[] { "COR_", "CORECLR_", "COMPLUS_", "DOTNET_" }.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                psi.Environment.Remove(name);
    }

    /// <summary>
    /// Runs a PowerShell script with no window. PowerShell normally looks for commands in your Documents folder before
    /// Windows' own folder; here it only sees Windows' own.
    /// </summary>
    public static (int Code, string Output) PowerShell(string script, int timeoutSeconds) =>
        Run("powershell.exe", PowerShellArgs(script), timeoutSeconds);

    public static string PowerShellArgs(string script) =>
        "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(
            "$env:PSModulePath = \"$PSHOME\\Modules\"; $ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'; " + script));

    /// <summary>
    /// Text as a PowerShell string that can't end early. PowerShell also takes curly quotes as quotes, so a printer
    /// called "Bob’s printer" has to have those doubled too, not only the straight ones.
    /// </summary>
    public static string PsQuote(string s)
    {
        var sb = new StringBuilder("'");
        foreach (var c in s)
        {
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B') sb.Append(c);
            sb.Append(c);
        }
        return sb.Append('\'').ToString();
    }

    /// <summary>
    /// Opens a web page, a Settings page or a folder. With admin rights it's handed to the Windows desktop, which opens it
    /// with normal rights, because what opens a link is a setting that any program can change.
    /// </summary>
    public static void Open(string target)
    {
        try
        {
            if (target.Contains('"')) return;
            if (AppEnv.IsAdmin()) Process.Start(new ProcessStartInfo(SystemExe("explorer.exe"), $"\"{target}\"") { UseShellExecute = false })?.Dispose();
            else Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch { }
    }

    /// <summary>Restarts the PC in 5 seconds.</summary>
    public static void RestartPc()
    {
        try { Process.Start(new ProcessStartInfo(SystemExe("shutdown.exe"), "/r /t 5") { CreateNoWindow = true, UseShellExecute = false })?.Dispose(); } catch { }
    }

    // =====================================================================
    //  Files that get admin power
    // =====================================================================

    /// <summary>
    /// A new, empty folder for files that are about to be run or given to Windows. With admin rights it's inside
    /// C:\Program Files\Moore PC Mechanic, so nothing without admin rights can swap a file between checking and using it.
    /// </summary>
    public static string NewWorkFolder()
    {
        var root = AppEnv.IsAdmin() ? Path.Combine(ProtectedCopy.Folder, "work") : Path.Combine(Path.GetTempPath(), "MoorePCMechanic");
        var dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void DeleteWorkFolder(string dir)
    {
        try { Directory.Delete(dir, true); } catch { }
    }

    /// <summary>Creates a Windows task from its XML. The one place that does this, so the XML is never where another program can edit it first.</summary>
    public static (int Code, string Output) CreateTask(string name, string xml)
    {
        var dir = NewWorkFolder();
        try
        {
            var file = Path.Combine(dir, "task.xml");
            File.WriteAllText(file, xml, Encoding.Unicode);
            return RunArgs("schtasks.exe", 30, "/Create", "/TN", name, "/XML", file, "/F");
        }
        finally { DeleteWorkFolder(dir); }
    }

    // =====================================================================
    //  Deleting files as admin
    // =====================================================================

    private const uint DELETE = 0x00010000, FILE_READ_ATTRIBUTES = 0x80, OPEN_EXISTING = 3,
                       FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref uint flags, uint size);

    private static string? PathOf(SafeFileHandle h)
    {
        var sb = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandle(h, sb, (uint)sb.Capacity, 0);
        if (n > sb.Capacity) { sb = new StringBuilder((int)n + 1); n = GetFinalPathNameByHandle(h, sb, (uint)sb.Capacity, 0); }
        if (n == 0 || n > sb.Capacity) return null;
        var p = sb.ToString();
        return p.StartsWith(@"\\?\UNC\") ? @"\\" + p[8..] : p.StartsWith(@"\\?\") ? p[4..] : p;
    }

    /// <summary>Where a folder really is, after following any links (and with short names like RUNNER~1 written out). Null if it isn't there.</summary>
    public static string? RealPath(string folder)
    {
        using var h = CreateFile(folder, FILE_READ_ATTRIBUTES, 7, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        return h.IsInvalid ? null : PathOf(h)?.TrimEnd('\\');
    }

    /// <summary>
    /// Deletes a file or an empty folder, but only if it really is at <paramref name="path"/>. If a folder on the way was
    /// swapped for a link to somewhere else (the classic way to trick an admin cleanup into deleting Windows files), the
    /// real place doesn't match and nothing is deleted. The check and the delete use the same open file, so there's no gap between them.
    /// </summary>
    public static bool DeleteExactly(string path)
    {
        using var h = CreateFile(path, DELETE | FILE_READ_ATTRIBUTES, 7, IntPtr.Zero, OPEN_EXISTING,
                                 FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (h.IsInvalid || !string.Equals(PathOf(h), path, StringComparison.OrdinalIgnoreCase)) return false;
        const int FileDispositionInfoEx = 21;
        uint flags = 0x1 | 0x10; // delete, read-only files too
        return SetFileInformationByHandle(h, FileDispositionInfoEx, ref flags, sizeof(uint));
    }

    // =====================================================================
    //  Downloaded installers
    // =====================================================================

    /// <summary>
    /// An installer that was downloaded and checked. The file stays locked against changes until this is disposed, so
    /// what runs is exactly what was checked.
    /// </summary>
    public sealed class Installer : IDisposable
    {
        public string File { get; }
        public string Signer { get; }
        private readonly FileStream _lock;
        private readonly string _dir;

        internal Installer(string file, string dir, FileStream hold, string signer) => (File, _dir, _lock, Signer) = (file, dir, hold, signer);

        /// <summary>Runs it and waits. Asks for admin rights if the app doesn't have them.</summary>
        public async Task<int> RunAsync(string args = "")
        {
            var psi = new ProcessStartInfo(File) { UseShellExecute = true, Arguments = args, WorkingDirectory = _dir };
            if (!AppEnv.IsAdmin()) psi.Verb = "runas";
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("The installer didn't start.");
            await p.WaitForExitAsync();
            return p.ExitCode;
        }

        public void Dispose()
        {
            _lock.Dispose();
            DeleteWorkFolder(_dir);
        }
    }

    /// <summary>Saves a download with <paramref name="save"/>, then checks that it's validly signed by <paramref name="company"/>. Throws, and deletes it, if not.</summary>
    public static async Task<Installer> DownloadInstallerAsync(string fileName, string company, Func<Stream, Task> save)
    {
        var dir = NewWorkFolder();
        FileStream? hold = null;
        try
        {
            var file = Path.Combine(dir, Path.GetFileName(fileName));
            await using (var dst = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, true)) await save(dst);
            hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); // from here on nobody can change it
            var signer = await Task.Run(() => DriverService.SignerOf(file));
            if (signer == null) throw new InvalidDataException("The download isn't validly signed, so it was deleted and not run.");
            if (!signer.Contains(company, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException($"The download is signed by {signer[0]}, not {company}, so it was deleted and not run.");
            return new Installer(file, dir, hold, company);
        }
        catch
        {
            hold?.Dispose();
            DeleteWorkFolder(dir);
            throw;
        }
    }
}
