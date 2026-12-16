# Changelog - Moore PC Mechanic

## v0.10.2 - Dec 15, 2026 (Security review of the whole app)
The app changes Windows settings with admin rights, so this version makes sure nothing else on the PC can borrow them.
- **Printer names can't run commands.** A printer name with a curly quote in it could break out of the command the Printer fix runs as admin. Printers on the network choose their own names.
- **Windows tools are started by full path.** Before, a fake sc.exe or powershell.exe next to the app (in Downloads, for example) would have been run instead of Windows' own.
- **Nothing is unpacked into the temp folder any more.** The app's five helper files are checked byte by byte and, with admin rights, kept in C:\Program Files\Moore PC Mechanic, where other programs can't swap them.
- **A security pause always ends.** The record of it moved from a file any program could delete to a protected place. If the record is ever missing, the protections are turned on.
- **The cleanup can't be tricked** into deleting files outside the temp folders through links or a changed temp folder.
- **Installers (NVIDIA, PawnIO)** are locked while they're checked and run, kept out of reach when the app has admin rights, and have to be signed by exactly the right company. Cancelled signatures are refused.
- **The Lights schedule no longer runs with admin rights**; it never needed them. Open the app once with **Restart as admin** to move an existing schedule over.
- **Links and Settings pages** open with normal rights even when the app runs as admin.
- The updater only takes files from this project's own releases, and the undo file can only put back what a tune-up changes.

## v0.10.1 - Dec 15, 2026 (Security fixes)
- **Everything the app runs on its own with admin rights now runs a protected copy of the app** in C:\Program Files\Moore PC Mechanic, where only administrators can change files: the weekly tune-up, the security-pause resume, the Printer guard and the Lights schedule. Before, those Windows tasks started the .exe in your own folder, so any program running as you could have swapped that file and gotten admin rights the next time one ran.
- **One thing to do:** open the app once with **Restart as admin**. That moves your existing tasks over. The protected copy is brought up to date each time the app runs as admin, so do it after updates too.
- **Updates must pass their safety check.** The updater now refuses any release that has no SHA-256 fingerprint, or whose fingerprint is empty, unreadable or doesn't match. Before, a release missing its fingerprint file would have installed unchecked.

## v0.10.0 - Dec 15, 2026 (Screensaver)
- **New Screensaver tab.**
  - **Times:** set when the screensaver comes on and goes off every day (for example on at 1900, off at 0700), how many minutes without use before it starts, and which screensaver to show. It never covers the screen while someone is using the PC, in person or through remote desktop.
  - **Turn on now / Turn off:** starts or ends it right away. Your choice holds until the next scheduled time.
  - **Remoting in:** one box keeps the PC awake while it's plugged in, because sleep is what cuts off remote desktop. Untick it and your old sleep time comes back. Another box sets whether Windows asks for a password when the screensaver ends.
- **On and off from your phone:** tick **Phone page on**, scan the code, and your phone or home PC gets a page with an on button and an off button.
  - It only works through your own Tailscale. It isn't open to the shop Wi-Fi or the internet, and the link has a private key in it. **New link** stops every old link.
  - It can only turn the screensaver on and off. It can't unlock the PC.
  - It starts by itself when you sign in, and comes back within 5 minutes if it ever stops.
- Settings are kept in Documents\Moore PC Mechanic\screensaver.json, and everything that happened in screensaver-history.txt (shown on the tab).

## v0.9.0 - Dec 6, 2026 (Lights)
- **New Lights tab** for RGB lighting through the free OpenRGB app, which runs the motherboard's light headers (case fans), Razer, Logitech, Corsair and more from one place.
  - **Look:** pick an effect (Solid color, Breathing, Color cycle, Rainbow wave, Flashing, Starlight or Off), a color (swatches or any 6-digit hex code), speed and brightness, then **Apply look**. **Lights off** turns everything off.
  - Each device gets the closest effect it has, since Razer says "Spectrum Cycle" where Gigabyte says "Color Cycle". A device without that effect shows the plain color, and the tab says which.
  - **Schedule:** a list of times, each with its own look (for example 0700 green, 1200 rainbow wave, 1900 off). Tick **Run this schedule every day** and Windows switches the lights at each time with no window. It also puts the right look back a minute after sign-in and 15 seconds after the PC wakes. If the PC was off at a switch time, it switches as soon as it's back on.
  - **Set up OpenRGB:** makes OpenRGB start at sign-in, minimized to the tray, with its local server on. The motherboard's light headers only hold a color while OpenRGB keeps running, so the app sends its commands to that running copy. If OpenRGB is open without the server, the app restarts it with the server on.
  - Saving the schedule **replaces scheduled tasks made by hand in PowerShell** that run OpenRGB, so two schedules never fight over the lights.
