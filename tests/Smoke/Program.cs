using System.IO;
using System.Diagnostics;
using System.Net.Http;
using MoorePCMechanic.Services;

// The screensaver tests make Windows tasks that start this program the way they'd start the app.
if (args.Contains("--screensaver-auto")) { ScreensaverService.RunAuto(); return 0; }
if (args.Contains("--screensaver-remote")) { ScreensaverService.RunRemoteAsync().GetAwaiter().GetResult(); return 0; }

int failures = 0;
void Step(string name, Action act)
{
    var sw = Stopwatch.StartNew();
    try { act(); Console.WriteLine($"PASS  {name}  ({sw.Elapsed.TotalSeconds:0.0}s)"); }
    catch (Exception ex) { failures++; Console.WriteLine($"FAIL  {name}: {ex}"); }
}

Step("Installed drivers", () =>
{
    var d = DriverService.ScanInstalled();
    Console.WriteLine($"      {d.Count} drivers; first non-Microsoft: " +
        string.Join(" | ", d.Where(x => !x.IsMicrosoft).Take(3).Select(x => $"{x.Device} [{x.ClassName}] {x.Version} {x.DateText} {x.AgeText}")));
    if (d.Count == 0) throw new Exception("no drivers listed");
});
Step("Problem devices", () => Console.WriteLine($"      {DriverService.ScanProblems().Count} problem device(s)"));
Step("NVIDIA version mapping", () =>
{
    var v = DriverService.NvidiaVersionFromWindows("32.0.15.6614");
    if (v != "566.14") throw new Exception("got " + v);
});
Step("NVIDIA lookup (GeForce RTX 4070)", () =>
{
    var st = DriverService.CheckNvidiaForAsync("NVIDIA GeForce RTX 4070", "32.0.15.6614").GetAwaiter().GetResult();
    Console.WriteLine($"      latest={st.LatestVersion} name={st.LatestName} date={st.LatestDate:yyyy-MM-dd} size={st.DownloadSize} url={st.DownloadUrl} error={st.Error}");
    if (st.Error != null) throw new Exception(st.Error);
});
Step("NVIDIA lookup (GeForce RTX 5070 Ti)", () =>
{
    var st = DriverService.CheckNvidiaForAsync("NVIDIA GeForce RTX 5070 Ti", "32.0.15.6614").GetAwaiter().GetResult();
    Console.WriteLine($"      latest={st.LatestVersion} error={st.Error}");
});
Step("Signature check on a Microsoft file", () =>
{
    var signer = DriverService.VerifySignature(Path.Combine(Environment.SystemDirectory, "ntoskrnl.exe"))
                 ?? DriverService.VerifySignature(Path.Combine(Environment.SystemDirectory, "notepad.exe"));
    Console.WriteLine("      signer: " + signer);
});
Step("Windows Update driver search", () =>
{
    var t = Task.Run(() => DriverService.SearchWindowsUpdate());
    if (!t.Wait(TimeSpan.FromMinutes(4))) { Console.WriteLine("      (still searching after 4 min, skipped)"); return; }
    Console.WriteLine($"      {t.Result.Count} update(s): " + string.Join(" | ", t.Result.Take(3).Select(u => u.Title)));
});

Step("Tune-up scan", () =>
{
    var items = TuneUpService.Scan(84f, "Samsung SSD 980 PRO 1TB");
    foreach (var i in items) Console.WriteLine($"      [{(i.NeedsFix ? (i.CanFix ? "FIX " : "INFO") : " ok ")}] {i.Title}: {i.State}");
    var apps = TuneUpService.StartupApps();
    Console.WriteLine($"      startup apps: {apps.Count} ({string.Join(", ", apps.Take(5).Select(a => a.Name + (a.Enabled ? "" : " (off)")))})");
    if (items.Count < 6) throw new Exception("too few checks");
});
Step("Tune-up apply + undo", () =>
{
    var items = TuneUpService.Scan(null, null);
    foreach (var i in items) i.Selected = i.CanFix && i.Id != "recycle";
    var apps = TuneUpService.StartupApps();
    var log = new Progress<string>(m => Console.WriteLine("      .. " + m));
    bool restart = TuneUpService.Apply(items, apps, log);
    foreach (var i in items.Where(i => i.Selected)) Console.WriteLine($"      {i.Title}: {i.Result}");
    Console.WriteLine($"      power now: {TuneUpService.ActivePowerScheme().Name}, restart needed: {restart}");
    Console.WriteLine("      undo: " + TuneUpService.Undo());
    Console.WriteLine($"      power after undo: {TuneUpService.ActivePowerScheme().Name}");
});

