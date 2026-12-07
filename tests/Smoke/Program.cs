using System.IO;
using System.Diagnostics;
using MoorePCMechanic.Services;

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