- Settings are kept in Documents\Moore PC Mechanic\lights.json, and everything the lights did in lights-history.txt (shown on the tab).

## v0.8.0 - Nov 29, 2026 (Fix printer + Printer guard)
- **New "Fix printer" button** (top of the window) and **Printers tab.** One click fixes everything it finds, with no questions:
  - Starts the Windows print service if it stopped, and sets it to start with Windows.
  - Brings printers that Windows marked **offline** or **paused** back online.
  - Printers connected by **auto-detect (WSD)** or a **USB cable**, which lose the printer after it's switched off and on, are moved to the printer's **fixed network address** (found from the printer's name, Windows' device list, or another printer of the same model).
  - Turns off Windows' **SNMP status check** on network printers, which leaves a printer stuck "offline" after it was switched off for the night.
  - **Stuck jobs:** sends them to the printer again; jobs stuck for more than 12 hours are cleared so they stop blocking the queue. The print service is restarted when needed.
  - If the printer isn't answering yet (just switched on and still warming up), it waits up to 3 minutes before giving up.
- **Printer guard:** tick it on the Printers tab and Windows Task Scheduler runs the same fixes every 5 minutes (and a minute after sign-in), with no window. It does nothing while the printer is switched off or everything is fine, so a printer that's turned off every night is working again a few minutes after it's turned back on.
- Each printer shows how it's connected, its address and whether it's answering, what's in the queue, and buttons for its **Queue** and **Printer settings**.
- Everything fixed is kept in Documents\Moore PC Mechanic\printer-history.txt.

