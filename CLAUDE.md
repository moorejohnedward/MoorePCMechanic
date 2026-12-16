# Working on Moore PC Mechanic

Moore PC Mechanic is John's Windows system-health, tune-up, driver and benchmark app (C#, WPF, .NET 8, one self-contained `MoorePCMechanic.exe`). It can run with admin rights and changes Windows settings, so a mistake here can hurt a PC. This repo is **public**: anything committed here can be read by anyone.

Security rules for every change (Claude reads these first; same rules as kht-checkin, 11/29/2026):
- Never put a key, token, password, phone number or personal email in code, tests, logs, commits or chat. A key that was ever pasted into a chat counts as leaked: revoke it and make a new one. Every push is scanned (`.github/workflows/secret-scan.yml`).
- Anything the app runs with admin rights (scheduled tasks, services, Run keys for elevated starts) must start `ProtectedCopy.Refresh()`'s copy in Program Files, never `UpdateService.CurrentExePath` or any file in a user folder.
- Start programs with `ProcessStartInfo` and `ArgumentList` (or fixed, quoted arguments). Never build a command line from text that came from outside the app (driver names, file names, web pages, registry values).
- Use `Services/Safe.cs`: `Safe.Run`/`RunArgs` for Windows tools (full path, never by name alone), `Safe.PowerShell` with `Safe.PsQuote` for any text in a script, `Safe.CreateTask` for scheduled tasks, `Safe.Open` for links, `Safe.DownloadInstallerAsync` for installers, `Safe.DeleteExactly` for deleting as admin. Never put a file that gets admin power in the temp folder.
- Files in Documents, the user's registry and environment variables can be changed by any program. Don't let them decide what happens with admin rights; if something like that is missing or odd, choose the safe side.
- Never turn `IncludeNativeLibrariesForSelfExtract` back on (see `Services/NativeParts.cs`).
- Give a scheduled task admin rights only if it can't work without them.
- The updater installs a release only when its `MoorePCMechanic.exe.sha256` is present and matches. Never make that check optional.
- Downloads (drivers, tools) come only from the vendor's own HTTPS site, are checked before they run, and every change the app makes to Windows is logged and has an undo or a restore point.
- New NuGet packages: check the package on nuget.org first (real project, known owner, recent release: AI tools invent package names), pin the version, and let Dependabot keep it current.
- `.claude/settings.json` blocks reading key files, force pushes, `--no-verify` and `sudo`. Don't work around a blocked action; ask John.

Working rules:
- Every version gets a `CHANGELOG.md` entry (newest first) and a `DEVLOG.md` entry (oldest first, new entries at the end). The Release workflow publishes when `<Version>` in `MoorePCMechanic.csproj` goes up.
- The project lives on SHOP-DESK at `C:\Moore\School\Moore PC Mechanic`.
