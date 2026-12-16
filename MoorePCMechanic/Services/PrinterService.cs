// Printers: finds why printing stopped working and fixes it on its own.
//
// Built for the shop copier (Konica Minolta bizhub C250i) that gets switched off every night.
// The usual reasons printing breaks after a printer is turned back on:
//   - Windows marked the printer "offline" (or paused it) while it was off and never noticed it came back.
//   - The PC is connected through WSD (auto-detect) or a USB cable, which lose track of the printer after a power cycle.
//   - Windows checks the printer's status with SNMP and gets stuck on "offline".
//   - Jobs sent while the printer was off sit in the queue with an error and block everything behind them.
//   - The Windows print service (Print Spooler) has stopped.
// "Fix printer" repairs all of that in one go. Printer guard (a scheduled task every 5 minutes and at sign-in)
// runs the same fixes with no window, so the PC sorts itself out a few minutes after the printer is switched on.

using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MoorePCMechanic.Services;

public enum PrinterKind { FixedAddress, Wsd, Usb, Shared, Virtual, Other }

public sealed class PrintJobInfo
{
    public int Id { get; init; }
    public string Document { get; init; } = "";
    public string Status { get; init; } = "";
    public DateTime? Submitted { get; init; }
    public bool Stuck { get; init; }
    public TimeSpan Age => Submitted is DateTime t ? DateTime.Now - t : TimeSpan.Zero;
}

public sealed class PrinterInfo
{
    public string Name { get; init; } = "";
    public string PortName { get; init; } = "";
    public string DriverName { get; init; } = "";
    public PrinterKind Kind { get; init; }
    public string? Address { get; set; }
    public bool? Reachable { get; set; }
    public bool Offline { get; init; }
    public bool Paused { get; init; }
    public bool IsDefault { get; init; }
    public bool SnmpStatusOn { get; init; }
    public List<PrintJobInfo> Jobs { get; init; } = new();
    public List<string> Problems { get; } = new();

    public bool IsReal => Kind != PrinterKind.Virtual;
    public int StuckJobs => Jobs.Count(j => j.Stuck);

    public string KindText => Kind switch
    {
        PrinterKind.FixedAddress => "Network, fixed address",
        PrinterKind.Wsd => "Network, auto-detected (WSD)",
        PrinterKind.Usb => "USB cable",
        PrinterKind.Shared => "Shared from another PC",
        PrinterKind.Virtual => "Software printer",
        _ => "Port " + PortName,
    };

    // ---- For the Printers tab ----
    public string Title => IsDefault ? Name + "   (default)" : Name;
    public string Detail
    {
        get
        {
            var parts = new List<string> { KindText };
            if (Address != null) parts.Add(Address + (Reachable switch { true => " (answering)", false => " (not answering)", _ => "" }));
            if (!string.IsNullOrEmpty(DriverName)) parts.Add(DriverName);
            parts.Add(Jobs.Count == 0 ? "queue empty" : $"{Jobs.Count} in queue");
            return string.Join("  ·  ", parts);
        }
    }
    public string ProblemText => Problems.Count == 0 ? "" : string.Join("\n", Problems.Select(p => "• " + p));
    public string StatusText => !IsReal ? "OK" : Problems.Count == 0 ? "OK" : Reachable == false ? "PRINTER OFF?" : "NEEDS FIX";
    /// <summary>0 = fine, 1 = needs a fix, 2 = can't be reached right now.</summary>
    public int Level => !IsReal || Problems.Count == 0 ? 0 : Reachable == false ? 2 : 1;
}

public sealed record PrinterScan(bool SpoolerRunning, List<PrinterInfo> Printers)
{
    public bool NeedsFix => !SpoolerRunning || Printers.Any(p => p.IsReal && p.Problems.Count > 0 && p.Reachable != false);
}

public static class PrinterService
{
    public const string GuardTaskName = @"Moore PC Mechanic\Printer guard";
    private static readonly TimeSpan StaleJobAge = TimeSpan.FromHours(12);
    private static string HistoryFile => Path.Combine(AppEnv.DataFolder, "printer-history.txt");
    private static string GuardStateFile => Path.Combine(AppEnv.DataFolder, "printer-guard-state.txt");

