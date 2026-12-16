using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MoorePCMechanic.Services;

/// <summary>
/// Windows' app framework (WPF) needs five helper DLLs that can't run from inside a single .exe. .NET's own answer is to
/// unpack them into the temp folder before the app starts, and to use whatever is already there. With admin rights that
/// means any program could put its own DLL there first and have it run as admin.
///
/// So the .exe carries them as resources instead (see the project file), and this runs before anything else in the app:
/// it unpacks them where only administrators can write (when the app has admin rights), checks every byte, and loads them
/// by full path. After that Windows uses these copies whenever the framework asks for them by name.
/// </summary>
internal static class NativeParts
{
    private const string Prefix = "native/";

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDefaultDllDirectories(uint flags);

    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);

    [ModuleInitializer]
    internal static void Load()
    {
        const uint SEARCH_DLL_LOAD_DIR = 0x100, SEARCH_USER_DIRS = 0x400, SEARCH_SYSTEM32 = 0x800;

        // DLLs asked for by name come from Windows only, never from the folder the app is in (often Downloads).
        SetDefaultDllDirectories(SEARCH_SYSTEM32 | SEARCH_USER_DIRS);

        var me = typeof(NativeParts).Assembly;
        // The C++ runtime first: the others need it.
        var parts = me.GetManifestResourceNames().Where(n => n.StartsWith(Prefix)).OrderBy(n => n.Contains("vcruntime") ? 0 : 1).ToList();
        if (parts.Count == 0) return; // built for debugging: .NET's installed copies are used

        var root = AppEnv.IsAdmin()
            ? Path.Combine(ProtectedCopy.Folder, "parts")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moore PC Mechanic", "parts");

        foreach (var name in parts)
        {
            using var res = me.GetManifestResourceStream(name)!;
            var bytes = new byte[res.Length];
            res.ReadExactly(bytes);
            var dir = Path.Combine(root, Convert.ToHexString(SHA256.HashData(bytes))[..16]);
            var file = Path.Combine(dir, name[Prefix.Length..]);
            if (!IsSame(file, bytes))
            {
                Directory.CreateDirectory(dir);
                var tmp = $"{file}.{Environment.ProcessId}.tmp";
                File.WriteAllBytes(tmp, bytes);
                try { File.Move(tmp, file, overwrite: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    try { File.Delete(tmp); } catch { }
                    if (!IsSame(file, bytes)) throw; // another copy of the app just put it there: fine
                }
            }
            if (LoadLibraryEx(file, IntPtr.Zero, SEARCH_DLL_LOAD_DIR | SEARCH_SYSTEM32) == IntPtr.Zero)
                throw new DllNotFoundException($"Couldn't load {file} ({Marshal.GetLastPInvokeErrorMessage()})");
        }
    }

    private static bool IsSame(string file, byte[] bytes)
    {
        try { return File.Exists(file) && new FileInfo(file).Length == bytes.Length && File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes); }
        catch { return false; }
    }
}