Step("Automatic tune-up (headless) + schedule", () =>
{
    TuneUpService.RunAutomatic();
    Console.WriteLine("      history: " + TuneUpService.LastAutomaticRun());
    Console.WriteLine("      " + TuneUpService.SetSchedule(true, DayOfWeek.Sunday, 3));
    var (on, day, hour) = TuneUpService.GetSchedule();
    Console.WriteLine($"      read back: on={on} day={day} hour={hour:00}00");
    if (!on || day != DayOfWeek.Sunday || hour != 3) throw new Exception("schedule didn't read back");
    Console.WriteLine("      " + TuneUpService.SetSchedule(false, DayOfWeek.Sunday, 3));
    if (TuneUpService.GetSchedule().On) throw new Exception("schedule not removed");
});

// ---- v0.7: System check ----
List<SensorReading> SensorsNow()
{
    using var sens = new SensorService();
    sens.Read(); Thread.Sleep(1200);
    return sens.Read();
}
var readings = new List<SensorReading>();
Step("Sensors for the system check", () =>
{
    readings = SensorsNow();
    Console.WriteLine($"      {readings.Count} readings; CPU temp={HardwareCheckService.CpuTemp(readings)} 12V={HardwareCheckService.RailVolts(readings, HardwareCheckService.Rail.V12)}");
});
Step("Hardware check", () =>
{
    var items = HardwareCheckService.Check(readings, new Progress<string>(m => Console.WriteLine("      .. " + m)));
    foreach (var i in items) Console.WriteLine($"      ({i.LevelText}) {i.Title} - {i.Detail}{(i.HasFix ? $"  [{i.FixLabel}: {i.FixId}]" : "")}");
    if (items.Count < 8) throw new Exception("too few hardware checks");
    if (items.Any(i => i.Title.Contains("couldn't check"))) throw new Exception("a check crashed (see above)");
});
Step("Security sweep (with the new checks)", () =>
{
    var items = SecurityService.Sweep();
    foreach (var i in items) Console.WriteLine($"      ({i.LevelText}) {i.Title} - {i.Detail}{(i.HasFix ? $"  [{i.FixLabel}: {i.FixId}]" : "")}");
    if (!items.Any(i => i.Title.StartsWith("Windows Server") || (i.Title.Contains("Windows") && (i.Title.Contains("security updates") || i.Title.Contains("support") || i.Title.Contains("preview")))))
        throw new Exception("no Windows version line");
});
Step("Windows 11 processor rules", () =>
{
    var cases = new (string Cpu, bool? Ok)[]
    {
        ("Intel(R) Core(TM) i7-7700K CPU @ 4.20GHz", false), ("Intel(R) Core(TM) i5-8400 CPU @ 2.80GHz", true),
        ("Intel(R) Core(TM) i7-10700 CPU @ 2.90GHz", true), ("11th Gen Intel(R) Core(TM) i5-1135G7 @ 2.40GHz", true),
        ("Intel(R) Core(TM) i7-920 CPU @ 2.67GHz", false), ("AMD Ryzen 7 1700 Eight-Core Processor", false),
        ("AMD Ryzen 5 2400G with Radeon Vega Graphics", false), ("AMD Ryzen 5 2600 Six-Core Processor", true),
        ("AMD Ryzen 5 8400F 6-Core Processor", true), ("AMD FX(tm)-8350 Eight-Core Processor", null),
    };
    foreach (var (cpu, ok) in cases)
    {
        var (got, why) = HardwareCheckService.Win11Cpu(cpu);
        Console.WriteLine($"      {cpu} -> {got} ({why})");
        if (got != ok) throw new Exception($"{cpu}: expected {ok}, got {got}");
    }
});
Step("AMD Radeon rules + detection", () =>
{
    var cases = new (string Gpu, string Gen)[]
    {
        ("AMD Radeon RX 7800 XT", "current"), ("AMD Radeon RX 6600", "current"), ("AMD Radeon RX 5700 XT", "current"),
        ("Radeon RX 580 Series", "older"), ("Radeon RX 570", "older"), ("Radeon RX Vega 64", "older"), ("AMD Radeon VII", "older"),
        ("AMD Radeon R9 200 Series", "legacy"), ("AMD Radeon HD 7900 Series", "legacy"), ("AMD Radeon R7 Graphics", "legacy"),
        ("AMD Radeon(TM) Graphics", "current"),
    };
    foreach (var (gpu, gen) in cases)
    {
        var got = AmdGpuService.Generation(gpu);
        Console.WriteLine($"      {gpu} -> {got}");
        if (got != gen) throw new Exception($"{gpu}: expected {gen}, got {got}");
    }
    var d = AmdGpuService.Describe(new AmdGpu { Name = "Radeon RX 580 Series", WinVersion = "31.0.21921.1000", Adrenalin = "24.9.1", DriverDate = DateTime.Today.AddDays(-500), Generation = "older" });
    Console.WriteLine($"      describe: ({d.Level}) {d.Title} - {d.Detail}");
    Console.WriteLine($"      AMD adapters on this machine: {AmdGpuService.Find().Count}");
});
Step("Quick memory test (512 MB, 1 pass)", () =>
{
    var r = MemoryTest.Run(1, new Progress<string>(_ => { }), CancellationToken.None, 512L << 20);
    Console.WriteLine($"      tested {AppEnv.Bytes(r.BytesTested)}, errors {r.Errors}, {r.Elapsed.TotalSeconds:0.0}s, note={r.Note}");
    var item = MemoryTest.ToItem(r);
    Console.WriteLine($"      ({item.LevelText}) {item.Title} - {item.Detail}");
    if (r.Note == null && (r.BytesTested == 0 || r.Errors != 0)) throw new Exception("memory test failed");
});
Step("Power & cooling test (20 s, with GPU) + crash marker", () =>
{
    using var sens = new SensorService();
    var items = StressTest.Run(TimeSpan.FromSeconds(20), true, () => sens.Read(), new Progress<string>(m => Console.WriteLine("      .. " + m)), CancellationToken.None);
    foreach (var i in items) Console.WriteLine($"      ({i.LevelText}) {i.Title} - {i.Detail}");
    if (!items.Any(i => i.Title.StartsWith("PC stayed up"))) throw new Exception("test didn't complete");
    if (StressTest.CheckInterrupted() != null) throw new Exception("marker left behind after a finished test");
});