    // =====================================================================
    //  Scan (changes nothing)
    // =====================================================================

    public static PrinterScan Scan()
    {
        bool spooler = SpoolerRunning();
        var printers = spooler ? ReadPrinters() : new List<PrinterInfo>();
        foreach (var p in printers.Where(p => p.IsReal))
        {
            if (p.Address != null && p.Kind != PrinterKind.Shared) p.Reachable = Answers(p.Address);
            FindProblems(p);
        }
        return new PrinterScan(spooler, printers.OrderBy(p => p.IsReal ? 0 : 1).ThenByDescending(p => p.IsDefault).ThenBy(p => p.Name).ToList());
    }

    private static void FindProblems(PrinterInfo p)
    {
        p.Problems.Clear();
        if (p.Reachable == false)
            p.Problems.Add($"Not answering at {p.Address}. It's turned off, asleep or still warming up.");
        if (p.Paused) p.Problems.Add("Printing is paused in Windows.");
        if (p.Offline) p.Problems.Add("Windows has it marked offline.");
        if (p.Kind == PrinterKind.Wsd)
            p.Problems.Add("Connected by auto-detect (WSD), which often loses the printer after it's turned off and on." +
                           (p.Address == null ? " Its network address couldn't be found to switch it." : $" Will switch it to its fixed address {p.Address}."));
        if (p.Kind == PrinterKind.Usb)
            p.Problems.Add("Connected by USB cable, which Windows can lose track of when the printer is turned off and on." +
                           (p.Address == null ? "" : $" Will switch it to its network address {p.Address}."));
        if (p.Kind == PrinterKind.FixedAddress && p.SnmpStatusOn)
            p.Problems.Add("Windows checks its status with SNMP, which can leave it stuck \"offline\" after it was switched off.");
        if (p.StuckJobs > 0)
            p.Problems.Add($"{p.StuckJobs} print job{(p.StuckJobs == 1 ? "" : "s")} stuck in the queue: " +
                           string.Join(", ", p.Jobs.Where(j => j.Stuck).Take(3).Select(j => $"\"{Short(j.Document)}\" ({j.Status})")));
    }

    private static List<PrinterInfo> ReadPrinters()
    {
        var tcpPorts = new Dictionary<string, (string Host, bool Snmp)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, HostAddress, SNMPEnabled FROM Win32_TCPIPPrinterPort");
            foreach (ManagementObject o in s.Get())
                using (o)
                {
                    var name = o["Name"]?.ToString();
                    if (string.IsNullOrEmpty(name)) continue;
                    tcpPorts[name] = (o["HostAddress"]?.ToString() ?? "", o["SNMPEnabled"] is bool b && b);
                }
        }
        catch { }

        var jobs = ReadJobs();
        var wsd = WsdDevices();
        var list = new List<PrinterInfo>();

        using (var s = new ManagementObjectSearcher("SELECT Name, PortName, DriverName, WorkOffline, Default, ExtendedPrinterStatus FROM Win32_Printer"))
        {
            foreach (ManagementObject o in s.Get())
                using (o)
                {
                    var name = o["Name"]?.ToString() ?? "";
                    var port = o["PortName"]?.ToString() ?? "";
                    int ext = 0;
                    try { ext = Convert.ToInt32(o["ExtendedPrinterStatus"] ?? 0); } catch { }
                    var kind = KindOf(name, port, tcpPorts.ContainsKey(port));
                    bool hasTcp = tcpPorts.TryGetValue(port, out var tcp);
                    if (!jobs.TryGetValue(name, out var printerJobs)) printerJobs = new List<PrintJobInfo>();
                    var info = new PrinterInfo
                    {
                        Name = name,
                        PortName = port,
                        DriverName = o["DriverName"]?.ToString() ?? "",
                        Kind = kind,
                        Offline = (o["WorkOffline"] is bool wo && wo) || ext == 7,
                        Paused = ext == 8,
                        IsDefault = o["Default"] is bool d && d,
                        SnmpStatusOn = hasTcp && tcp.Snmp,
                        Jobs = printerJobs,
                        Address = hasTcp && tcp.Host.Length > 0 ? tcp.Host : null,
                    };
                    list.Add(info);
                }
        }

