using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TVBannersManager
{
    /// <summary>Talks to the Xiaomi TV box over the network with Google's adb tool.</summary>
    class Adb
    {
        public const string Package = "com.drdudu.tvbanners";
        const string ToolsUrl = "https://dl.google.com/android/repository/platform-tools-latest-windows.zip";

        readonly IProgress<string> log;
        public Adb(IProgress<string> log) { this.log = log; }

        static string ToolsDir => Path.Combine(AppConfig.DataDir, "platform-tools");
        public static string AdbExe => Path.Combine(ToolsDir, "adb.exe");

        public async Task EnsureTools()
        {
            if (File.Exists(AdbExe)) return;
            log.Report("Downloading Google's Android platform-tools (one time, ~7 MB)…");
            string zip = Path.Combine(AppConfig.DataDir, "platform-tools.zip");
            await Net.DownloadFile(ToolsUrl, zip, log);
            await Task.Run(() =>
            {
                if (Directory.Exists(ToolsDir)) Directory.Delete(ToolsDir, true);
                ZipFile.ExtractToDirectory(zip, AppConfig.DataDir); // zip contains platform-tools\...
                File.Delete(zip);
            });
            if (!File.Exists(AdbExe)) throw new Exception("adb.exe not found after download.");
            log.Report("Platform-tools ready.");
        }

        public class Result { public int Code; public string Out; }

        public Task<Result> Run(string args, int timeoutSec = 60)
        {
            return Task.Run(() =>
            {
                var psi = new ProcessStartInfo(AdbExe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    WorkingDirectory = ToolsDir
                };
                using (var p = new Process { StartInfo = psi })
                {
                    var sb = new StringBuilder();
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutSec * 1000))
                    {
                        try { p.Kill(); } catch { }
                        return new Result { Code = -1, Out = sb + "(timed out)" };
                    }
                    p.WaitForExit();
                    return new Result { Code = p.ExitCode, Out = sb.ToString().Trim() };
                }
            });
        }

        static string Target(string ip) => ip.Contains(":") ? ip : ip + ":5555";

        /// <summary>Connects and waits until the TV has approved this computer.</summary>
        public async Task<bool> Connect(string ip, Action askToApprove)
        {
            await EnsureTools();
            string t = Target(ip);
            log.Report("Connecting to the TV box at " + t + "…");
            bool asked = false;
            var until = DateTime.Now.AddSeconds(120);
            while (DateTime.Now < until)
            {
                var c = await Run("connect " + t, 20);
                var st = await Run("-s " + t + " get-state", 10);
                string state = (st.Out ?? "").Trim();
                if (st.Code == 0 && state.EndsWith("device")) { log.Report("Connected ✔"); return true; }
                string all = (c.Out + " " + st.Out).ToLowerInvariant();
                if (all.Contains("unauthorized") || all.Contains("failed to authenticate") || all.Contains("authenticating"))
                {
                    if (!asked)
                    {
                        asked = true;
                        log.Report("👉 Look at the TV: a window \"Allow USB debugging?\" is shown.");
                        log.Report("   Tick \"Always allow from this computer\" and press OK (Allow).");
                        askToApprove?.Invoke();
                    }
                }
                else if (all.Contains("cannot connect") || all.Contains("failed to connect") || all.Contains("connection refused") || all.Contains("no route"))
                {
                    log.Report("Cannot reach the TV box. Check: box is on, same network, and Settings → System → Developer options → USB debugging is ON.");
                    return false;
                }
                await Task.Delay(3000);
            }
            log.Report("The TV did not approve the connection in time. Try again and press Allow on the TV.");
            return false;
        }

        /// <summary>Version of the TV app on the box, 0.0 when it is not installed.</summary>
        public async Task<Version> AppVersion(string ip)
        {
            var r = await Run("-s " + Target(ip) + " shell dumpsys package " + Package, 30);
            var m = System.Text.RegularExpressions.Regex.Match(r.Out ?? "", @"versionName=(\d+(\.\d+)+)");
            return m.Success ? new Version(m.Groups[1].Value) : new Version(0, 0);
        }

        /// <summary>Tells the TV which list it belongs to and makes it load that list now.</summary>
        public async Task SetFeed(string ip, string feedUrl)
        {
            var r = await Run("-s " + Target(ip) + " shell am start -n " + Package + "/.MainActivity --es feed " + feedUrl + " --ez reload true", 30);
            if (r.Code != 0) throw new Exception("The TV did not accept the command: " + r.Out);
        }

        /// <summary>Sends this place's private list straight from this computer to the TV, through the adb connection.</summary>
        public async Task SendLocal(string ip, LocalFeed feed)
        {
            string dev = "-s " + Target(ip) + " ";
            string tunnel = "tcp:" + LocalFeed.TvPort;
            var r = await Run(dev + "reverse " + tunnel + " tcp:" + feed.Port, 20);
            if (r.Code != 0) throw new Exception("Could not open the connection to the TV: " + r.Out);
            try
            {
                var done = feed.WaitForTv();
                await SetFeed(ip, feed.TvUrl);
                DateTime last;
                do
                {
                    last = feed.LastActivity;
                    // Give up only when the TV has been silent for a while; a big video may take minutes.
                    if (await Task.WhenAny(done, Task.Delay(90000)) == done) break;
                } while (feed.LastActivity > last || feed.Sending);
                if (!done.IsCompleted) throw new Exception("The TV did not answer. Check that it is on, then try again.");
                if (done.Result > 0) throw new Exception(done.Result + " file(s) did not reach the TV. Try again.");
            }
            finally { await Run(dev + "reverse --remove " + tunnel, 15); }
        }

        /// <param name="feedUrl">List this TV should show, or null to leave that to the caller.</param>
        public async Task<bool> InstallApp(string ip, string apkUrl, string feedUrl)
        {
            string t = Target(ip);
            string apk = Path.Combine(AppConfig.DataDir, "tv-banners.apk");
            log.Report("Downloading the latest TV app…");
            await Net.DownloadFile(apkUrl, apk, log);
            log.Report("Installing on the TV (about 20 seconds)…");
            var r = await Run("-s " + t + " install -r \"" + apk + "\"", 180);
            if (!r.Out.Contains("Success"))
            {
                log.Report("Install output: " + r.Out);
                if (r.Out.Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE"))
                {
                    log.Report("An older copy with a different signature is installed – removing it and retrying…");
                    await Run("-s " + t + " uninstall " + Package, 60);
                    r = await Run("-s " + t + " install \"" + apk + "\"", 180);
                    if (!r.Out.Contains("Success")) { log.Report(r.Out); return false; }
                }
                else return false;
            }
            log.Report("App installed ✔");
            log.Report("Allowing it to show over other apps…");
            await Run("-s " + t + " shell appops set " + Package + " SYSTEM_ALERT_WINDOW allow", 30);
            var chk = await Run("-s " + t + " shell appops get " + Package + " SYSTEM_ALERT_WINDOW", 30);
            log.Report(chk.Out.ToLowerInvariant().Contains("allow") ? "Permission granted ✔" : "Permission state: " + chk.Out);
            if (feedUrl != null)
            {
                log.Report("Starting the app on the TV…");
                await SetFeed(ip, feedUrl);
            }
            return true;
        }

        public async Task<bool> IsInstalled(string ip)
        {
            var r = await Run("-s " + Target(ip) + " shell pm list packages " + Package, 20);
            return r.Out.Contains(Package);
        }

        public Task Command(string ip, string extra) =>
            Run("-s " + Target(ip) + " shell am start -n " + Package + "/.MainActivity --ez " + extra + " true", 30);

        public async Task<string> Model(string ip)
        {
            var r = await Run("-s " + Target(ip) + " shell getprop ro.product.model", 15);
            return r.Code == 0 ? r.Out.Trim() : "";
        }

        /// <summary>Finds devices on the local network with network-adb (port 5555) open.</summary>
        public static async Task<List<string>> ScanNetwork(IProgress<string> log)
        {
            var mine = new List<IPAddress>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var props = ni.GetIPProperties();
                if (props.GatewayAddresses.Count == 0) continue;
                foreach (var ua in props.UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        mine.Add(ua.Address);
            }
            var found = new List<string>();
            foreach (var my in mine.Distinct())
            {
                var b = my.GetAddressBytes();
                log.Report("Searching " + b[0] + "." + b[1] + "." + b[2] + ".* for the TV box…");
                var tasks = new List<Task<string>>();
                for (int i = 1; i < 255; i++)
                {
                    if (i == b[3]) continue;
                    string ip = b[0] + "." + b[1] + "." + b[2] + "." + i;
                    tasks.Add(Probe(ip, 5555, 700));
                }
                foreach (var r in await Task.WhenAll(tasks)) if (r != null) found.Add(r);
            }
            return found;
        }

        static async Task<string> Probe(string ip, int port, int ms)
        {
            using (var c = new TcpClient())
            {
                try
                {
                    var t = c.ConnectAsync(ip, port);
                    var _ = t.ContinueWith(x => { var ignored = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    if (await Task.WhenAny(t, Task.Delay(ms)) == t && !t.IsFaulted && c.Connected) return ip;
                }
                catch { }
            }
            return null;
        }
    }
}
