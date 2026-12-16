# Moore PC Mechanic: Development Log

**Developer:** John Moore
**Project:** Moore PC Mechanic, a Windows system-health, monitoring and benchmark app (C#, WPF, .NET 8, Visual Studio)
**Goal:** One tool that combines what Driver Booster and System Mechanic do: health checks, live resource monitoring, benchmarks and upgrade advice, so I can tune my own PC and judge upgrades with real numbers.

Each entry records what was built, why, and the concepts behind it. The Git commit history on GitHub is the detailed, timestamped record of every change.

---

## 2026-11-08: v0.1, Phase 1 (inventory + live monitoring)

**Built**
- Overview tab with live tiles for CPU, GPU, video memory, system memory and the hottest drive, color-coded when hot.
- Full hardware inventory: CPU, motherboard/BIOS, each RAM stick's slot and part number, drives with health and free space, USB controllers.
- "Mechanic's notes": plain-English findings such as single-channel RAM, RAM running below its rated speed, an old BIOS or GPU driver, low disk space, drive wear and long uptime.
- Live sensors tab (min/max, filter, CSV logging), a processes tab (CPU and memory per program), a copyable text report and a "Restart as admin" button.
- Build-Exe.bat to produce a single portable .exe.

**Concepts:** WPF desktop UI (XAML + C#), reading hardware through WMI and LibreHardwareMonitor, admin elevation through an app manifest, single-file .NET publishing.

---

## 2026-11-10: v0.2, In-app updates + GitHub

**Problem:** Every upgrade meant running a full build on my PC.

**Built**
- **In-app updater** (`Services/UpdateService.cs`, `UpdateWindow.xaml`): the app checks GitHub for a newer release, shows what changed, downloads the new .exe, verifies it, swaps itself and restarts. It also has a "Check for updates on startup" option and "Skip this version."
- **Safe self-replacement:** Windows won't let a running .exe be overwritten, but it does allow renaming one. The updater renames the running file to `.old`, moves the new one into place, relaunches, and deletes `.old` on the next start. If the swap fails, the original is put back.
- **Integrity check:** each release includes a SHA-256 fingerprint. The updater refuses to install a download that doesn't match it.
- **GitHub repository + automated builds (CI/CD):**
  - `build.yml` compiles the app on GitHub's Windows servers on every push, so errors are caught before release.
  - `release.yml`: when the version number in the project file goes up (for example to 0.2.0), GitHub builds the .exe, attaches its fingerprint and publishes a Release (tag v0.2.0) with notes pulled from CHANGELOG.md.

**Concepts:** version control with Git, semantic versioning (major.minor.patch), continuous integration and delivery (GitHub Actions), REST APIs (GitHub Releases API, JSON parsing), async downloads with progress reporting, cryptographic hashing for integrity.

**Result:** New versions now reach the app with one click from inside it. No local build needed after this one.

---

## 2026-11-10: v0.3, Audio & calls tab + new icon

**Problem:** During Zoom classes, Windows kept switching away from my wireless headset (Razer Barracuda) to other devices, and the sound cut out. I need reliable audio for school and VA video sessions for the next 20+ weeks, and I'm keeping the wireless headset.

**Built**
- **Audio Guard** (`Services/AudioService.cs`): listens for Windows' audio device notifications. When the default speaker or mic changes to anything but my chosen headset, it sets the headset back for all three Windows roles (console, multimedia, communications). It backs off for a minute if another program keeps fighting it, so it can't flip-flop forever.
- **Dropout tracker:** records when the headset disappears and reappears, and for how long. This separates two different problems: Windows switching devices (software) versus the wireless link dropping (radio signal or USB power).
- **Call-ready check** (`MainWindow.Audio.cs`): opens the mic for 5 seconds to measure real input level, checks defaults, mute, volume and the camera, and offers a one-click fix.
- **System fixes:** Windows call "ducking" (registry), USB selective suspend (powercfg), per-port USB power saving (WMI, admin).
- **New icon:** dial torque wrench, drawn with a Python script.

**Concepts:** Windows Core Audio (WASAPI) through the NAudio library, COM interop (calling Windows' IPolicyConfig interface from C#), event-driven programming and thread marshaling to the UI thread, the Windows registry, WMI, partial classes to keep a large window's code organized.

**Delivery:** first version delivered through the in-app updater built in v0.2.

**v0.3.1 (same day):** icon redesigned as a mashup: torque wrench over the original gear and heartbeat line. The drawing script is saved in `tools/make_icon.py`. This small release doubles as a live test of the in-app updater.

**Tested 2026-11-10, 8:13 PM:** first real in-app update on my PC. v0.2.0 found v0.3.1 on GitHub, downloaded and verified it, swapped itself and restarted. The leftover old file was cleaned up automatically. The updater works end to end.

---

## 2026-11-11: v0.4, Drivers tab + Benchmarks tab

**Goal:** the two features that make this a real "Driver Booster + System Mechanic" replacement. Drivers should update with one click, and benchmarks should prove whether an upgrade (RAM, the planned RTX 5070 Ti, a driver) actually helped.

**Built: drivers** (`Services/DriverService.cs`, `MainWindow.Drivers.cs`)
- **Inventory:** WMI `Win32_PnPSignedDriver` lists every driver (maker, version, date). `Win32_PnPEntity` with a non-zero `ConfigManagerErrorCode` finds problem devices, translated from Device Manager's error codes into plain English.
- **Windows Update drivers:** uses the Windows Update Agent COM API (`Microsoft.Update.Session`) through C#'s `dynamic` late binding. It searches `IsInstalled=0 and Type='Driver'`, then downloads and installs each chosen update and reports the result and whether a restart is needed.
- **Safety net:** before any install, `SystemRestore.CreateRestorePoint` (WMI) makes an undo point. It also detects when Windows skips one because a restore point was already made in the last 24 hours.
- **NVIDIA one-click:** NVIDIA's public lookup service maps the card name to its product IDs and returns the newest driver version and download link. Windows shows NVIDIA versions differently (32.0.15.6614 = 566.14), so the app converts between the two. The installer is downloaded only from nvidia.com and must pass Windows' Authenticode check (`WinVerifyTrust`) with "NVIDIA Corporation" as the signer before it runs silently (`-s -noreboot`).

**Built: benchmarks** (`Services/BenchmarkService.cs`, `Services/GpuBenchmark.cs`, `MainWindow.Benchmarks.cs`)
- **Processor:** a mixed workload (integer hashing, branches, floating-point Mandelbrot) kept inside the CPU cache, timed on one thread and then on every thread. While it runs, the app samples temperature and core clocks from the sensor loop to spot throttling.
- **Memory:** 512 MB buffers (far bigger than any cache) read with SIMD vectors and copied on all cores for bandwidth. Latency comes from a 256 MB random pointer chase (Sattolo's shuffle), where every step depends on the previous one.
- **Drive:** a 2 GB file opened with Windows' file cache turned off (`FILE_FLAG_NO_BUFFERING` + write-through), so the drive itself is measured. It does 1 MB sequential writes and reads with 8 workers, plus 4 KB random reads at 1 and 16 at a time. The data is random so drives can't cheat by compressing it.
- **Graphics card:** a Direct3D 11 compute shader (HLSL, compiled at run time) runs about 2 million GPU threads of multiply-add chains to measure TFLOPS. Copying a 512 MB buffer on the card measures video memory bandwidth. The test picks the adapter with the most video memory and skips Windows' software renderer.
- **History:** every run is saved to `Documents\Moore PC Mechanic\benchmarks.json` with a label and a snapshot of the hardware (CPU, RAM configuration, GPU and driver version). The app compares runs and colors the changes.

**Testing on a real Windows machine:** I added a smoke test (`tests/Smoke`, `.github/workflows/smoke.yml`) that runs the driver and benchmark code on GitHub's Windows servers. Its first run caught three things before release:
- The CPU score scale was 100× too big.
- The memory latency test was only 32 MB, small enough to fit in a server CPU's cache, so latency looked too good.
- The graphics test chose Windows' software renderer on a machine with no real GPU.

All three were fixed. The NVIDIA lookup returned the current driver (621.14) for both an RTX 4070 and an RTX 5070 Ti.

**Concepts:** COM automation and late binding, WMI, System Restore, digital signatures (Authenticode), REST/XML/JSON parsing, multithreading with `Parallel.For` and atomics, SIMD (`Vector<T>`), unmanaged aligned memory and `unsafe` pointers, unbuffered file I/O, GPU compute shaders (Direct3D 11, HLSL), measurement design (warm-ups, best-of-N, defeating caches and compression), automated testing in CI.

---

**v0.4.2 and v0.4.3 (same evening): two real-world bugs**
- *0 °C processor:* LibreHardwareMonitor reports 0 for CPU temperature sensors it can't read (the PawnIO driver wasn't installed). Impossible temperatures are now treated as "no reading", and a "Turn on CPU temperature" button installs PawnIO after checking its signature.
- *"Windows blocked the update" in admin mode:* the update folder still held `MoorePCMechanic.exe.old` from the previous update. A second copy of the app (started minimized with Windows for Audio Guard) was still running from that old file, so Windows wouldn't let it be deleted. Renaming a running .exe is allowed, but deleting one is not. Fix: if the old file is locked, the updater moves the current version to a uniquely named `.old-<timestamp>` file. Cleanup removes every `.old*` file it can, and a freshly updated copy closes older copies still running. Lesson: in-place self-update has to assume more than one copy of the app may be running.

---

**v0.4.4: temperature units.** Added °F and K alongside °C (`Services/Temp.cs`). Sensors always report Celsius, so values stay in °C internally (warning thresholds, saved benchmark data) and are converted only for display: °F = °C × 9/5 + 32 and K = °C + 273.15. All display code goes through one formatter, so a single setting changes every screen, and the choice is saved in the user's AppData. Concepts: separating data from presentation, unit conversion, persisted user preferences.

---

## 2026-11-13: v0.5, Tune-up

**Goal:** one button that makes the PC run as smoothly and efficiently as possible, safely and reversibly.

**Built** (`Services/TuneUpService.cs`, `MainWindow.TuneUp.cs`)
- **Scan:** each check reports its current state, why it matters, and whether it can be fixed automatically (orange) or needs the user to act (blue advice).
- **Fixes:**
  - Power plan through `powercfg`, restoring the hidden built-in High performance plan if Windows has removed it.
  - Game Mode and hardware-accelerated GPU scheduling through the registry.
  - Junk cleanup: only Windows' disposable temp and cache folders, skipping files in use and temp files newer than a day.
  - Recycle Bin through the Shell API, `SHEmptyRecycleBin`.
  - SSD re-TRIM through `defrag /L`.
- **Startup apps:** read from the Run registry keys (64- and 32-bit) and the Startup folders. They're turned on and off through Explorer's `StartupApproved` values, the same mechanism Task Manager uses: first byte 02 = on, 03 = off, followed by a timestamp. The app's entries are never deleted.
- **Safety:**
  - A System Restore point is made before every tune-up.
  - Each change records its previous value in `tuneup-undo.json`, so "Undo" can restore the exact earlier state, including deleting a registry value that didn't exist before.
  - Deleted junk can't be restored, and the app says so.
- **Deep repair:** runs DISM `/RestoreHealth`, then `sfc /scannow`, reads their output (SFC writes UTF-16) and summarizes it.

**Testing:** the smoke test on GitHub's Windows servers ran a full scan, applied every fix (it cleared 287 MB of temp files on the test machine) and then the undo, before release.

**Concepts:** Windows power management, the registry (including 32/64-bit views and binary values), Shell API P/Invoke, running and parsing system tools, designing reversible changes (undo logs, restore points), user consent for destructive actions.

---

**v0.5.1: automatic tune-up.**
- The app now has a headless mode: `MoorePCMechanic.exe --tuneup` runs without a window. App startup was changed from XAML's `StartupUri` to creating the window in code, so this mode can skip it.
- A weekly Windows Task Scheduler task is registered from an XML definition through `schtasks /Create /XML`. It runs as the signed-in user with highest privileges. It uses `StartWhenAvailable`, so a missed time runs after the PC wakes, and has a one-hour limit.
- The automatic run applies only fixes that are safe without a person present. Anything needing a decision (restart, Recycle Bin, startup apps) is logged as advice instead.
- The app reads the schedule back from Windows instead of keeping its own copy, so the settings shown always match what Windows will actually do.
- The smoke test creates, reads back and removes the real scheduled task on a Windows server.
- Concepts: Windows Task Scheduler, headless/command-line modes for GUI apps, least-surprise automation (only unattended-safe actions).

---

---

## 2026-11-23: v0.7, System check (hardware + security diagnostic)

**Goal:** a full system check for my old PC (32 GB DDR4, dead power supply) when it gets the 650 W supply and comes back to life. One button should answer: are the drives, memory, cooling and power supply healthy, did anything crash, and is the Windows install safe to put back on the internet?

**Built** (`Services/HardwareCheckService.cs`, `Services/SecurityService.System.cs`, `Services/MemoryTest.cs`, `Services/StressTest.cs`, `MainWindow.SystemCheck.cs`)
- **Drives:** the Windows Storage API (`MSFT_PhysicalDisk`) gives health, media type and bus; its related `MSFT_StorageReliabilityCounter` gives power-on hours, temperature, wear and uncorrected errors (admin). For SATA drives the app also reads raw SMART data (`MSStorageDriver_FailurePredictData`): 512 bytes holding 30 attribute slots of 12 bytes. Attribute 5 is reallocated sectors, 197 pending, 198 offline-uncorrectable, 9 power-on hours, 194 temperature. The raw value is 6 little-endian bytes. SMART entries are matched to drives by normalizing the model names. `MSFT_Partition.IsBoot` tells which drive holds Windows.
- **Event log:** `EventLogReader` with XPath queries (`timediff(@SystemTime)`) for drive errors (disk, Ntfs, storahci, stornvme), WHEA hardware errors, blue screens (event 1001, stop code pulled from the text and translated), Kernel-Power 41 (lost power without shutting down) and the Windows Memory Diagnostic result.
- **Sensors:** LibreHardwareMonitor's motherboard voltages are matched to the +12 V, +5 V and +3.3 V rails and the CMOS battery by name. A value far from the rail's nominal voltage means the board's scaling is unknown, so it's ignored instead of reported as a failure. The ATX standard allows ±5%.
- **Clock:** compares the PC clock with the `Date` header from Microsoft's connectivity-test page. It's plain HTTP on purpose, because a wrong clock breaks HTTPS certificate checks.
- **Windows 11 readiness:** `GetFirmwareType` (kernel32) for UEFI vs legacy BIOS, `Win32_Tpm` for TPM 2.0, and a rule-based processor check (Intel Core 8th gen+, AMD Ryzen 2000 Zen+ and newer) with unit tests in the smoke test.
- **Security additions:** a table of Windows builds and their end-of-updates dates (24 months for Home/Pro, 36 for Enterprise/Education), Windows Update history through the Update Agent COM API (`QueryHistory`), SMB1 via its driver service, the Guest account by its well-known SID ending in -501, and installed programs read from the Uninstall registry keys (64-bit, 32-bit and per-user views).
- **Quick memory test:** allocates 256 MB blocks of unmanaged memory (`NativeMemory.AlignedAlloc`) up to 75% of free memory, then writes and verifies six patterns in parallel: zeros, ones, two checkerboards, each word's own address (catches address-line faults), and xorshift pseudo-random data that is regenerated from the same seed to verify.
- **Power & cooling test:** one thread per logical processor running `Vector<double>` multiply-adds plus integer xorshift, and the Direct3D compute shader from the GPU benchmark in a loop. Sensors are sampled every second. Throttling = clock at the end vs the first 20 seconds. A marker file is written before the load starts; if the app finds it at the next start and Windows has booted since the test began (boot time from `Environment.TickCount64`), the PC went down under load.

**Concepts:** S.M.A.R.T. and binary parsing, WMI associations (`GetRelated`), Windows event log XPath, hardware error architecture (WHEA), bug check codes, ATX power-supply tolerances, HTTP date headers, firmware types (UEFI vs BIOS), TPM, software lifecycle data, memory-test pattern design, stress testing and crash detection across restarts.
- **AMD Radeon** (`Services/AmdGpuService.cs`): AMD has no public per-card driver lookup like NVIDIA's, and splits cards across driver branches, so the app reads what's installed instead of guessing download links. AMD's installer writes the Adrenalin release into the display adapter's class key (`HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-...}\000N`, value `RadeonSoftwareVersion`), matched to the card by `DriverDesc`. The card name decides the branch (RX 5000+ current, RX 400/500 and Vega older, HD/R7/R9 legacy), with unit tests in the smoke test. Updating is handed to AMD Software: Adrenalin Edition or AMD's Auto-Detect tool.


---

## 2026-11-29: v0.8, Fix printer and Printer guard

**Goal:** the shop copier (Konica Minolta bizhub C250i) is switched off every night because it uses a lot of power, and printing, especially from the hydrostatic test PC, doesn't work right after it's turned back on. One button should fix it, and the PC should fix itself without anyone clicking anything.

**Built** (`Services/PrinterService.cs`, `MainWindow.Printers.cs`)
- **Reading the setup:** WMI `Win32_Printer` (port, driver, `WorkOffline`, `ExtendedPrinterStatus` 7 = offline, 8 = paused), `Win32_TCPIPPrinterPort` (host address, SNMP) and `Win32_PrintJob` (status, time submitted). The port name tells how a printer is connected: a Standard TCP/IP port, `WSD-…` (Web Services for Devices), `USB…`/`DOT4…`, a `\\server\printer` share, or a software printer (PDF, XPS, OneNote) that's skipped.
- **Finding the printer's address** when it's on WSD or USB: an IP in the printer's own name, then Windows' WSD device list in the registry (`HKLM\SYSTEM\CurrentControlSet\Enum\SWD\DAFWSDProvider`, `LocationInformation` holds the device's URL), then another printer of the same model (matched on model numbers like "C250i") that already has a fixed address.
- **Is it on?** A TCP connection to the printing ports (9100 RAW, 631 IPP, 515 LPD) or its web page (80), 1.5 seconds each.
- **Fixes:** `sc.exe` for the print spooler; PowerShell's PrintManagement cmdlets (`Add-PrinterPort`, `Set-Printer -PortName`, `Restart-PrintJob`, `Remove-PrintJob`) through `-EncodedCommand` so printer names with quotes or spaces can't break the command; the port's `SNMP Enabled` registry value under the Standard TCP/IP Port monitor; WMI `Put()` for `WorkOffline` and the `Resume` method for paused printers. While the spooler is stopped, spool files older than 12 hours are removed (jobs stuck "deleting").
- **Printer guard:** a hidden scheduled task (logon trigger plus a time trigger repeating every 5 minutes) runs `MoorePCMechanic.exe --fix-printers` with no window. It only acts when a printer answers but has a problem, and won't repeat the same fix within an hour, so a printer that's simply switched off overnight produces no noise.

**Concepts:** the Windows print spooler and port monitors, WSD vs Standard TCP/IP ports, SNMP printer status, WMI methods and writable properties, TCP port probing, idempotent self-healing automation.


---

## 2026-12-05/06: v0.9, Lights (RGB looks on a schedule)

**Goal:** the shop PC's RGB (Razer BlackWidow keyboard, Basilisk mouse, Firefly mousepad, Tartarus keypad, and the case fans) should follow a daily schedule (green by day, off from 1900 to 0700) without anyone clicking anything. Then: a simple LED tab to pick colors, cycles and patterns, and set times.

**Hardware lesson first:** the case fans weren't controllable by any software. They were plugged into CyberPowerPC's own little ARGB hub (board GYPCB-21045A-1), which takes its commands only from the case's LED button ("RESET SW" cable) and has no motherboard sync input fitted. Moving the fans' 3-pin 5 V ARGB plugs from the hub to the motherboard's ARGB_V2 headers put them under software control. Daisy-chained ARGB fans share one data line, so the motherboard treats a chain as one longer LED strip. In OpenRGB, each Gigabyte ARGB header starts with a zone size of 0 LEDs and has to be resized before it lights; one header also had its color order set to OFF.

**Debugging the schedule (two days, three wrong turns):**
1. *Profiles:* the first version ran `OpenRGB.exe --noautoconnect --profile "Off"`. The task ran, but OpenRGB printed "Profile not found or empty": this OpenRGB build kept the profiles somewhere other than its `profiles` folder (still empty after re-saving), so the command line never found them. **Lesson:** read the tool's output before guessing; "it ran" is not "it worked".
2. *Permissions:* OpenRGB also printed PawnIO "Permission Denied" errors. Running as administrator removed those, but the fans still didn't change: those errors were about RAM and SMBus devices, not this board's lighting controller.
3. *Options:* in OpenRGB 1.1 `-s` means **speed** and the zone-size option is `-sz`. My first zone-size commands had silently set speed. **Lesson:** check the exact version's `--help`, not docs from another version.
4. *The real cause:* setting the motherboard to green **in the OpenRGB window** worked instantly, while every command-line attempt failed. The motherboard headers only hold a color while OpenRGB keeps running. A command-line copy sets the color, exits, and the board falls back to its stored effect. The Razer devices keep their color, which is why only the fans looked broken.
5. *Fix:* OpenRGB runs in the tray with its SDK server on (`--server --startminimized`, enabled with OpenRGB's own `--autostart-enable`). Without `--noautoconnect`, OpenRGB's command line connects to that local server "instead of detecting devices from this instance" (from OpenRGB's ResourceManager source), so the running copy applies the change and keeps holding it.

**Built** (`Services/LightingService.cs`, `MainWindow.Lights.cs`)
- **Looks:** effect + color + speed + brightness. The app asks OpenRGB for every device's modes (`OpenRGB -ld`, parsed from lines like `Modes: Direct Static "Spectrum Cycle" [Breathing]`) and maps each app effect to the closest mode name per device: a small synonym table (Color cycle = "Spectrum Cycle" on Razer, "Color Cycle" on Gigabyte). One command applies everything: `-d 0 -m "Breathing" -c 00FF00 -s 50 -b 100 -d 4 -m ...`. A device without the effect gets the plain color, and the tab says so. Off is Direct black rather than a hardware Off mode, because Direct is what the motherboard headers follow.
- **Server check:** before every change, the app checks TCP 127.0.0.1:6742. If OpenRGB isn't running, it starts it in the tray with the server. If it's running without the server (opened from the Start menu), it's restarted with it, because a second copy can't take the motherboard lights from the first.
- **Schedule:** a list of (time, look) rows in `lights.json`. One task gets a daily trigger per row, plus sign-in (1 minute delay) and wake from sleep (event trigger on `Microsoft-Windows-Power-Troubleshooter` event 1, 15 seconds delay). Every run executes `MoorePCMechanic.exe --lights-auto`, which applies the row in charge now: the latest row at or before the current time, or yesterday's last row before the first one. That makes extra runs harmless (idempotent), and a restart after a power outage puts the right look back by itself.
- **No double schedules:** saving finds and deletes any other scheduled task whose action runs OpenRGB.exe (the hand-made PowerShell "RGB Schedule"), by reading `schtasks /Query /FO CSV /V`.

**Concepts:** addressable RGB (5 V, data, ground; WS2812-style LED chains), ARGB headers vs 12 V RGB headers, vendor lock-in vs open protocols, client/server control of hardware (one process owns the device, others talk to it), command-line automation of a GUI app, Task Scheduler event triggers, idempotent scheduled jobs, time windows that wrap past midnight, debugging by isolating one variable at a time.


---

## 2026-12-15: v0.10, Screensaver (times, remote desktop, phone switch)

**Goal:** set on and off times for the screensaver, still be able to remote in, and turn the screensaver on and off from somewhere else.

**Design decisions** (`Services/ScreensaverService.cs`, `Services/ScreensaverService.Remote.cs`, `MainWindow.Screensaver.cs`)
- **The schedule flips a switch instead of starting the screensaver.** Windows' own idle timer decides when it shows. If the app started it at 1900 on the dot, it would cover the screen in the middle of a call or a remote session. Mouse and keyboard from remote desktop reset the same idle timer, so a remote user counts as someone at the PC.
- **Sleep, not the screensaver, is what blocks remoting in.** The tab reads the plugged-in sleep and hibernate times from the power plan (`PowerReadACValueIndex`) and can set them to never. The old values are saved with the plan's ID, so unticking puts back exactly what was there.
- **Manual choice vs schedule:** a hand-made on or off is stored with its time and wins until the next scheduled time. `Wanted()` is a pure function of (settings, override, now), so the midnight cases are covered by tests instead of by waiting up.
- **Starting it:** the same message Windows uses (`WM_SYSCOMMAND` / `SC_SCREENSAVE`), so Windows still locks afterwards when the password box is ticked. **Stopping it:** closing the `.scr` program. With the password on, Windows shows the lock screen next. The app never tries to get past it.
- **Found by rehearsing it on a real Windows machine:** the first version's phone **Turn off** failed exactly when it was needed, with "operation in progress". A measuring script showed why: `SystemParametersInfo` refuses screensaver changes while one is showing, *and keeps refusing after it has closed* until Windows sees mouse or keyboard input, which never comes when the button is pressed on a phone. Now the app closes the screensaver, nudges the mouse one pixel and back with `SendInput`, then changes the setting. Windows ignores that nudge at the lock screen, so there the change is written down and made at unlock (a `SessionUnlock` trigger on the schedule task, or the phone page's helper). **Lesson:** compiling and unit tests didn't show this; pressing the real button did. And measure before fixing: my first fix (close it first, then retry for 3 seconds) was a guess and failed the same way.
- **Phone page:** a small `TcpListener` web server with no scripts and two POST buttons. Layers: it listens only on the Tailscale address (100.64.0.0/10, on an adapter named Tailscale), the firewall rule only allows that range, and the link holds a 24-character random key compared in constant time. Opening a link never changes anything; only the buttons do (GET vs POST), and the answer redirects so a refresh doesn't press the button again.
- **Least privilege:** both Windows tasks run without admin rights. Admin is only needed once, to add the firewall rule.
- **Staying up:** a task starts the helper at sign-in and again every 5 minutes. A named mutex makes extra copies quit, so the same task is both the starter and the watchdog, including after the app updates itself and closes the old copy.

**Concepts:** Win32 `SystemParametersInfo`, idle timers, terminal-services session state (locked or not), power plans and their GUIDs, pure functions for time logic, overlay networks (WireGuard/Tailscale) and the CGNAT address range, HTTP by hand (request line, status codes, POST/redirect/GET), defense in depth, least privilege, watchdogs and single-instance mutexes.


---

## 2026-11-29 and 12-15: v0.10.1, security fixes (security review)

**Why:** security review of all of John's apps, held to the same standard as kht-checkin.

**Found and fixed**
- **Admin tasks ran a file the user could change.** The weekly tune-up and security-pause resume tasks run with `HighestAvailable` (admin) but started `UpdateService.CurrentExePath`, the downloaded .exe in a user-writable folder. Malware running as John (no admin) could replace that file and be started with admin rights by Task Scheduler: a privilege escalation (CWE-732, weak permissions on a file run by a privileged task). New `Services/ProtectedCopy.cs` copies the .exe into `C:\Program Files\Moore PC Mechanic` (inherits Program Files permissions: Users can read and run, only Administrators and SYSTEM can write) and both tasks point there. On every admin start the app re-creates existing tasks and refreshes the copy (`ProtectedCopy.UpgradeScheduledTasks`), which moves tasks made by older versions and keeps the copy current after updates. If a task is running the old copy during a refresh, the old copy is kept and refreshed next time.
- **The updater failed open.** It checked the SHA-256 fingerprint only if the release had one, and skipped the check when the fingerprint was empty. Now `CheckAsync` doesn't offer a release without `MoorePCMechanic.exe.sha256`, and the install requires a full 64-character fingerprint that matches.
- Added `CLAUDE.md` (security rules for AI-assisted work on this repo) and `.claude/settings.json` (blocks reading key files, force pushes, `--no-verify` and `sudo`).

**To test on SHOP-DESK:** open the app, Restart as admin, then check Task Scheduler: Moore PC Mechanic folder > "Automatic tune-up" > Actions should show `C:\Program Files\Moore PC Mechanic\MoorePCMechanic.exe --tuneup`. Right-click > Run, and a new line should appear in Documents\Moore PC Mechanic\tuneup-history.txt.

**Concepts:** privilege escalation through writable task binaries, Windows file permissions (ACL inheritance under Program Files), fail open vs. fail closed. A fingerprint next to the download proves the file arrived intact, not who built it; proving that needs a signature from a key kept off GitHub (see the security plan).

**Dec 15, bringing it up to date:** this work waited in a pull request as v0.7.1 while v0.8 to v0.10 went out, so it no longer merged cleanly. Reading it against the newer code turned up more than text conflicts: the Printer guard (v0.8) and the Lights schedule (v0.9) were written after the review and had the same weakness. Both now start the protected copy and are moved over on an admin start like the others. The screensaver tasks run without admin rights, so they don't need it. Also fixed: replacing a copy that's running fails with "access denied" rather than a sharing error, which the first version didn't catch. The smoke test now reads every task the app makes and fails if one with admin rights points anywhere but the protected copy. **Lesson:** a security fix that sits unmerged doesn't protect anything, and new code keeps repeating the old pattern until a test forbids it.


---

## 2026-12-15: v0.10.2, security review of the whole app

**Goal:** "fix all security issues". The question for every line that can run with admin rights: what could a program *without* admin rights, or a device on the network, do to steer it?

**Found and fixed** (most of it in the new `Services/Safe.cs`, so there's one right way to do each thing)
- **Command injection through printer names (CWE-78).** PowerShell treats the curly quotes U+2018 to U+201B as quotes too, and only straight ones were escaped. A test shows the old way being broken into and the new one holding. The worst find: Printer guard runs as admin every 5 minutes and printers name themselves.
- **Search order (CWE-426/427).** `Process.Start("sc.exe")` looks in the app's own folder first. A test plants a fake sc.exe and shows it running the old way. Now Windows tools are started by full path, PowerShell only sees Windows' own modules, and `SetDefaultDllDirectories` keeps DLLs in the app's folder from being loaded by name.
- **Self-extraction to %TEMP% (CWE-379).** A single-file .NET app unpacks native DLLs to a predictable temp folder before any of its code runs, and trusts what's already there. `IncludeNativeLibrariesForSelfExtract` is now off, the five WPF DLLs are embedded as resources by a build target, and `NativeParts` (a module initializer, so it runs before WPF) unpacks them where only administrators can write, compares every byte and loads them by full path. Windows then uses those already loaded modules by name.
- **Check, then use (CWE-367).** Downloaded installers and task XML sat in the temp folder between being written and being used. Installers are now held open so they can't change, and with admin rights both live under Program Files.
- **State a normal program could edit.** The security pause was a JSON file in ProgramData; deleting it left Memory integrity off for good, because "no record" was read as "nothing to do". It's now in HKLM, and no record means protections on (fail closed). The tune-up undo file is still in Documents, so its values are checked.
- **Deleting as admin (CWE-59).** The weekly cleanup could be steered by changing TEMP or by swapping a folder for a junction between listing and deleting. `DeleteExactly` opens the file, asks Windows where that handle really is, and deletes through the same handle.
- **Least privilege:** the Lights task ran as admin for no reason and could start an OpenRGB.exe from the user's own folder.
- **Supply chain:** GitHub Actions are pinned to exact commits, Gitleaks to a fixed checksum, and NuGet warns about known holes in indirect packages too.

**What this can't fix**
- Windows lets any program running as you change your environment variables and registry, and .NET reads some of them (a profiler, for example) before any app code runs. Microsoft doesn't treat UAC as a security boundary for the same user. The real protection there is not running unknown programs.
- The downloaded .exe isn't code-signed, so "Restart as admin" shows an unknown publisher. A certificate costs money every year.

**Lesson:** tests that try the attack are worth more than tests that check the fix. Two of them showed the old code really being broken into.

**Concepts:** privilege escalation, injection and quoting rules, DLL and program search order, TOCTOU races, junctions and reparse points, handle-based file operations, Authenticode and revocation, fail closed, least privilege, software supply chain, threat modeling.
