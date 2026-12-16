using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MoorePCMechanic.Services;

/// <summary>
/// Screensaver on/off from a phone or another PC: a tiny web page with two buttons.
///
/// Who can reach it: it listens only on this PC's Tailscale address, never on the shop Wi-Fi or the internet, and the
/// firewall rule only lets Tailscale addresses in. On top of that the link has a random key in it; without the key the
/// answer is always "not found". The page can do exactly two things: screensaver on, screensaver off. It can't unlock the PC.
///
/// How it stays up: a Windows task (no admin rights) starts "MoorePCMechanic.exe --screensaver-remote" at sign-in and
/// checks every 5 minutes that it's still there, which also brings it back after the app updates itself.
/// </summary>
public static partial class ScreensaverService
{
    public const string RemoteTaskName = @"Moore PC Mechanic\Screensaver remote";
    public const string FirewallRule = "Moore PC Mechanic screensaver remote";
    private const string MutexName = @"Local\MoorePCMechanic.ScreensaverRemote";

    private static string KeyFile => Path.Combine(LocalFolder, "screensaver-remote-key.txt");

    // =====================================================================
    //  The link
    // =====================================================================

    /// <summary>The secret part of the link, made the first time it's needed.</summary>
    public static string RemoteKey()
    {
        try
        {
            var k = File.Exists(KeyFile) ? ReadWhole(KeyFile).Trim() : "";
            if (k.Length >= 20 && k.All(char.IsAsciiLetterOrDigit)) return k;
        }
        catch (IOException) { }
        return NewRemoteKey();
    }