        // Network address for printers on WSD or USB: from the printer's name, Windows' WSD device list,
        // or another printer on this PC that's the same model with a fixed address.
        foreach (var p in list.Where(p => p.Address == null && p.Kind is PrinterKind.Wsd or PrinterKind.Usb))
        {
            var inName = Regex.Match(p.Name, @"\b(\d{1,3}(?:\.\d{1,3}){3})\b");
            if (inName.Success) { p.Address = inName.Groups[1].Value; continue; }
            var tokens = ModelTokens(p.Name + " " + p.DriverName);
            var w = wsd.FirstOrDefault(x => ModelTokens(x.Name).Overlaps(tokens));
            if (w.Ip != null) { p.Address = w.Ip; continue; }
            var twin = list.FirstOrDefault(o => o.Kind == PrinterKind.FixedAddress && o.Address != null && ModelTokens(o.Name + " " + o.DriverName).Overlaps(tokens));
            if (twin != null) p.Address = twin.Address;
        }
        return list;
    }

    private static PrinterKind KindOf(string name, string port, bool isTcpPort)
    {
        if (name.StartsWith(@"\\")) return PrinterKind.Shared;
        if (isTcpPort) return PrinterKind.FixedAddress;
        if (port.StartsWith("WSD", StringComparison.OrdinalIgnoreCase)) return PrinterKind.Wsd;
        if (port.StartsWith("USB", StringComparison.OrdinalIgnoreCase) || port.StartsWith("DOT4", StringComparison.OrdinalIgnoreCase)) return PrinterKind.Usb;
        string[] software = { "PORTPROMPT:", "NUL:", "FILE:", "XPSPORT:", "SHRFAX:", "NE0", "MICROSOFT.OFFICE.ONENOTE", "ONENOTE", "PDF", "SEND TO" };
        if (software.Any(s => port.StartsWith(s, StringComparison.OrdinalIgnoreCase) || port.Contains("OneNote", StringComparison.OrdinalIgnoreCase)))
            return PrinterKind.Virtual;
        if (name.Contains("Microsoft Print to PDF") || name.Contains("XPS Document Writer") || name.Contains("OneNote") || name.Equals("Fax"))
            return PrinterKind.Virtual;
        return PrinterKind.Other;
    }

    /// <summary>Model numbers like "C250i" or "M404dn" in a printer or driver name.</summary>
    private static HashSet<string> ModelTokens(string s) =>
        Regex.Matches(s, @"\b(?=[A-Za-z]*\d)(?=\d*[A-Za-z])[A-Za-z0-9-]{3,}\b").Select(m => m.Value.ToUpperInvariant())
             .Where(t => t is not "PCL6" and not "PCL5" and not "PS" and not "UPD" and not "XPS" and not "V4" and not "V3")
             .ToHashSet();

    private static Dictionary<string, List<PrintJobInfo>> ReadJobs()
    {
        var result = new Dictionary<string, List<PrintJobInfo>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, JobId, Document, JobStatus, Status, TimeSubmitted FROM Win32_PrintJob");
            foreach (ManagementObject o in s.Get())
                using (o)
                {
                    // Name is "Printer name, job id"
                    var full = o["Name"]?.ToString() ?? "";
                    int comma = full.LastIndexOf(',');
                    var printer = comma > 0 ? full[..comma] : full;
                    DateTime? submitted = null;
                    try { if (o["TimeSubmitted"] is string ts && ts.Length > 0) submitted = ManagementDateTimeConverter.ToDateTime(ts); } catch { }
                    var status = string.Join(" ", new[] { o["JobStatus"]?.ToString(), o["Status"]?.ToString() }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    var age = submitted is DateTime t ? DateTime.Now - t : TimeSpan.Zero;
                    bool stuck = Regex.IsMatch(status, "Error|Offline|Blocked|Deleting|Intervention|Paper|Degraded", RegexOptions.IgnoreCase)
                                 || age > TimeSpan.FromMinutes(15);
                    var job = new PrintJobInfo
                    {
                        Id = Convert.ToInt32(o["JobId"] ?? 0),
                        Document = o["Document"]?.ToString() ?? "(no name)",
                        Status = string.IsNullOrWhiteSpace(status) ? (age > TimeSpan.FromMinutes(15) ? $"waiting {AgeText(age)}" : "waiting") : status,
                        Submitted = submitted,
                        Stuck = stuck,
                    };
                    if (!result.TryGetValue(printer, out var l)) result[printer] = l = new List<PrintJobInfo>();
                    l.Add(job);
                }
        }
        catch { }
        return result;
    }

    /// <summary>(friendly name, IP) of WSD printers Windows has seen, from the device registry.</summary>
    private static List<(string Name, string? Ip)> WsdDevices()
    {
        var list = new List<(string Name, string? Ip)>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\SWD\DAFWSDProvider");
            if (root == null) return list;
            foreach (var sub in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(sub);
                var fn = k?.GetValue("FriendlyName") as string;
                var loc = k?.GetValue("LocationInformation") as string;
                var m = Regex.Match(loc ?? "", @"(\d{1,3}(?:\.\d{1,3}){3})");
                if (!string.IsNullOrEmpty(fn) && m.Success) list.Add((fn, m.Groups[1].Value));
            }
        }
        catch { }
        return list;
    }

    /// <summary>True if something answers on a printing port (RAW 9100, IPP 631, LPD 515) or the web page (80).</summary>
    public static bool Answers(string host)
    {
        foreach (var port in new[] { 9100, 631, 515, 80 })
        {
            try
            {
                using var c = new TcpClient();
                var t = c.ConnectAsync(host, port);
                if (t.Wait(1500) && c.Connected) return true;
            }
            catch { }
        }
        return false;
    }

    // =====================================================================
    //  Fix everything
    // =====================================================================

    /// <summary>
    /// Fixes every printer problem it can, with no questions. Needs admin.
    /// waitForPrinters: when a printer isn't answering yet, wait up to 3 minutes for it to warm up (the button);
    /// Printer guard passes false and simply tries again in 5 minutes.
    /// </summary>
    public static List<string> FixAll(IProgress<string> progress, bool waitForPrinters, string who = "Fix printer")
    {
        var done = new List<string>();
        if (!AppEnv.IsAdmin()) { done.Add("Needs administrator rights."); return done; }

        progress.Report("Checking the Windows print service…");
        if (!SpoolerRunning())
        {
            Run("sc.exe", "config spooler start= auto", 30);
            StartSpooler();
            done.Add(SpoolerRunning()
                ? "Started the Windows print service (it had stopped) and set it to start with Windows."
                : "The Windows print service won't start. Restart the PC; if it still won't start, run Deep repair on the Tune-up tab.");
            if (!SpoolerRunning()) return done;
        }

        progress.Report("Looking at your printers…");
        var printers = Scan().Printers.Where(p => p.IsReal).ToList();

        if (waitForPrinters)
        {
            var until = DateTime.Now.AddMinutes(3);
            while (DateTime.Now < until && printers.Any(p => p.Reachable == false))
            {
                var waiting = printers.Where(p => p.Reachable == false).ToList();
                progress.Report($"Waiting for {string.Join(", ", waiting.Select(p => Short(p.Name)))} to answer. If it was just turned on it can take a few minutes to warm up…");
                Thread.Sleep(10_000);
                foreach (var p in waiting) { p.Reachable = Answers(p.Address!); FindProblems(p); }
            }
        }

        bool restartSpooler = false;
        var needsOnline = new List<string>();
        var needsJobRestart = new List<string>();

        foreach (var p in printers)
        {
            if (p.Reachable == false)
            {
                done.Add($"{Short(p.Name)}: not answering at {p.Address}. Turn it on (or give it a few minutes to warm up). Printer guard fixes it on its own once it answers, or click Fix printer again.");
                continue;
            }

            // 1. Connection that breaks when the printer is turned off and on: switch to its fixed network address.
            if (p.Kind is PrinterKind.Wsd or PrinterKind.Usb && p.Address != null && p.Reachable == true)
            {
                progress.Report($"{Short(p.Name)}: switching to its fixed network address {p.Address}…");
                var (ok, msg) = SwitchToAddress(p.Name, p.Address);
                if (ok)
                {
                    done.Add($"{Short(p.Name)}: switched from {(p.Kind == PrinterKind.Wsd ? "auto-detect (WSD)" : "the USB cable")} to its fixed network address {p.Address}, so turning the printer off and on won't break the connection any more.");
                    restartSpooler = true;
                }
                else done.Add($"{Short(p.Name)}: couldn't switch to the network address {p.Address}: {msg}");
            }

            // 2. SNMP status checks leave printers stuck "offline".
            if (p.Kind == PrinterKind.FixedAddress && p.SnmpStatusOn)
            {
                if (DisableSnmpStatus(p.PortName))
                {
                    done.Add($"{Short(p.Name)}: turned off Windows' SNMP status check, which kept marking it offline after it had been switched off.");
                    restartSpooler = true;
                }
            }

            // 3. Paused or offline.
            if (p.Paused)
                done.Add(Resume(p.Name) ? $"{Short(p.Name)}: printing was paused; resumed it." : $"{Short(p.Name)}: printing is paused and couldn't be resumed.");
            if (p.Offline || p.Paused) needsOnline.Add(p.Name);

            // 4. Stuck jobs: old ones (over 12 hours) are cleared, the rest are sent again.
            foreach (var j in p.Jobs.Where(j => j.Stuck))
            {
                if (j.Age > StaleJobAge)
                {
                    var (code, _) = Ps($"Remove-PrintJob -PrinterName {Q(p.Name)} -ID {j.Id}");
                    done.Add(code == 0
                        ? $"{Short(p.Name)}: cleared \"{Short(j.Document)}\" from {AgeText(j.Age)} ago that was blocking the queue."
                        : $"{Short(p.Name)}: \"{Short(j.Document)}\" is stuck and couldn't be cleared; the print service restart below should free it.");
                }
                else if (!needsJobRestart.Contains(p.Name)) needsJobRestart.Add(p.Name);
                restartSpooler = true;
            }
        }

        if (restartSpooler)
        {
            progress.Report("Restarting the Windows print service…");
            done.Add(RestartSpooler()
                ? "Restarted the Windows print service to apply the fixes and free the queue."
                : "The Windows print service didn't restart cleanly. Restart the PC if printing still doesn't work.");
        }

        foreach (var name in needsOnline)
            done.Add(SetOnline(name) ? $"{Short(name)}: back online in Windows." : $"{Short(name)}: couldn't set it back online.");

        foreach (var name in needsJobRestart)
        {
            progress.Report($"{Short(name)}: sending stuck jobs again…");
            var (code, _) = Ps($"Get-PrintJob -PrinterName {Q(name)} | Where-Object {{ $_.JobStatus -match 'Error|Offline|Blocked|Paused|Retained' }} | ForEach-Object {{ if ($_.JobStatus -match 'Paused') {{ Resume-PrintJob -InputObject $_ }} else {{ Restart-PrintJob -InputObject $_ }} }}");
            done.Add(code == 0 ? $"{Short(name)}: sent the waiting jobs to the printer again." : $"{Short(name)}: some jobs are still stuck. Open the queue and cancel them.");
        }

        if (done.Count == 0) done.Add("No printer problems found. Everything is connected and the queues are clear.");
        else WriteHistory($"({who}) " + string.Join(" | ", done));
        return done;
    }

    private static (bool Ok, string Message) SwitchToAddress(string printer, string address)
    {
        var port = "IP_" + address;
        var (code, output) = Ps(
            $"if (-not (Get-PrinterPort -Name {Q(port)} -ErrorAction SilentlyContinue)) {{ Add-PrinterPort -Name {Q(port)} -PrinterHostAddress {Q(address)} }}; " +
            $"Set-Printer -Name {Q(printer)} -PortName {Q(port)}");
        if (code != 0) return (false, FirstLine(output));
        DisableSnmpStatus(port);
        return (true, "");
    }

    /// <summary>Turns off "SNMP Status Enabled" on a Standard TCP/IP port. Takes effect after the print service restarts.</summary>
    private static bool DisableSnmpStatus(string port)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Print\Monitors\Standard TCP/IP Port\Ports\{port}", true);
            if (k == null) return false;
            k.SetValue("SNMP Enabled", 0, RegistryValueKind.DWord);
            return true;
        }
        catch { return false; }
    }

    private static ManagementObject? PrinterObject(string name)
    {
        var esc = name.Replace(@"\", @"\\").Replace("'", @"\'");
        using var s = new ManagementObjectSearcher($"SELECT * FROM Win32_Printer WHERE Name = '{esc}'");
        return s.Get().Cast<ManagementObject>().FirstOrDefault();
    }

    private static bool SetOnline(string name)
    {
        try
        {
            using var o = PrinterObject(name);
            if (o == null) return false;
            o["WorkOffline"] = false;
            o.Put();
            return true;
        }
        catch { return false; }
    }

    private static bool Resume(string name)
    {
        try
        {
            using var o = PrinterObject(name);
            if (o == null) return false;
            var r = o.InvokeMethod("Resume", null);
            return r == null || Convert.ToInt32(r) == 0;
        }
        catch { return false; }
    }

    // ---- Print service (spooler) ----

    public static bool SpoolerRunning()
    {
        var (_, output) = Run("sc.exe", "query spooler", 15);
        return output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    private static void StartSpooler()
    {
        Run("sc.exe", "start spooler", 30);
        for (int i = 0; i < 20 && !SpoolerRunning(); i++) Thread.Sleep(1000);
    }

    /// <summary>Stops the spooler, clears spool files left over from more than 12 hours ago (stuck "deleting" jobs), starts it again.</summary>
    private static bool RestartSpooler()
    {
        Run("sc.exe", "stop spooler", 30);
        for (int i = 0; i < 20; i++)
        {
            var (_, q) = Run("sc.exe", "query spooler", 15);
            if (q.Contains("STOPPED", StringComparison.OrdinalIgnoreCase)) break;
            Thread.Sleep(1000);
        }
        try
        {
            var spool = Path.Combine(Environment.SystemDirectory, "spool", "PRINTERS");
            if (Directory.Exists(spool))
                foreach (var f in Directory.GetFiles(spool))
                    if (DateTime.Now - File.GetLastWriteTime(f) > StaleJobAge)
                        try { File.Delete(f); } catch { }
        }
        catch { }
        StartSpooler();
        return SpoolerRunning();
    }

    // =====================================================================
    //  Printer guard (scheduled task: at sign-in and every 5 minutes)
    // =====================================================================

    /// <summary>
    /// What the scheduled task runs, with no window. Does nothing (and writes nothing) when every printer is fine
    /// or a printer is simply switched off. When a printer answers but something is wrong, it runs the same fixes
    /// as the button. The same problem isn't "fixed" again more than once an hour, so a printer that keeps failing
    /// doesn't fill the history.
    /// </summary>
    public static void RunGuard()
    {
        try
        {
            if (!AppEnv.IsAdmin()) return;
            var scan = Scan();
            if (!scan.NeedsFix) return;

            var signature = (scan.SpoolerRunning ? "" : "spooler;") + string.Join(";", scan.Printers
                .Where(p => p.IsReal && p.Problems.Count > 0 && p.Reachable != false)
                .Select(p => p.Name + ":" + string.Join(",", p.Problems.Select(x => x.Split('.')[0]))));
            try
            {
                if (File.Exists(GuardStateFile))
                {
                    var lines = File.ReadAllLines(GuardStateFile);
                    if (lines.Length >= 2 && lines[1] == signature && DateTime.TryParse(lines[0], out var last) && DateTime.Now - last < TimeSpan.FromHours(1))
                        return;
                }
                File.WriteAllLines(GuardStateFile, new[] { DateTime.Now.ToString("o"), signature });
            }
            catch { }

            FixAll(new Progress<string>(_ => { }), waitForPrinters: false, who: "Printer guard");
        }
        catch (Exception ex)
        {
            WriteHistory("Printer guard stopped with an error: " + ex.Message);
        }
    }

    public static bool GuardIsOn()
    {
        var (code, _) = Run("schtasks.exe", $"/Query /TN \"{GuardTaskName}\"", 30);
        return code == 0;
    }

    /// <summary>Creates (or removes) the Printer guard task. Runs as you, with admin rights, while you're signed in. Needs admin.</summary>
    public static string SetGuard(bool on)
    {
        if (!on)
        {
            Run("schtasks.exe", $"/Delete /TN \"{GuardTaskName}\" /F", 30);
            return "Printer guard turned off.";
        }
        var exe = ProtectedCopy.Refresh(); // admin task: run the copy only admins can change (see ProtectedCopy.cs)
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.4"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>Printer guard by Moore PC Mechanic: every 5 minutes, brings printers back online, reconnects them and clears stuck print jobs. Only acts when something is wrong. History: Documents\Moore PC Mechanic\printer-history.txt</Description></RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{System.Security.SecurityElement.Escape(user)}</UserId>
      <Delay>PT1M</Delay>
    </LogonTrigger>
    <TimeTrigger>
      <StartBoundary>{DateTime.Today:yyyy-MM-ddTHH:mm:ss}</StartBoundary>
      <Enabled>true</Enabled>
      <Repetition><Interval>PT5M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>
    </TimeTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{System.Security.SecurityElement.Escape(user)}</UserId>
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
    <ExecutionTimeLimit>PT10M</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec><Command>{System.Security.SecurityElement.Escape(exe)}</Command><Arguments>--fix-printers</Arguments></Exec>
  </Actions>
</Task>";
        var file = Path.Combine(Path.GetTempPath(), "MoorePCMechanic-printer-guard.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        var (code, output) = Run("schtasks.exe", $"/Create /TN \"{GuardTaskName}\" /XML \"{file}\" /F", 30);
        try { File.Delete(file); } catch { }
        if (code != 0) throw new InvalidOperationException(output.Trim());
        return "Printer guard is on: every 5 minutes (and a minute after you sign in) it checks the printers and fixes them on its own.";
    }

    // =====================================================================
    //  History and helpers
    // =====================================================================

    private static void WriteHistory(string line)
    {
        try { File.AppendAllText(HistoryFile, $"{DateTime.Now:yyyy-MM-dd HHmm}  {line}{Environment.NewLine}"); } catch { }
    }

    /// <summary>Most recent history line, or null.</summary>
    public static string? LastHistory()
    {
        try { return File.Exists(HistoryFile) ? File.ReadLines(HistoryFile).LastOrDefault(l => !string.IsNullOrWhiteSpace(l)) : null; }
        catch { return null; }
    }

    public static void OpenQueue(string printer) => StartPrintUi($"/o /n \"{printer}\"");
    public static void OpenSettings(string printer) => StartPrintUi($"/p /n \"{printer}\"");

    private static void StartPrintUi(string args)
    {
        try { Process.Start(new ProcessStartInfo("rundll32.exe", "printui.dll,PrintUIEntry " + args) { UseShellExecute = false, CreateNoWindow = true }); } catch { }
    }

    private static (int Code, string Output) Run(string exe, string args, int timeoutSeconds) =>
        TuneUpService.Run(exe, args, timeoutSeconds);

    /// <summary>Runs a PowerShell command (PrintManagement module) with no window.</summary>
    private static (int Code, string Output) Ps(string script)
    {
        var enc = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference = 'Stop'; " + script));
        return Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + enc, 90);
    }

    private static string Q(string s) => "'" + s.Replace("'", "''") + "'";
    private static string Short(string s) => s.Length <= 48 ? s : s[..45] + "…";
    private static string FirstLine(string s) => s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "unknown error";

    private static string AgeText(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays} day{((int)t.TotalDays == 1 ? "" : "s")}"
        : t.TotalHours >= 1 ? $"{(int)t.TotalHours} hour{((int)t.TotalHours == 1 ? "" : "s")}"
        : $"{Math.Max(1, (int)t.TotalMinutes)} min";
}