Step("Printers (read only)", () =>
{
    var scan = PrinterService.Scan();
    Console.WriteLine($"      spooler running={scan.SpoolerRunning}; " + string.Join(" | ", scan.Printers.Select(p => $"{p.Name} [{p.KindText}] {p.StatusText}")));
    if (!scan.SpoolerRunning) throw new Exception("print spooler not running");
});
Step("Lights: which look is in charge at a time", () =>
{
    var slots = new List<LightSlot>
    {
        new(LightingService.ParseHhmm("0700"), new LightLook("Solid color", "00FF00")),
        new(LightingService.ParseHhmm("1200"), new LightLook("Rainbow wave", "000000")),
        new(LightingService.ParseHhmm("1900"), new LightLook("Off", "000000")),
    };
    string At(string t) => LightingService.CurrentSlot(slots, TimeSpan.FromMinutes(LightingService.ParseHhmm(t)))!.Look.Effect;
    var cases = new Dictionary<string, string> { ["0000"] = "Off", ["0659"] = "Off", ["0700"] = "Solid color", ["1159"] = "Solid color", ["1200"] = "Rainbow wave", ["1859"] = "Rainbow wave", ["1900"] = "Off", ["2359"] = "Off" };
    foreach (var (t, want) in cases) if (At(t) != want) throw new Exception($"{t}: got {At(t)}, wanted {want}");
    if (LightingService.ParseHhmm("2460") != -1 || LightingService.ParseHhmm("19:30") != 1170) throw new Exception("time parsing");
});
Step("Lights: reading OpenRGB's device list and picking effects", () =>
{
    var sample = "0: Razer Basilisk V3\n  Type:           Mouse\n  Modes: Direct Off Static [Breathing] \"Spectrum Cycle\" Reactive\n  Zones: Logo \"Scroll Wheel\"\n"
               + "4: A620AM C\n  Type:           Motherboard\n  Modes: [Direct] Static Breathing Blinking \"Color Cycle\" Flashing\n";
    var devices = LightingService.ParseDeviceList(sample);
    if (devices.Count != 2 || devices[0].Name != "Razer Basilisk V3" || devices[1].Index != 4) throw new Exception("devices: " + string.Join("|", devices.Select(d => d.Index + ":" + d.Name)));
    if (!devices[0].Modes.Contains("Spectrum Cycle") || !devices[0].Modes.Contains("Breathing") || devices[1].Modes.Count != 6) throw new Exception("modes: " + string.Join(",", devices[0].Modes) + " / " + string.Join(",", devices[1].Modes));
    if (LightingService.PickMode("Color cycle", devices[0].Modes) != "Spectrum Cycle" || LightingService.PickMode("Color cycle", devices[1].Modes) != "Color Cycle") throw new Exception("color cycle mapping");
    if (LightingService.PickMode("Solid color", devices[1].Modes) != "Direct" || LightingService.PickMode("Starlight", devices[1].Modes) != null) throw new Exception("solid/starlight mapping");
    var (args, fallbacks) = LightingService.BuildApplyArgs(new LightLook("Starlight", "ff0000", 30, 80), devices);
    Console.WriteLine("      " + args);
    if (fallbacks.Count != 2 || !args.Contains("-d 4 -m \"Direct\" -c FF0000 -s 30 -b 80")) throw new Exception("starlight fallback args");
    var (offArgs, _) = LightingService.BuildApplyArgs(new LightLook("Off", "00FF00"), devices);
    Console.WriteLine("      " + offArgs);
    if (!offArgs.Contains("-d 0 -m \"Direct\" -c 000000") || !offArgs.Contains("-d 4 -m \"Direct\" -c 000000")) throw new Exception("off args");
    var (cycleArgs, _) = LightingService.BuildApplyArgs(new LightLook("Color cycle", "00FF00", 70), devices);
    if (cycleArgs.Contains("-c ")) throw new Exception("color cycle shouldn't send a color: " + cycleArgs);
});
Step("Lights: settings file and schedule task", () =>
{
    var saved = LightingService.LoadConfig();
    try
    {
        var c = new LightsConfig { Enabled = true, LastLook = new LightLook("Breathing", "0000FF", 40, 90),
            Slots = new() { new(1140, new LightLook("Off", "000000")), new(420, new LightLook("Solid color", "00FF00")), new(720, new LightLook("Rainbow wave", "000000", 60)) } };
        Console.WriteLine("      OpenRGB: " + (LightingService.FindOpenRgb() ?? "(not installed on this machine)") + "; server up: " + LightingService.IsServerUp());
        Console.WriteLine("      " + LightingService.SetSchedule(c));
        var back = LightingService.LoadConfig();
        if (back.Slots.Count != 3 || back.Slots[0].Minute != 420 || back.LastLook.Effect != "Breathing" || !LightingService.ScheduleTaskExists())
            throw new Exception("schedule didn't save or read back");
        Console.WriteLine("      hand-made OpenRGB tasks: " + LightingService.HandMadeTasks().Count);
        c.Enabled = false;
        Console.WriteLine("      " + LightingService.SetSchedule(c));
        if (LightingService.ScheduleTaskExists()) throw new Exception("task not removed");
    }
    finally { LightingService.SaveConfig(saved); }
});
Step("Admin tasks only start the protected copy", () =>
{
    string TaskXml(string name) => TuneUpService.Run("schtasks.exe", $"/Query /TN \"{name}\" /XML", 30).Output;
    string[] TaskNames() => TuneUpService.Run("schtasks.exe", "/Query /FO CSV /NH", 60).Output.Split('\n')
        .Where(l => l.StartsWith("\"\\Moore PC Mechanic\\")).Select(l => l.Split('"')[1].TrimStart('\\')).Distinct().ToArray();
    void CheckAll(int atLeast)
    {
        int admin = 0;
        foreach (var name in TaskNames())
        {
            var xml = TaskXml(name);
            bool high = xml.Contains("HighestAvailable"), safe = xml.Contains($"<Command>{ProtectedCopy.ExePath}</Command>");
            Console.WriteLine($"      {name}: admin={high} protected copy={safe}");
            if (high) admin++;
            if (high && !safe) throw new Exception(name + " runs with admin rights from a file a normal program could change");
        }
        if (admin < atLeast) throw new Exception($"only {admin} admin tasks found");
    }
    var lights = LightingService.LoadConfig();
    var saver = ScreensaverService.LoadConfig();
    try
    {
        TuneUpService.SetSchedule(true, DayOfWeek.Sunday, 3);
        PrinterService.SetGuard(true);
        var l = LightsConfig.Default(); l.Enabled = true;
        LightingService.SetSchedule(l);
        ScreensaverService.SaveSchedule(new ScreensaverConfig { Enabled = true }, keepAwake: false);
        CheckAll(3);

        // Tasks made by older versions pointed at the downloaded .exe. An admin start has to move them.
        foreach (var name in TaskNames().Where(n => TaskXml(n).Contains("HighestAvailable")))
        {
            var f = Path.Combine(Path.GetTempPath(), "old-task.xml");
            File.WriteAllText(f, TaskXml(name).Replace(ProtectedCopy.ExePath, UpdateService.CurrentExePath), System.Text.Encoding.Unicode);
            var (code, output) = TuneUpService.Run("schtasks.exe", $"/Create /TN \"{name}\" /XML \"{f}\" /F", 30);
            File.Delete(f);
            if (code != 0 || TaskXml(name).Contains(ProtectedCopy.ExePath)) throw new Exception("couldn't set up the old-style task: " + output);
        }
        ProtectedCopy.UpgradeScheduledTasks();
        Console.WriteLine("      after an admin start:");
        CheckAll(3);

        // Normal users may run the copy but not change it.
        var acl = TuneUpService.Run("icacls.exe", $"\"{ProtectedCopy.ExePath}\"", 30).Output;
        Console.WriteLine("      " + acl.Trim().Replace("\r", "").Replace("\n", "\n      "));
        if (System.Text.RegularExpressions.Regex.IsMatch(acl, @"\\Users:\S*\((F|M|W)") || !acl.Contains(@"\Users:")) throw new Exception("normal users can change the protected copy");

        // An out-of-date copy that's in use can't be replaced right then; that must not break anything, and the next time fixes it.
        File.AppendAllText(ProtectedCopy.ExePath, "old");
        long old = new FileInfo(ProtectedCopy.ExePath).Length;
        using (File.Open(ProtectedCopy.ExePath, FileMode.Open, FileAccess.Read, FileShare.Read)) PrinterService.SetGuard(true);
        if (new FileInfo(ProtectedCopy.ExePath).Length != old) throw new Exception("the copy in use was replaced?");
        ProtectedCopy.Refresh();
        if (new FileInfo(ProtectedCopy.ExePath).Length != new FileInfo(UpdateService.CurrentExePath).Length) throw new Exception("the old copy wasn't refreshed");
    }
    finally
    {
        TuneUpService.SetSchedule(false, DayOfWeek.Sunday, 3);
        PrinterService.SetGuard(false);
        lights.Enabled = false; LightingService.SetSchedule(lights);
        saver.Enabled = false; ScreensaverService.SaveSchedule(saver, false);
    }
    if (TaskNames().Length != 0) throw new Exception("tasks left behind: " + string.Join(", ", TaskNames()));
});
Step("Screensaver: on and off times, and a hand-made on/off in between", () =>
{
    int M(string t) => LightingService.ParseHhmm(t);
    DateTime T(string t, int day = 15) => new DateTime(2026, 12, day).AddMinutes(M(t));
    foreach (var (t, want) in new[] { ("1859", false), ("1900", true), ("2359", true), ("0000", true), ("0659", true), ("0700", false), ("1200", false) })
        if (ScreensaverService.InWindow(M("1900"), M("0700"), M(t)) != want) throw new Exception($"overnight {t}: wanted {want}");
    foreach (var (t, want) in new[] { ("0859", false), ("0900", true), ("1659", true), ("1700", false) })
        if (ScreensaverService.InWindow(M("0900"), M("1700"), M(t)) != want) throw new Exception($"daytime {t}: wanted {want}");
    if (ScreensaverService.LastSwitch(M("1900"), M("0700"), T("0300")) != T("1900", 14)) throw new Exception("last switch at 0300");
    if (ScreensaverService.LastSwitch(M("1900"), M("0700"), T("1200")) != T("0700")) throw new Exception("last switch at 1200");

    var c = new ScreensaverConfig { Enabled = true, OnMinute = M("1900"), OffMinute = M("0700") };
    var off = new ScreensaverOverride(false, T("2100"));
    var on = new ScreensaverOverride(true, T("1200"));
    void Want(bool? want, ScreensaverOverride? o, DateTime now)
    {
        var got = ScreensaverService.Wanted(c, o, now);
        if (got != want) throw new Exception($"{now:MMM d HHmm} with {o}: wanted {want}, got {got}");
    }
    Want(true, null, T("2200"));
    Want(false, off, T("2200"));        // turned off by hand tonight: stays off
    Want(false, off, T("0600", 16));    // ... all night, past midnight
    Want(true, off, T("1900", 16));     // ... until the next evening
    Want(true, on, T("1300"));          // turned on by hand at lunch
    Want(false, on, T("0700", 16));     // ... off again at the next off time
    c.Enabled = false;
    Want(null, null, T("2200"));
});
Step("Screensaver: Windows settings, start and stop", () =>
{
    foreach (var (name, path) in ScreensaverService.Installed()) Console.WriteLine($"      {name}: {path}");
    Console.WriteLine("      before: " + ScreensaverService.Status());
    Console.WriteLine("      " + ScreensaverService.TurnOn("Smoke test"));
    var s = ScreensaverService.Status();
    Console.WriteLine("      on: " + s);
    if (s.Running) Console.WriteLine("      again while it's showing: " + ScreensaverService.TurnOn("Smoke test"));
    if (!s.Enabled || s.IdleMinutes != 5) throw new Exception("didn't turn on");
    Console.WriteLine("      " + ScreensaverService.TurnOff("Smoke test"));
    s = ScreensaverService.Status();
    Console.WriteLine("      off: " + s);
    if (s.Enabled || s.Running) throw new Exception("didn't turn off");
});
Step("Screensaver: schedule task, keep awake and putting sleep back", () =>
{
    var before = ScreensaverService.SleepTimes();
    var c = ScreensaverService.LoadConfig();
    (c.Enabled, c.OnMinute, c.OffMinute, c.IdleMinutes) = (true, 1140, 420, 7);
    Console.WriteLine("      " + ScreensaverService.SaveSchedule(c, keepAwake: true));
    Console.WriteLine($"      sleep before {before}, now {ScreensaverService.SleepTimes()}");
    if (!ScreensaverService.ScheduleTaskExists() || ScreensaverService.LoadConfig().IdleMinutes != 7) throw new Exception("didn't save");
    if (ScreensaverService.SleepTimes().Sleep is not (0 or null)) throw new Exception("sleep still on");
    bool want = ScreensaverService.InWindow(1140, 420, DateTime.Now.TimeOfDay.TotalMinutes);
    ScreensaverService.TurnOff("Smoke test");
    ScreensaverService.RunAuto(); // a run in the middle of the window mustn't undo a hand-made "off"
    if (ScreensaverService.Status().Enabled) throw new Exception("the schedule undid a hand-made off");
    c = ScreensaverService.LoadConfig();
    Console.WriteLine("      " + ScreensaverService.SaveSchedule(c, keepAwake: false)); // saving again drops the override
    if (ScreensaverService.Status().Enabled != want) throw new Exception("saving didn't put the scheduled state on");
    if (ScreensaverService.SleepTimes() != before) throw new Exception($"sleep not put back: {ScreensaverService.SleepTimes()}");
    c.Enabled = false;
    Console.WriteLine("      " + ScreensaverService.SaveSchedule(c, keepAwake: false));
    if (ScreensaverService.ScheduleTaskExists()) throw new Exception("task not removed");
    c.Enabled = true; c.OffMinute = c.OnMinute;
    try { ScreensaverService.SaveSchedule(c, false); throw new Exception("took the same time twice"); } catch (InvalidOperationException) { }
});
Step("Screensaver: phone page", () =>
{
    foreach (var (a, want) in new[] { ("100.64.0.1", true), ("100.127.255.254", true), ("100.63.0.1", false), ("100.128.0.1", false), ("192.168.0.10", false), ("::ffff:100.100.1.1", true), ("fd7a:115c::1", false) })
        if (ScreensaverService.IsTailscaleRange(System.Net.IPAddress.Parse(a)) != want) throw new Exception("address range: " + a);
    var key = ScreensaverService.RemoteKey();
    if (key.Length != 24 || ScreensaverService.RemoteKey() != key) throw new Exception("key");
    using var stop = new CancellationTokenSource();
    var serving = ScreensaverService.ServeAsync(System.Net.IPAddress.Loopback, 18791, stop.Token);
    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri("http://127.0.0.1:18791"), Timeout = TimeSpan.FromSeconds(30) };
    (int Code, string Body) Ask(string method, string path)
    {
        using var r = http.Send(new HttpRequestMessage(new HttpMethod(method), path));
        return ((int)r.StatusCode, r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
    }
    void Expect(int code, string method, string path)
    {
        var got = Ask(method, path).Code;
        Console.WriteLine($"      {method} {path.Replace(ScreensaverService.RemoteKey(), "KEY")} -> {got}");
        if (got != code) throw new Exception($"wanted {code}");
    }
    Expect(404, "GET", "/");
    Expect(404, "POST", "/wrongkey/off");
    Expect(404, "POST", $"/{key}/unlock");
    Expect(303, "GET", $"/{key}/on"); // looking at the address must not press the button
    if (ScreensaverService.Status().Enabled && ScreensaverService.LoadOverride()?.On == true) throw new Exception("GET changed something");
    Expect(303, "POST", $"/{key}/on");
    if (!ScreensaverService.Status().Enabled) throw new Exception("on didn't work");
    var page = Ask("GET", $"/{key}/");
    if (page.Code != 200 || !page.Body.Contains("Turn off") || page.Body.Contains("{{")) throw new Exception("page: " + page);
    Console.WriteLine("      showing when off is pressed: " + ScreensaverService.Status().Running);
    Expect(303, "POST", $"/{key}/off");
    if (ScreensaverService.Status().Enabled) throw new Exception("off didn't work");
    if (!Ask("GET", $"/{key}/").Body.Contains(">Off<")) throw new Exception("page doesn't say Off");
    var newKey = ScreensaverService.NewRemoteKey();
    Expect(404, "POST", $"/{key}/on"); // old links stop at once
    Expect(200, "GET", $"/{newKey}/");
    using (var slow = new System.Net.Sockets.TcpClient("127.0.0.1", 18791)) // a stuck phone doesn't block the next one
        Expect(200, "GET", $"/{newKey}/");
    stop.Cancel();
    try { serving.Wait(5000); } catch (AggregateException) { }
    foreach (var l in ScreensaverService.RecentHistory(6)) Console.WriteLine("      " + l);
});
var progress = new Progress<(double, string)>(p => Console.WriteLine($"      .. {p.Item2}"));
var drive = BenchmarkService.TestableDrives().FirstOrDefault();
Console.WriteLine("Drives: " + string.Join(", ", BenchmarkService.TestableDrives().Select(d => d.Text)));
Step("Benchmarks (all)", () =>
{
    var r = BenchmarkService.Run(new BenchmarkOptions { Cpu = true, Memory = true, Gpu = true, Disk = drive.Root != null, DiskRoot = drive.Root, Label = "CI" },
                                 () => (null, null), progress, CancellationToken.None);
    foreach (var l in BenchmarkService.Compare(r, null)) Console.WriteLine($"      {l.Test,-48} {l.Now}");
    Console.WriteLine($"      GPU: '{r.Gpu}' notes: {r.Notes}");
    if (r.CpuSingle is not > 0 || r.CpuMulti is not > 0 || r.MemReadGBs is not > 0 || r.MemLatencyNs is not > 0) throw new Exception("missing results");
});

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;