    /// <summary>Makes a new key, so every link and QR code handed out before stops working at once.</summary>
    public static string NewRemoteKey()
    {
        var k = RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 24);
        WriteWhole(KeyFile, k);
        return k;
    }

    /// <summary>100.64.0.0 to 100.127.255.255, the range Tailscale gives its devices.</summary>
    public static bool IsTailscaleRange(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (a.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = a.GetAddressBytes();
        return b[0] == 100 && b[1] is >= 64 and <= 127;
    }

    /// <summary>This PC's Tailscale address, or null when Tailscale is off or not installed.</summary>
    public static IPAddress? TailscaleAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            (n.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) || n.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(u => u.Address)
                .FirstOrDefault(IsTailscaleRange);
        }
        catch { return null; }
    }

    public static string? RemoteLink(ScreensaverConfig c) =>
        TailscaleAddress() is { } a ? $"http://{a}:{c.RemotePort}/{RemoteKey()}/" : null;

    // =====================================================================
    //  Switching the phone page on and off
    // =====================================================================

    public static bool IsRemoteRunning()
    {
        if (!Mutex.TryOpenExisting(MutexName, out var m)) return false;
        m.Dispose();
        return true;
    }

    /// <summary>Turns the phone page on or off. Needs admin once, for the firewall rule. Returns a sentence for the status line.</summary>
    public static string SetRemote(bool on)
    {
        var c = LoadConfig();
        TuneUpService.Run("netsh.exe", $"advfirewall firewall delete rule name=\"{FirewallRule}\"", 30); // never leave two
        if (!on)
        {
            c.RemoteOn = false;
            SaveConfig(c); // the running page sees this within a couple of seconds and closes
            if (TaskExists(RemoteTaskName)) DeleteTask(RemoteTaskName);
            WriteHistory("Phone page turned off");
            return "The phone page is off, and its firewall rule and Windows task are gone.";
        }

        var (code, output) = TuneUpService.Run("netsh.exe",
            $"advfirewall firewall add rule name=\"{FirewallRule}\" dir=in action=allow protocol=TCP localport={c.RemotePort} remoteip=100.64.0.0/10 program=\"{UpdateService.CurrentExePath}\" profile=any", 30);
        if (code != 0) throw new InvalidOperationException("Windows Firewall said no: " + output.Trim());

        CreateTask(RemoteTaskName, "--screensaver-remote",
            "Keeps Moore PC Mechanic's screensaver on/off page running for your phone (Tailscale only).",
            LogonTrigger("PT30S") + $@"
    <TimeTrigger>
      <StartBoundary>{DateTime.Today:yyyy-MM-ddTHH:mm:ss}</StartBoundary>
      <Enabled>true</Enabled>
      <Repetition><Interval>PT5M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>
    </TimeTrigger>", "PT0S");
        c.RemoteOn = true;
        SaveConfig(c);
        RemoteKey();
        StartRemote();
        WriteHistory("Phone page turned on");
        return TailscaleAddress() == null
            ? "The phone page is on, but Tailscale isn't connected on this PC. It starts working as soon as Tailscale is."
            : "The phone page is on. Click Show phone link and scan the code with your phone.";
    }

    /// <summary>Starts the helper now, always without admin rights: if the app has them, through the helper's task.</summary>
    public static void StartRemote()
    {
        if (IsRemoteRunning()) return;
        if (AppEnv.IsAdmin()) TuneUpService.Run("schtasks.exe", $"/Run /TN \"{RemoteTaskName}\"", 30);
        else try { Process.Start(new ProcessStartInfo(UpdateService.CurrentExePath, "--screensaver-remote") { UseShellExecute = false })?.Dispose(); } catch { } // the task tries again within 5 minutes
    }

    // =====================================================================
    //  The helper process
    // =====================================================================

    /// <summary>
    /// "--screensaver-remote": serves the page until it's switched off in the tab. Waits for Tailscale, and moves along
    /// if the Tailscale address changes. Only one runs at a time.
    /// </summary>
    public static async Task RunRemoteAsync()
    {
        using var mutex = new Mutex(false, MutexName, out var first);
        if (!first) return;
        string? lastProblem = null;
        while (LoadConfig() is { RemoteOn: true } c)
        {
            if (TailscaleAddress() is not { } address) { await Task.Delay(5000).ConfigureAwait(false); continue; }
            using var stop = new CancellationTokenSource();
            var serving = ServeAsync(address, c.RemotePort, stop.Token);
            int tick = 0;
            while (!serving.IsCompleted)
            {
                await Task.WhenAny(serving, Task.Delay(2000)).ConfigureAwait(false);
                var now = LoadConfig();
                if (!now.RemoteOn || now.RemotePort != c.RemotePort) break;
                FinishPending();
                if (++tick % 5 == 0 && !address.Equals(TailscaleAddress())) break;
            }
            stop.Cancel();
            try { await serving.ConfigureAwait(false); lastProblem = null; }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (ex.Message != lastProblem) WriteHistory("Phone page couldn't start, trying again: " + ex.Message);
                lastProblem = ex.Message;
                await Task.Delay(10000).ConfigureAwait(false);
            }
        }
        GC.KeepAlive(mutex);
    }

    /// <summary>Answers requests on one address until cancelled. Public so the smoke test can run it on 127.0.0.1.</summary>
    public static async Task ServeAsync(IPAddress address, int port, CancellationToken ct)
    {
        var listener = new TcpListener(address, port);
        listener.Start();
        using var slots = new SemaphoreSlim(8); // a phone needs one or two
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                var from = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                bool allowed = from != null && (IsTailscaleRange(from) || (IPAddress.IsLoopback(address) && IPAddress.IsLoopback(from)));
                if (!allowed || !slots.Wait(0)) { client.Dispose(); continue; }
                _ = Task.Run(async () =>
                {
                    try { using (client) await AnswerAsync(client, from!).ConfigureAwait(false); }
                    catch { } // phone went away or sent nonsense
                    finally { try { slots.Release(); } catch (ObjectDisposedException) { } }
                }, CancellationToken.None);
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task AnswerAsync(TcpClient client, IPAddress from)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var stream = client.GetStream();

        // Only the request line matters. Read the headers (8 KB at most) and ignore the rest.
        var buffer = new byte[8192];
        int used = 0;
        while (used < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(used), timeout.Token).ConfigureAwait(false);
            if (n == 0) break;
            used += n;
            if (buffer.AsSpan(0, used).IndexOf("\r\n\r\n"u8) >= 0) break;
        }
        var line = Encoding.ASCII.GetString(buffer, 0, used).Split("\r\n")[0].Split(' ');
        if (line.Length != 3) { await SendAsync(stream, "400 Bad Request", "Bad request", timeout.Token).ConfigureAwait(false); return; }

        var (method, path) = (line[0], line[1].Split('?')[0]);
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var key = RemoteKey();
        bool keyOk = parts.Length is 1 or 2 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(parts[0]), Encoding.UTF8.GetBytes(key));
        var action = parts.Length == 2 ? parts[1] : "";
        if (!keyOk || action is not ("" or "on" or "off"))
        {
            await Task.Delay(500, timeout.Token).ConfigureAwait(false); // makes guessing slow
            await SendAsync(stream, "404 Not Found", "Not found", timeout.Token).ConfigureAwait(false);
            return;
        }

        if (action != "" && method == "POST")
        {
            string? problem = null;
            try { if (action == "on") TurnOn($"Phone ({from})"); else TurnOff($"Phone ({from})"); }
            catch (Exception ex) { problem = ex.Message; WriteHistory($"Phone ({from}): turning {action} didn't work: {ex.Message}"); }
            if (problem != null) await SendAsync(stream, "500 Internal Server Error", Page(key, problem), timeout.Token, html: true).ConfigureAwait(false);
            else await SendAsync(stream, "303 See Other", "", timeout.Token, extra: $"Location: /{key}/\r\n").ConfigureAwait(false); // so a refresh doesn't press the button again
            return;
        }
        if (method != "GET") { await SendAsync(stream, "405 Method Not Allowed", "Not allowed", timeout.Token).ConfigureAwait(false); return; }
        if (action != "" || !path.EndsWith('/')) { await SendAsync(stream, "303 See Other", "", timeout.Token, extra: $"Location: /{key}/\r\n").ConfigureAwait(false); return; }
        await SendAsync(stream, "200 OK", Page(key, null), timeout.Token, html: true).ConfigureAwait(false);
    }

    private static async Task SendAsync(NetworkStream stream, string status, string body, CancellationToken ct, bool html = false, string extra = "")
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = $"HTTP/1.1 {status}\r\nContent-Type: text/{(html ? "html" : "plain")}; charset=utf-8\r\nContent-Length: {bytes.Length}\r\n{extra}" +
                   "Connection: close\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\n" +
                   "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; base-uri 'none'\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
        stream.Socket.Shutdown(SocketShutdown.Send);
    }

    /// <summary>The phone page: what it's doing now, and two big buttons. Plain HTML, no scripts.</summary>
    private static string Page(string key, string? problem)
    {
        static string H(string s) => WebUtility.HtmlEncode(s);
        var s = Status();
        var c = LoadConfig();
        var (big, color) = s.Running ? ("Showing now", "#40E0A0") : s.Enabled ? ("On, waiting", "#FF8A00") : ("Off", "#8E9BAD");
        var detail = s.Running ? $"{SaverName(s.Saver)} is on the screen."
                   : s.Enabled ? $"Starts after {Minutes(s.IdleMinutes)} without mouse or keyboard."
                   : "It won't start on its own.";
        if (s.Locked) detail += " The PC is locked.";
        var schedule = c.Enabled
            ? $"Schedule: on at {LightingService.Hhmm(c.OnMinute)}, off at {LightingService.Hhmm(c.OffMinute)}. A button here wins until the next of those times."
            : "No schedule is running.";
        return $$"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="refresh" content="15;url=/{{key}}/">
            <meta name="theme-color" content="#0F1318">
            <title>Screensaver - {{H(Environment.MachineName)}}</title>
            <style>
            *{box-sizing:border-box}
            body{margin:0;min-height:100vh;background:#0F1318;color:#E8EDF3;font:17px/1.5 system-ui,sans-serif;padding:28px 20px}
            main{max-width:420px;margin:0 auto}
            h1{font-size:17px;font-weight:600;margin:0 0 24px;color:#8E9BAD}
            .now{font-size:34px;font-weight:700;margin:0;line-height:1.2}
            p{margin:8px 0 0;color:#B4BFCD}
            form{margin:14px 0 0}
            button{width:100%;min-height:68px;border-radius:12px;font:600 20px system-ui,sans-serif;cursor:pointer;border:1px solid #2A3442;background:#1D2530;color:#E8EDF3}
            button.on{background:#FF8A00;border-color:#FF8A00;color:#111}
            button:focus-visible{outline:3px solid #4DB2FF;outline-offset:3px}
            .first{margin-top:30px}
            .err{border:1px solid #FF5A5A;border-radius:10px;padding:10px 14px;color:#FFB0B0;margin:0 0 20px}
            small{display:block;margin-top:26px;font-size:14px;color:#8E9BAD}
            </style></head><body><main>
            <h1>Screensaver on {{H(Environment.MachineName)}}</h1>
            {{(problem == null ? "" : $"<p class=\"err\">That didn't work: {H(problem)}</p>")}}
            <p class="now" style="color:{{color}}">{{big}}</p>
            <p>{{H(detail)}}</p>
            <form class="first" method="post" action="/{{key}}/on"><button class="on">Turn on now</button></form>
            <form method="post" action="/{{key}}/off"><button>Turn off</button></form>
            <small>{{H(schedule)}}</small>
            </main></body></html>
            """;
    }
}
