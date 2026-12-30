using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Windows.Forms;

namespace TVBannersManager
{
    /// <summary>Run by the GitHub build (TVB_SELFTEST=output folder, TVB_DATA=empty folder). Never runs for users.</summary>
    static class SelfTest
    {
        static StreamWriter log;

        static void Check(bool ok, string what)
        {
            log.WriteLine((ok ? "OK   " : "FAIL ") + what);
            log.Flush();
            if (!ok) throw new Exception(what);
        }

        static void Shot(Control c, string file)
        {
            using (var b = new Bitmap(c.Width, c.Height)) { c.DrawToBitmap(b, new Rectangle(0, 0, c.Width, c.Height)); b.Save(file); }
        }

        static void Wait(int ms)
        {
            var until = DateTime.Now.AddMilliseconds(ms);
            while (DateTime.Now < until) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
        }

        public static int Run(string outDir)
        {
            Directory.CreateDirectory(outDir);
            log = new StreamWriter(Path.Combine(outDir, "selftest.txt"));
            try { Test(outDir); log.WriteLine("ALL PASSED"); return 0; }
            catch (Exception ex) { log.WriteLine("FAIL " + ex); return 1; }
            finally { log.Dispose(); }
        }

        static void Test(string outDir)
        {
            string cfgFile = Path.Combine(AppConfig.DataDir, "config.json");

            var fresh = AppConfig.Load();
            Check(fresh.IsLocal && !fresh.NeedsChoice, "a new computer gets its own list without questions");
            File.WriteAllText(cfgFile, "{\"repo\":\"duduyag/tv-banners\",\"tvIp\":\"10.0.0.9\",\"token\":\"x\"}");
            var old = AppConfig.Load();
            Check(old.NeedsChoice && old.TvIp == "10.0.0.9", "a computer with 1.0.x settings is asked once");
            old.Save();
            Check(AppConfig.Load().NeedsChoice, "saving before the answer does not skip the question");
            File.Delete(cfgFile);

            string img = Path.Combine(outDir, "sample.png"), img2 = Path.Combine(outDir, "sample2.png");
            foreach (var p in new[] { img, img2 })
                using (var b = new Bitmap(640, 360)) { using (var g = Graphics.FromImage(b)) g.Clear(p == img ? Color.SteelBlue : Color.DarkOrange); b.Save(p); }

            var one = new LocalStore("one");
            Dictionary<string, object> set;
            Check(one.Load(out set).Count == 0, "a new place starts empty");
            var list = new List<Banner> {
                new Banner { Ext = ".png", LocalPath = img, Title = "שלום", Text = "שורה\nשנייה", Duration = 7, From = "2026-01-01" },
                new Banner { Ext = ".png", LocalPath = img2, Title = "off", Disabled = true } };
            one.Save(list, new Dictionary<string, object> { { "widthPercent", 40 }, { "activeDays", new List<string> { "sun" } } });
            var back = new LocalStore("one").Load(out set);
            Check(back.Count == 2 && back[0].Title == "שלום" && back[0].Text == "שורה\nשנייה" && back[0].Duration == 7 && back[0].From == "2026-01-01" && back[1].Disabled, "the list survives a restart");
            Check(Json.Int(set, "widthPercent", 0) == 40 && Json.Arr(set, "activeDays").Count == 1, "settings survive a restart");
            Check(new LocalStore("two").Load(out set).Count == 0, "another place does not see it");

            var feed = new LocalFeed("one");
            feed.SetList(back, new Dictionary<string, object> { { "widthPercent", 40 } });
            using (var wc = new WebClient { Encoding = System.Text.Encoding.UTF8 })
            {
                var pl = Json.Parse(wc.DownloadString(feed.PreviewUrl + "playlist.json?t=1"));
                var items = Json.Arr(pl, "items");
                Check(items.Count == 1, "only enabled banners are sent");
                var data = wc.DownloadData(feed.PreviewUrl + Json.Str((Dictionary<string, object>)items[0], "file"));
                Check(data.SequenceEqual(File.ReadAllBytes(img)), "the file arrives intact");
                Check(wc.DownloadString(feed.PreviewUrl).Contains("playlist.json"), "the preview page opens");
                bool refused = false;
                try { wc.DownloadString(feed.PreviewUrl + "list.json"); } catch (WebException) { refused = true; }
                Check(refused, "nothing else in the folder is served");
                var done = feed.WaitForTv();
                wc.DownloadString(feed.PreviewUrl + "done?ok=1&failed=0");
                Check(done.Wait(2000) && done.Result == 0, "the TV's confirmation is received");
            }
            back.RemoveAt(0);
            one.Save(back, new Dictionary<string, object>());
            Check(Directory.GetFiles(Path.Combine(AppConfig.DataDir, "places", "one")).Length == 2, "removed files are cleaned up");
            Check(File.Exists(img), "the original photo is not touched");

            Application.EnableVisualStyles();
            var form = new MainForm();
            form.Show();
            Wait(3000);
            Check(form.TestBanners.Count == 0, "the program opens with an empty list");
            Shot(form, Path.Combine(outDir, "1-empty.png"));
            form.TestAdd(img);
            form.SaveLocal();
            Wait(300);
            Shot(form, Path.Combine(outDir, "2-added.png"));
            var load = form.LoadList();
            Wait(300);
            Check(form.TestBanners.Count == 1 && form.TestBanners[0].Stored, "a banner added in the window is saved");
            form.TestTab(1);
            Wait(300);
            Shot(form, Path.Combine(outDir, "3-settings.png"));
            using (var f = ChooseListDialog.Build("duduyag/tv-banners")) { f.Show(); Wait(200); Shot(f, Path.Combine(outDir, "4-question.png")); }
            Check(AppConfig.Load().IsLocal && !AppConfig.Load().NeedsChoice, "the choice is remembered");
        }
    }
}
