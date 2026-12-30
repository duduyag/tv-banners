using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TVBannersManager
{
    // ------------------------------------------------------------------ JSON helpers
    static class Json
    {
        static JavaScriptSerializer Ser()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
        }

        public static Dictionary<string, object> Parse(string s)
        {
            return Ser().Deserialize<Dictionary<string, object>>(s);
        }

        public static string Write(object o)
        {
            return Ser().Serialize(o);
        }

        public static string Str(Dictionary<string, object> d, string key, string def = "")
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null) return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
            return def;
        }

        public static int Int(Dictionary<string, object> d, string key, int def)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture); } catch { }
            }
            return def;
        }

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v)) return v as Dictionary<string, object>;
            return null;
        }

        public static List<object> Arr(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v is IEnumerable && !(v is string))
                return ((IEnumerable)v).Cast<object>().ToList();
            return new List<object>();
        }

        /// <summary>Pretty JSON for a flat settings object (values serialized normally).</summary>
        public static string Pretty(Dictionary<string, object> d)
        {
            var sb = new StringBuilder("{\n");
            int i = 0;
            foreach (var kv in d)
            {
                sb.Append("  ").Append(Write(kv.Key)).Append(": ").Append(Write(kv.Value));
                sb.Append(++i < d.Count ? ",\n" : "\n");
            }
            return sb.Append("}\n").ToString();
        }
    }

    // ------------------------------------------------------------------ settings stored on this PC
    class AppConfig
    {
        /// <summary>Where the program and the TV app are downloaded from (not the banner list).</summary>
        public const string ProgramRepo = "duduyag/tv-banners";
        public const string Local = "local", Cloud = "cloud";

        /// <summary>local = this computer has its own private list. cloud = the list in the GitHub repository.</summary>
        public string Mode = Local;
        /// <summary>Settings from a version without private lists: ask once which list this computer uses.</summary>
        public bool NeedsChoice;
        public string PlaceId = "";
        public string Repo = "duduyag/tv-banners";
        public string TvIp = "";
        public string TokenProtected = "";

        static string Dir => Environment.GetEnvironmentVariable("TVB_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TVBanners");
        static string FilePath => Path.Combine(Dir, "config.json");
        public static string DataDir { get { Directory.CreateDirectory(Dir); return Dir; } }

        public static AppConfig Load()
        {
            var c = new AppConfig();
            try
            {
                if (File.Exists(FilePath))
                {
                    var d = Json.Parse(File.ReadAllText(FilePath, Encoding.UTF8));
                    c.Repo = Json.Str(d, "repo", c.Repo);
                    c.TvIp = Json.Str(d, "tvIp", "");
                    c.TokenProtected = Json.Str(d, "token", "");
                    c.PlaceId = Json.Str(d, "place", "");
                    string mode = Json.Str(d, "mode", "");
                    c.NeedsChoice = mode == "";
                    c.Mode = mode == Cloud ? Cloud : Local;
                }
            }
            catch { }
            if (c.PlaceId == "") c.PlaceId = Guid.NewGuid().ToString("N");
            return c;
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            var d = new Dictionary<string, object> { { "repo", Repo }, { "tvIp", TvIp }, { "token", TokenProtected }, { "place", PlaceId } };
            if (!NeedsChoice) d["mode"] = Mode;
            File.WriteAllText(FilePath, Json.Pretty(d), new UTF8Encoding(false));
        }

        public string Token
        {
            get
            {
                if (string.IsNullOrEmpty(TokenProtected)) return "";
                try
                {
                    var b = ProtectedData.Unprotect(Convert.FromBase64String(TokenProtected), null, DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(b);
                }
                catch { return ""; }
            }
            set
            {
                TokenProtected = string.IsNullOrEmpty(value) ? "" :
                    Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
            }
        }

        public string Owner => Repo.Split('/')[0];
        public string RepoName => Repo.Split('/').Length > 1 ? Repo.Split('/')[1] : Repo;
        public string PagesUrl => "https://" + Owner.ToLowerInvariant() + ".github.io/" + RepoName + "/";
        public bool IsLocal => Mode == Local;
        public string ApkUrl => "https://github.com/" + ProgramRepo + "/releases/latest/download/tv-banners.apk";
    }

    // ------------------------------------------------------------------ HTTP
    static class Net
    {
        static HttpClient _client;

        public static HttpClient Client
        {
            get
            {
                if (_client == null)
                {
                    ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                    _client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
                    _client.DefaultRequestHeaders.UserAgent.ParseAdd("TVBannersManager/1.0");
                }
                return _client;
            }
        }

        public static async Task DownloadFile(string url, string target, IProgress<string> log = null)
        {
            using (var resp = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                if (!resp.IsSuccessStatusCode) throw new Exception("Download failed (" + (int)resp.StatusCode + "): " + url);
                long total = resp.Content.Headers.ContentLength ?? -1;
                string tmp = target + ".part";
                using (var src = await resp.Content.ReadAsStreamAsync())
                using (var dst = File.Create(tmp))
                {
                    var buf = new byte[81920];
                    long done = 0; int n; int lastPct = -1;
                    while ((n = await src.ReadAsync(buf, 0, buf.Length)) > 0)
                    {
                        await dst.WriteAsync(buf, 0, n);
                        done += n;
                        if (total > 0 && log != null)
                        {
                            int pct = (int)(done * 100 / total);
                            if (pct / 20 != lastPct / 20) { log.Report("  … " + pct + "%"); lastPct = pct; }
                        }
                    }
                }
                if (File.Exists(target)) File.Delete(target);
                File.Move(tmp, target);
            }
        }
    }

    // ------------------------------------------------------------------ GitHub
    class GitHubException : Exception
    {
        public int Status;
        public GitHubException(int status, string msg) : base(msg) { Status = status; }
    }

    class GitHub
    {
        // OAuth App "TV Banners Manager" (device flow). Client IDs are public, not secrets.
        public const string ClientId = "Ov23liDthKpgdSVjIkC0";

        readonly string token;
        readonly string repo;

        public GitHub(string repo, string token) { this.repo = repo; this.token = token; }

        HttpRequestMessage Req(HttpMethod m, string path, string body = null, string accept = "application/vnd.github+json")
        {
            var r = new HttpRequestMessage(m, path.StartsWith("http") ? path : "https://api.github.com" + path);
            r.Headers.Accept.ParseAdd(accept);
            r.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            if (!string.IsNullOrEmpty(token)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body != null) r.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return r;
        }

        async Task<Dictionary<string, object>> Call(HttpMethod m, string path, object body = null)
        {
            string json = body == null ? null : (body as string ?? Json.Write(body));
            using (var resp = await Net.Client.SendAsync(Req(m, path, json)))
            {
                string text = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                {
                    string msg = text;
                    try { msg = Json.Str(Json.Parse(text), "message", text); } catch { }
                    throw new GitHubException((int)resp.StatusCode, "GitHub: " + msg + " (" + (int)resp.StatusCode + ")");
                }
                if (string.IsNullOrWhiteSpace(text)) return new Dictionary<string, object>();
                if (text.TrimStart().StartsWith("[")) return new Dictionary<string, object> { { "items", new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text) } };
                return Json.Parse(text);
            }
        }

        public async Task<string> UserLogin()
        {
            var d = await Call(HttpMethod.Get, "/user");
            return Json.Str(d, "login");
        }

        /// <summary>True only for people who are allowed to change this repository.</summary>
        public async Task<bool> CanWrite()
        {
            var p = Json.Obj(await Call(HttpMethod.Get, "/repos/" + repo), "permissions");
            object v;
            return p != null && p.TryGetValue("push", out v) && v is bool && (bool)v;
        }

        public async Task<string> DefaultBranch()
        {
            var d = await Call(HttpMethod.Get, "/repos/" + repo);
            return Json.Str(d, "default_branch", "main");
        }

        public class Head { public string Branch, CommitSha, TreeSha; }

        public async Task<Head> GetHead()
        {
            var h = new Head { Branch = await DefaultBranch() };
            var r = await Call(HttpMethod.Get, "/repos/" + repo + "/git/ref/heads/" + h.Branch);
            h.CommitSha = Json.Str(Json.Obj(r, "object"), "sha");
            var c = await Call(HttpMethod.Get, "/repos/" + repo + "/git/commits/" + h.CommitSha);
            h.TreeSha = Json.Str(Json.Obj(c, "tree"), "sha");
            return h;
        }

        public class Entry { public string Path, Sha, Type; public long Size; }

        public async Task<List<Entry>> Tree(string treeSha)
        {
            var d = await Call(HttpMethod.Get, "/repos/" + repo + "/git/trees/" + treeSha + "?recursive=1");
            var list = new List<Entry>();
            foreach (var o in Json.Arr(d, "tree"))
            {
                var e = o as Dictionary<string, object>;
                if (e == null) continue;
                list.Add(new Entry { Path = Json.Str(e, "path"), Sha = Json.Str(e, "sha"), Type = Json.Str(e, "type"), Size = Json.Int(e, "size", 0) });
            }
            return list;
        }

        public async Task<byte[]> Blob(string sha)
        {
            using (var resp = await Net.Client.SendAsync(Req(HttpMethod.Get, "/repos/" + repo + "/git/blobs/" + sha, null, "application/vnd.github.raw+json")))
            {
                if (!resp.IsSuccessStatusCode) throw new GitHubException((int)resp.StatusCode, "GitHub: could not read file (" + (int)resp.StatusCode + ")");
                var bytes = await resp.Content.ReadAsByteArrayAsync();
                var ct = resp.Content.Headers.ContentType;
                if (ct != null && ct.MediaType != null && ct.MediaType.Contains("json") && bytes.Length > 0 && bytes[0] == (byte)'{')
                {
                    // Server answered with JSON (base64) instead of raw bytes.
                    try
                    {
                        var d = Json.Parse(Encoding.UTF8.GetString(bytes));
                        if (Json.Str(d, "encoding") == "base64") return Convert.FromBase64String(Json.Str(d, "content").Replace("\n", "").Replace("\n", ""));
                    }
                    catch { }
                }
                return bytes;
            }
        }

        /// <summary>Reads a file. Without sign-in it uses raw.githubusercontent.com (no API limits).</summary>
        public async Task<byte[]> File(string commitSha, string path, string blobSha)
        {
            if (string.IsNullOrEmpty(token))
            {
                string url = "https://raw.githubusercontent.com/" + repo + "/" + commitSha + "/" +
                             string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
                using (var resp = await Net.Client.GetAsync(url))
                {
                    if (resp.IsSuccessStatusCode) return await resp.Content.ReadAsByteArrayAsync();
                }
            }
            return await Blob(blobSha);
        }

        public bool SignedIn => !string.IsNullOrEmpty(token);

        public async Task<string> CreateBlob(byte[] data)
        {
            string body = "{\"encoding\":\"base64\",\"content\":\"" + Convert.ToBase64String(data) + "\"}";
            var d = await Call(HttpMethod.Post, "/repos/" + repo + "/git/blobs", body);
            return Json.Str(d, "sha");
        }

        /// <summary>Creates one commit. entries: path -> blob sha (null = delete). texts: path -> file content.</summary>
        public async Task<string> Commit(Head head, Dictionary<string, string> blobs, Dictionary<string, string> texts, string message)
        {
            var tree = new List<object>();
            foreach (var kv in blobs)
                tree.Add(new Dictionary<string, object> { { "path", kv.Key }, { "mode", "100644" }, { "type", "blob" }, { "sha", kv.Value } });
            foreach (var kv in texts)
                tree.Add(new Dictionary<string, object> { { "path", kv.Key }, { "mode", "100644" }, { "type", "blob" }, { "content", kv.Value } });
            var t = await Call(HttpMethod.Post, "/repos/" + repo + "/git/trees",
                new Dictionary<string, object> { { "base_tree", head.TreeSha }, { "tree", tree } });
            string newTree = Json.Str(t, "sha");
            if (newTree == head.TreeSha) return null; // nothing changed
            var c = await Call(HttpMethod.Post, "/repos/" + repo + "/git/commits",
                new Dictionary<string, object> { { "message", message }, { "tree", newTree }, { "parents", new[] { head.CommitSha } } });
            string commit = Json.Str(c, "sha");
            await Call(new HttpMethod("PATCH"), "/repos/" + repo + "/git/refs/heads/" + head.Branch,
                new Dictionary<string, object> { { "sha", commit }, { "force", false } });
            return commit;
        }

        // ---- device-flow sign-in
        public class DeviceCode { public string Device, User, Uri; public int Interval, ExpiresIn; }

        public static async Task<DeviceCode> StartDeviceFlow()
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/device/code");
            req.Headers.Accept.ParseAdd("application/json");
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string> { { "client_id", ClientId }, { "scope", "public_repo" } });
            using (var resp = await Net.Client.SendAsync(req))
            {
                var d = Json.Parse(await resp.Content.ReadAsStringAsync());
                if (!d.ContainsKey("device_code")) throw new Exception("GitHub sign-in could not start: " + Json.Str(d, "error_description", Json.Str(d, "error")));
                return new DeviceCode
                {
                    Device = Json.Str(d, "device_code"),
                    User = Json.Str(d, "user_code"),
                    Uri = Json.Str(d, "verification_uri", "https://github.com/login/device"),
                    Interval = Math.Max(5, Json.Int(d, "interval", 5)),
                    ExpiresIn = Json.Int(d, "expires_in", 900)
                };
            }
        }

        public static async Task<string> PollDeviceFlow(DeviceCode dc, Func<bool> cancelled)
        {
            int interval = dc.Interval;
            var until = DateTime.Now.AddSeconds(dc.ExpiresIn);
            while (DateTime.Now < until && !cancelled())
            {
                await Task.Delay(interval * 1000);
                var req = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/oauth/access_token");
                req.Headers.Accept.ParseAdd("application/json");
                req.Content = new FormUrlEncodedContent(new Dictionary<string, string> {
                    { "client_id", ClientId }, { "device_code", dc.Device },
                    { "grant_type", "urn:ietf:params:oauth:grant-type:device_code" } });
                using (var resp = await Net.Client.SendAsync(req))
                {
                    var d = Json.Parse(await resp.Content.ReadAsStringAsync());
                    string tok = Json.Str(d, "access_token");
                    if (!string.IsNullOrEmpty(tok)) return tok;
                    string err = Json.Str(d, "error");
                    if (err == "slow_down") interval += 5;
                    else if (err != "authorization_pending") throw new Exception("GitHub sign-in failed: " + Json.Str(d, "error_description", err));
                }
            }
            return null;
        }
    }

    // ------------------------------------------------------------------ banners
    class Banner
    {
        public static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp" };
        public static readonly string[] VideoExt = { ".mp4", ".webm", ".mkv", ".m4v", ".mov", ".3gp" };

        public string BaseName = "banner";   // name without number prefix and extension
        public string Ext = ".jpg";
        public string MediaSha;              // existing file in the repo
        public string LocalPath;             // file on this PC
        public bool Stored;                  // LocalPath is already in this place's private list
        public bool IsNew => LocalPath != null && !Stored;
        public bool Disabled;
        public string Title = "", Text = "";
        public int Duration;                 // 0 = default
        public string From = "", Until = "";
        public System.Drawing.Image Thumb;
        public byte[] ImageBytes;            // for preview

        public bool IsVideo => VideoExt.Contains(Ext.ToLowerInvariant());

        public static bool IsMedia(string name)
        {
            string e = Path.GetExtension(name).ToLowerInvariant();
            return ImageExt.Contains(e) || VideoExt.Contains(e);
        }

        public static string CleanBase(string fileNameNoExt)
        {
            string s = fileNameNoExt.TrimStart('_');
            s = Regex.Replace(s, @"^\d+[-_ .]*", "");
            return s;
        }

        public static string Slug(string s)
        {
            s = Regex.Replace(s ?? "", @"[^A-Za-z0-9]+", "-").Trim('-').ToLowerInvariant();
            if (s.Length > 40) s = s.Substring(0, 40).Trim('-');
            return s.Length == 0 ? "banner" : s;
        }

        public void ParseCaption(string txt)
        {
            var body = new List<string>();
            foreach (var raw in txt.TrimStart('\uFEFF').Replace("\r\n", "\n").Split('\n'))
            {
                var m = Regex.Match(raw, @"^\s*(title|duration|from|until)\s*[:=]\s*(.*)$", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string k = m.Groups[1].Value.ToLowerInvariant(), v = m.Groups[2].Value.Trim();
                    if (k == "duration") { int n; int.TryParse(v, out n); Duration = n; }
                    else if (k == "from") From = v;
                    else if (k == "until") Until = v;
                    else Title = v;
                }
                else body.Add(raw);
            }
            while (body.Count > 0 && body[0].Trim() == "") body.RemoveAt(0);
            while (body.Count > 0 && body[body.Count - 1].Trim() == "") body.RemoveAt(body.Count - 1);
            if (Title == "" && body.Count > 0) { Title = body[0].Trim(); body.RemoveAt(0); }
            Text = string.Join("\n", body).Trim();
        }

        public string BuildCaption()
        {
            var sb = new StringBuilder();
            string t = (Title ?? "").Trim(), x = (Text ?? "").Replace("\r\n", "\n").Trim();
            if (t == "" && x != "")
            {
                // keep the text as text: first line would otherwise become the title
                t = x.Split('\n')[0]; x = string.Join("\n", x.Split('\n').Skip(1)).Trim();
            }
            if (t != "") sb.Append(t).Append('\n');
            if (x != "") sb.Append(x).Append('\n');
            if (Duration > 0) sb.Append("duration: ").Append(Duration).Append('\n');
            if (From != "") sb.Append("from: ").Append(From).Append('\n');
            if (Until != "") sb.Append("until: ").Append(Until).Append('\n');
            return sb.ToString();
        }
    }
}