## v0.7.0 - Nov 23, 2026 (System check: hardware + security diagnostic)
- **New System check tab and header button.** One click runs a full hardware and security check side by side, built for bringing an old PC back to life. It only reads; every fix is its own button.
- **Hardware:** every drive's health (Windows' verdict, SMART failure prediction, bad and unreadable sectors, power-on hours, temperature, SSD wear, and a tip when Windows runs from a spinning hard drive), drive errors Windows logged in the last 30 days, hardware errors (WHEA) and blue screens with plain-English stop codes, sudden power losses, memory (matched set? all of it usable?) and the last Windows Memory Diagnostic result, temperatures and fans at rest, power-supply rails (+12 V, +5 V, +3.3 V against the ATX ±5% limits) and the CMOS battery, whether the clock is right (a dead CMOS battery makes old PCs wake up with the wrong date), problem devices, the network link speed, and on Windows 10, whether the PC can take Windows 11 (processor, TPM 2.0, UEFI/Secure Boot, memory, drive size).
- **Security** (also added to the Security tab's sweep): whether this version of Windows still gets security updates, how long since the last Windows security update (and whether updates are switched off or paused), old SMB1 file sharing, the Guest account, remote-control apps and Remote Desktop, and programs that no longer get security fixes (Flash, Java 6/7, Silverlight, QuickTime, Office 2007-2021, old Adobe Reader) or need updating (WinRAR before 7.13, 7-Zip before 25.00).
- **Quick memory test:** borrows most of the free memory and checks it with 6 patterns, twice (1-3 minutes). **Full test at restart** starts Windows Memory Diagnostic for every byte.
- **Power & cooling test (3, 10 or 30 minutes):** runs the processor and graphics card flat out while watching temperatures, throttling, power-supply voltages and the CPU fan. If the PC shuts off or restarts during the test, the app says so the next time it opens.
- **New fixes:** set the clock from the internet, turn the Windows Update service back on, turn off SMB1 and the Guest account, open Windows Update / Installed apps / the Drivers tab, start Windows Memory Diagnostic, get Microsoft's PC Health Check.
- **AMD Radeon support.** The Drivers tab now shows AMD graphics (a Radeon card and/or Ryzen built-in graphics): the installed AMD Software: Adrenalin Edition version, the Windows driver version and date, and which AMD driver branch the card is on (current, older Polaris/Vega cards that get fewer updates, or legacy cards AMD no longer updates). **Open AMD Software** launches the Adrenalin app to check for updates; if it isn't installed, **AMD's driver installer** opens AMD's Auto-Detect and Install page. AMD has no public lookup like NVIDIA's, so AMD's own tools pick the right driver for the exact card.
- The System check also lists every graphics driver (AMD, NVIDIA, Intel) with its age, and flags Windows' basic display driver (no real graphics driver installed).
- **Copy / Save report** puts the check, the test results and the full hardware inventory in one text file (Documents\Moore PC Mechanic\Reports).
- Includes the v0.6.0 Security tab (it hadn't been released yet).

## v0.6.0 - Nov 22, 2026 (Security tab)
- **New Security tab with a one-click security sweep** (changes nothing): Memory integrity, the vulnerable driver blocklist, risky or very old kernel drivers that are running (the usual reason Memory integrity won't turn on), drivers Windows blocked lately, Microsoft Defender (real-time, tamper protection, definitions age, last full scan, unwanted-app blocking, network protection), Secure Boot, TPM, sign-in (LSA) protection, firewall, UAC, Smart App Control, and the HP AIO Windows Update block.
- **A fix button on each finding:** turn the blocklist back on, remove a risky driver service (restore point first), update Defender, start a full scan, turn on unwanted-app blocking and network protection, block Windows Update drivers on the HP AIO, or jump to the right Windows Security page.
- **Security pause** for old vendor tools Windows blocks (like HP's AMI BIOS recovery USB maker): makes a restore point, turns off Memory integrity and the vulnerable driver blocklist for 1, 2 or 4 hours, and puts both back exactly as they were when you click "Resume protections now". If you forget, a scheduled task resumes them when time runs out (it also checks at every sign-in). A red banner shows while paused. Refuses to start when Smart App Control is on, since then the pause can't help and turning SAC off is permanent.
- Pause/resume history is kept in Documents\Moore PC Mechanic\security-history.txt.

## v0.5.2 - Nov 22, 2026 (HP AIO BIOS lock)
- **Knows about the HP 24-dd0 All-in-One BIOS problem.** On that AIO (MonkD board, SSID 86F2/86F3) Windows Update pushed a BIOS for the wrong board and left it stuck on "The System BIOS update failed - Unable to open BIOS image file".
- On those PCs the app never suggests a BIOS update: the "BIOS is over 18 months old" tip is replaced by a warning at the top of Mechanic's notes with the safe options (keep the current BIOS, block Windows Update drivers, recovery stick with Windows + B, RAM/SSD upgrades instead).
- The Drivers tab hides BIOS and firmware updates from Windows Update there, and offers to turn on "Do not include drivers with Windows Updates".

## v0.5.1 - Nov 13, 2026 (Automatic tune-up)
- **Tune up automatically every week.** On the Tune-up tab, tick "Tune up automatically every…" and pick a day and time (24-hour clock, default Sunday 0300). Windows Task Scheduler then runs the safe fixes with no window: power plan, Game Mode, junk cleanup and SSD re-TRIM. If the PC was off or asleep at that time, it runs soon after it's back on.
- The automatic run never restarts the PC, empties the Recycle Bin, changes startup apps or touches GPU scheduling. Anything that needs you is listed for the next time you open the Tune-up tab.
- A restore point is made before each automatic run. Results are shown under the schedule ("Last automatic tune-up: …") and kept in Documents\Moore PC Mechanic\tuneup-history.txt.

## v0.5.0 - Nov 13, 2026 (Tune-up)
- **New "Tune up" button** (top of the window) and **Tune-up tab**. One scan shows what's slowing the PC down. **Tune & optimize** fixes the ticked items in one click.
  - **Power plan:** switches to High performance, so the processor stops dropping into slow power-saving states between bursts.
  - **Game Mode:** turned on, so background maintenance stays out of the way of full-screen apps.
  - **Hardware-accelerated GPU scheduling:** turned on for the RTX card (takes effect after a restart).
  - **Junk cleanup:** temp folders, crash dumps, old error reports and Windows Update's delivery cache. Your own files are never touched. Emptying the Recycle Bin is a separate item that's left unticked.
  - **SSD re-TRIM:** keeps the SSDs writing at full speed, and turns TRIM back on if it's off.
  - **Startup apps:** the same on/off switches as Task Manager's Startup tab. Untick what you don't need.
  - **Advice:** low free space on C:, SSD running hot (with what to do about it), and a restart that's overdue or that Windows is waiting for.
- **Restore point first**, and **Undo last tune-up** puts the power plan, Game Mode, GPU scheduling and startup apps back.
- **Deep repair (20-30 min):** runs Windows' own DISM and System File Checker to find and fix damaged system files, then explains the result in plain English.

## v0.4.4 - Nov 11, 2026 (Fahrenheit and Kelvin)
- **Temperatures in °C, °F and K.** A new picker at the top of the window chooses °C, °F, K, or all three (the default). Dashboard tiles show the main number big with the other units underneath. Live sensors and benchmark notes show all three, e.g. "65.0 °C · 149.0 °F · 338.2 K". Your choice is remembered.
- Warnings still use the same limits (for example a hot CPU at 90 °C = 194 °F), whatever unit is shown.

## v0.4.3 - Nov 11, 2026 (Updater fix)
- **Fixed: "Windows blocked the update in this folder" even in admin mode.** A second, older copy of the app was still running (the one that starts minimized with Windows for Audio Guard). It kept the previous version's file locked, so the updater couldn't clear it. The updater now works around a locked old file, and after updating it closes any older copies still running.

## v0.4.2 - Nov 11, 2026 (CPU temperature fix)
- **Fixed: the processor showed 0 °C.** That was a missing reading, not a real temperature. Missing temperatures now show as "—" everywhere (dashboard, Live sensors, benchmark heat check) instead of 0 °C.
- **New "Turn on CPU temperature" button** (top right, shown only when needed). Reading CPU temperatures requires PawnIO, a free signed driver used by hardware monitors. The button downloads the official installer, checks its digital signature, runs it and restarts the app.

## v0.4.1 - Nov 11, 2026 (Benchmarks on more than one PC)
- Each benchmark run now records which PC it ran on, with a new **PC** column in Saved runs. New runs are compared only with the last run from the same PC. Your Documents folder syncs through OneDrive, so runs from your home PC and this one can end up in the same list without getting mixed up.

## v0.4.0 - Nov 11, 2026 (Drivers & Benchmarks)
- **New Drivers tab.** One button checks for driver updates, then one more downloads and installs them.
  - **Windows Update drivers:** lists the driver updates Windows Update has for this PC. Tick the ones you want and click **Download & install**. A System Restore point is made first so it can be undone.
  - **NVIDIA graphics driver:** compares your driver with NVIDIA's newest for your exact card. One click downloads it, confirms it's genuinely signed by NVIDIA, makes a restore point and installs it silently, keeping your settings.
  - **Problem devices:** anything Windows reports a problem with (the yellow warnings in Device Manager) shows at the top in plain English.
  - **Installed drivers:** every driver with its maker, version, date and age. Search it, or hide Microsoft's built-in ones.
  - Installing needs admin. The app offers to restart as admin, and offers a restart afterwards when a driver needs one.
- **New Benchmarks tab** (replaces the "coming soon" page):
  - **Processor:** one core and all threads. The all-thread test also watches temperature and clock speed for overheating (throttling); run as admin to include it.
  - **Memory:** read speed, copy speed and latency.
  - **Drive:** big-file read and write and small random reads, on any drive you pick (uses a 2 GB test file that is deleted afterwards).
  - **Graphics card:** compute power (TFLOPS) and video memory speed.
  - Name each run (e.g. "Before RAM upgrade"). Runs are saved, and each new run is compared with the last one, with gains in green and losses in red. Pick any two saved runs to compare them.

## v0.3.1 - Nov 10, 2026 (Icon)
- **New icon mashup:** dial torque wrench in front of the gear, with the heartbeat line underneath.

## v0.3.0 - Nov 10, 2026 (Audio & calls)
- **New "Audio & calls" tab** for Zoom classes and VA video sessions with a wireless headset.
- **Audio Guard:** pick your headset once; if Windows or another program switches the speaker or mic, the app switches it back within a second and logs what took over.
- **Dropout tracker:** logs every time the headset's wireless link drops and reconnects, with how long it was gone (also saved to Logs\audio-events.csv).
- **Call-ready check:** one button tests headset connection, defaults, mute/volume, whether the mic hears you, and the camera. "Fix everything" repairs what it can.
- **Fixes for cutting out:** stop Windows lowering sound during calls, turn off USB power saving, keep USB ports awake (admin). Each can be undone.
- Turn unused audio devices on/off from the list; option to start with Windows (minimized) so the guard is always running.
- **New icon:** a dial torque wrench.

## v0.2.0 - Nov 10, 2026 (In-app updates)
- **Updates from inside the app:** new "Check for updates" button, plus a banner at startup when a new version is out. It shows what's new, then downloads, verifies and installs with one click and restarts the app.
- "Skip this version", "Later", and an on/off switch for the startup check.
- Your current version is only replaced after the download passes its safety check (SHA-256 fingerprint); if anything fails, the old version stays.
- The project now lives on GitHub (github.com/moorejohnedward/moorepcmechanic). Every new version is built there automatically, so upgrades no longer need Build-Exe.bat.
- Version number now shows under the app name.

## v0.1.0 - Nov 8, 2026 (Phase 1)
- New app: hardware inventory (CPU, board/BIOS, RAM per slot with part numbers, GPU + VRAM + driver, drives + health, volumes, USB controllers, network).
- Mechanic's notes: single-channel RAM, RAM below rated speed, old BIOS/GPU driver, low disk space, drive wear, long uptime, admin/CPU-temp hints.
- Live dashboard tiles: CPU, GPU, video memory, system memory, hottest drive (color warnings when hot).
- Live sensors tab: all sensors with min/max, filter box, reset, CSV logging.
- Processes tab: CPU / memory per program, grouped.
- Copy / save text report, "Restart as admin" button, custom icon.
