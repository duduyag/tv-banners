using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace TVBannersManager
{
    /// <summary>The private banner list of this place. Everything stays in a folder on this computer.</summary>
    class LocalStore
    {
        readonly string dir;
        string ListFile => Path.Combine(dir, "list.json");

        public LocalStore(string placeId) { dir = Path.Combine(AppConfig.DataDir, "places", placeId); }

        public List<Banner> Load(out Dictionary<string, object> settings)
        {
            settings = new Dictionary<string, object>();
            var result = new List<Banner>();
            if (!File.Exists(ListFile)) return result;
            var d = Json.Parse(File.ReadAllText(ListFile, Encoding.UTF8));
            settings = Json.Obj(d, "settings") ?? settings;
            foreach (var o in Json.Arr(d, "items"))
            {
                var e = o as Dictionary<string, object>;
                if (e == null) continue;
                string path = Path.Combine(dir, Path.GetFileName(Json.Str(e, "file")));
                if (!File.Exists(path)) continue;
                var b = new Banner
                {
                    BaseName = Json.Str(e, "name", "banner"), Ext = Path.GetExtension(path), LocalPath = path, Stored = true,
                    Title = Json.Str(e, "title"), Text = Json.Str(e, "text"), Duration = Json.Int(e, "durationSeconds", 0),
                    From = Json.Str(e, "from"), Until = Json.Str(e, "until"), Disabled = Json.Str(e, "off") == "1"
                };
                if (!b.IsVideo) { try { b.ImageBytes = File.ReadAllBytes(path); } catch { } }
                result.Add(b);
            }
            return result;
        }

        /// <summary>Copies new files in, writes the list, then deletes files that are no longer in it.</summary>
        public void Save(IList<Banner> banners, Dictionary<string, object> settings)
        {
            Directory.CreateDirectory(dir);
            var items = new List<object>();
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "list.json" };
            foreach (var b in banners)
            {
                if (!b.Stored)
                {
                    string target = Path.Combine(dir, Hash(b.LocalPath) + b.Ext.ToLowerInvariant());
                    if (!File.Exists(target))
                    {
                        File.Copy(b.LocalPath, target + ".part", true);
                        File.Move(target + ".part", target);
                    }
                    b.LocalPath = target;
                    b.Stored = true;
                }
                string file = Path.GetFileName(b.LocalPath);
                keep.Add(file);
                items.Add(new Dictionary<string, object> {
                    { "file", file }, { "name", b.BaseName }, { "title", b.Title }, { "text", b.Text }, { "durationSeconds", b.Duration },
                    { "from", b.From }, { "until", b.Until }, { "off", b.Disabled ? "1" : "" } });
            }
            string tmp = ListFile + ".tmp";
            File.WriteAllText(tmp, Json.Write(new Dictionary<string, object> { { "settings", settings }, { "items", items } }), new UTF8Encoding(false));
            if (File.Exists(ListFile)) File.Replace(tmp, ListFile, null); else File.Move(tmp, ListFile);
            foreach (var f in Directory.GetFiles(dir))
                if (!keep.Contains(Path.GetFileName(f))) { try { File.Delete(f); } catch { } }
        }

        static string Hash(string path)
        {
            using (var sha = SHA1.Create())
            using (var s = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant().Substring(0, 20);
        }
    }

    /// <summary>
    /// Hands the private list to the TV and to the preview page. It listens only inside this computer
    /// (127.0.0.1); the TV reaches it through the adb connection, so nothing goes over the internet.
    /// </summary>
    class LocalFeed
    {
        public const int TvPort = 38127;
        readonly string placeId;
        readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        volatile string playlist = "{\"items\":[]}";
        volatile Dictionary<string, string> files = new Dictionary<string, string>();
        TaskCompletionSource<int> tvDone = new TaskCompletionSource<int>();
        int sending;
        long lastActivity = DateTime.UtcNow.Ticks;

        public int Port { get; }
        public string TvUrl => "http://127.0.0.1:" + TvPort + "/" + placeId + "/playlist.json";
        public string PreviewUrl => "http://127.0.0.1:" + Port + "/" + placeId + "/";
        public bool Sending => System.Threading.Volatile.Read(ref sending) > 0;
        public DateTime LastActivity => new DateTime(System.Threading.Interlocked.Read(ref lastActivity));

        public LocalFeed(string placeId)
        {
            this.placeId = placeId;
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task.Run(Accept);
        }

        /// <summary>Completes with the number of files that failed, when the TV reports it has loaded the list.</summary>
        public Task<int> WaitForTv()
        {
            tvDone = new TaskCompletionSource<int>();
            return tvDone.Task;
        }

        public void SetList(IEnumerable<Banner> banners, Dictionary<string, object> settings)
        {
            var map = new Dictionary<string, string>();
            var items = new List<object>();
            foreach (var b in banners.Where(x => !x.Disabled && x.Stored))
            {
                string name = Path.GetFileName(b.LocalPath);
                map[name] = b.LocalPath;
                items.Add(new Dictionary<string, object> {
                    { "type", b.IsVideo ? "video" : "image" }, { "file", name }, { "title", b.Title }, { "text", b.Text },
                    { "durationSeconds", b.Duration }, { "from", b.From }, { "until", b.Until } });
            }
            files = map;
            playlist = Json.Write(new Dictionary<string, object> {
                { "generated", DateTime.UtcNow.ToString("o") }, { "settings", settings }, { "items", items } });
        }

        async Task Accept()
        {
            while (true)
            {
                TcpClient c;
                try { c = await listener.AcceptTcpClientAsync(); } catch { return; }
                var _ = Task.Run(() => Handle(c));
            }
        }

        async Task Handle(TcpClient c)
        {
            System.Threading.Interlocked.Increment(ref sending);
            try
            {
                using (c)
                using (var s = c.GetStream())
                {
                    c.ReceiveTimeout = 15000;
                    c.SendTimeout = 60000;
                    var req = new StringBuilder();
                    var one = new byte[1];
                    while (req.Length < 16384 && !req.ToString().EndsWith("\r\n\r\n"))
                    {
                        if (s.Read(one, 0, 1) <= 0) return;
                        req.Append((char)one[0]);
                    }
                    var m = Regex.Match(req.ToString(), @"^GET /([^/ ?]+)/([^ ?]*)(?:\?(\S*))? ");
                    string name = m.Success && m.Groups[1].Value == placeId ? Uri.UnescapeDataString(m.Groups[2].Value) : null;
                    string path;
                    if (name == "playlist.json") Reply(s, 200, "application/json; charset=utf-8", new MemoryStream(Encoding.UTF8.GetBytes(playlist)));
                    else if (name == "") Reply(s, 200, "text/html; charset=utf-8", typeof(LocalFeed).Assembly.GetManifestResourceStream("preview.html"));
                    else if (name == "done")
                    {
                        Reply(s, 200, "text/plain", new MemoryStream());
                        var f = Regex.Match(m.Groups[3].Value, @"failed=(\d+)");
                        tvDone.TrySetResult(f.Success ? int.Parse(f.Groups[1].Value) : 0);
                    }
                    else if (name != null && files.TryGetValue(name, out path)) Reply(s, 200, "application/octet-stream", File.OpenRead(path));
                    else Reply(s, 404, "text/plain", new MemoryStream());
                }
            }
            catch { }
            finally { System.Threading.Interlocked.Decrement(ref sending); }
            await Task.CompletedTask;
        }

        void Reply(Stream s, int code, string type, Stream body)
        {
            using (body)
            {
                var h = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + (code == 200 ? " OK" : " Not Found") + "\r\nContent-Type: " + type +
                    "\r\nContent-Length: " + body.Length + "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                s.Write(h, 0, h.Length);
                var buf = new byte[81920];
                int n;
                while ((n = body.Read(buf, 0, buf.Length)) > 0)
                {
                    s.Write(buf, 0, n);
                    System.Threading.Interlocked.Exchange(ref lastActivity, DateTime.UtcNow.Ticks);
                }
                s.Flush();
            }
        }
    }
}
