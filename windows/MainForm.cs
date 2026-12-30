using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TVBannersManager
{
    static class Program
    {
        [STAThread]
        static int Main()
        {
            string test = Environment.GetEnvironmentVariable("TVB_SELFTEST");
            if (test != null) return SelfTest.Run(test);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Installer.CleanupOld();
            if (Installer.OfferInstall(null)) return 0;
            Application.Run(new MainForm());
            return 0;
        }
    }

    class MainForm : Form
    {
        readonly AppConfig cfg = AppConfig.Load();
        readonly List<Banner> banners = new List<Banner>();
        Dictionary<string, object> settings = new Dictionary<string, object>();
        bool dirty, loading, loadingSettings, settingsLoaded, busy;
        LocalStore store;
        LocalFeed feed;
        Button btnLocalMode, btnCloudMode;
        Control[] cloudOnly;
        Label lblPlace, lblSaveNote;

        static readonly Color Accent = Color.FromArgb(0, 120, 212);
        static readonly Font UiFont = new Font("Segoe UI", 10f);
        static readonly Font BigFont = new Font("Segoe UI Semibold", 11f);

        // header
        Label lblGitHub;
        Button btnGitHub;
        TabControl tabs;

        // TV tab
        ComboBox cboIp;
        TextBox txtLog;
        Button btnFind, btnInstall, btnShowNow, btnCheck;

        // banners tab
        ListView list;
        ImageList thumbs;
        PictureBox preview;
        TextBox txtTitle, txtText;
        NumericUpDown numSeconds;
        DateTimePicker dtFrom, dtUntil;
        CheckBox chkEnabled;
        Button btnPublish, btnAdd, btnRemove, btnUp, btnDown, btnReload, btnPreview;
        Label lblStatus;
        Panel editPanel;

        // settings tab
        NumericUpDown numInterval, numDuration, numWidth;
        ComboBox cboPosition;
        CheckBox chkAllDay, chkMute;
        DateTimePicker dtStart, dtEnd;
        CheckBox[] chkDays;
        TextBox txtRepo;

        static readonly string[] DayKeys = { "sun", "mon", "tue", "wed", "thu", "fri", "sat" };
        static readonly string[] DayNames = { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };

        static string VersionText
        {
            get
            {
                var v = typeof(MainForm).Assembly.GetName().Version;
                return "v" + v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        public MainForm()
        {
            Text = "TV Banners Manager " + VersionText;
            Font = UiFont;
            Size = new Size(1100, 760);
            MinimumSize = new Size(900, 620);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildHeader();
            tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(16, 6) };
            tabs.TabPages.Add(BuildBannersTab());
            tabs.TabPages.Add(BuildSettingsTab());
            tabs.TabPages.Add(BuildTvTab());
            Controls.Add(tabs);
            Controls.SetChildIndex(tabs, 0);
            tabs.Deselecting += (s, e) => { ValidateChildren(); if (ReadSettingsFromUi()) SetDirty(true); };

            Shown += async (s, e) => await Startup();
            FormClosing += (s, e) =>
            {
                if (dirty && MessageBox.Show(this, "You have changes that were not published to the TV.\nClose anyway?",
                        "TV Banners", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.No)
                    e.Cancel = true;
            };
        }

        // =====================================================================  UI building

        void BuildHeader()
        {
            var top = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Color.FromArgb(16, 24, 32), Padding = new Padding(14, 0, 14, 0) };
            var title = new Label { Text = "TV Banners Manager   " + VersionText, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 15f), AutoSize = true, Location = new Point(14, 13) };
            btnGitHub = new Button { Text = "Connect GitHub", AutoSize = true, Dock = DockStyle.Right, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Accent };
            btnGitHub.FlatAppearance.BorderSize = 0;
            btnGitHub.Click += async (s, e) => await ConnectGitHub();
            lblGitHub = new Label { Text = "", ForeColor = Color.FromArgb(159, 179, 200), AutoSize = false, Dock = DockStyle.Right, Width = 330, TextAlign = ContentAlignment.MiddleRight, Padding = new Padding(0, 0, 10, 0) };
            top.Controls.Add(title);
            top.Controls.Add(lblGitHub);
            top.Controls.Add(btnGitHub);
            var wrap = new Panel { Dock = DockStyle.Right, Width = 170, Padding = new Padding(0, 12, 0, 12) };
            wrap.Controls.Add(btnGitHub);
            btnGitHub.Dock = DockStyle.Fill;
            top.Controls.Add(wrap);
            Controls.Add(top);
        }

        TabPage BuildBannersTab()
        {
            var page = new TabPage("  Banners  ") { Padding = new Padding(10) };

            // bottom bar
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 58, Padding = new Padding(0, 10, 0, 4) };
            btnPublish = new Button { Text = "Publish to TV", Dock = DockStyle.Right, Width = 220, Font = BigFont, BackColor = Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            btnPublish.FlatAppearance.BorderSize = 0;
            btnPublish.Click += async (s, e) => await Publish();
            btnPreview = new Button { Text = "Preview in browser", Dock = DockStyle.Right, Width = 170 };
            btnPreview.Click += (s, e) => OpenUrl(cfg.IsLocal ? feed.PreviewUrl : cfg.PagesUrl);
            btnReload = new Button { Text = "Reload", Dock = DockStyle.Right, Width = 100 };
            btnReload.Click += async (s, e) =>
            {
                if (dirty && MessageBox.Show(this, "Discard your unpublished changes and reload?", "TV Banners", MessageBoxButtons.YesNo) == DialogResult.No) return;
                await LoadList();
            };
            lblStatus = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.DimGray };
            bottom.Controls.Add(lblStatus);
            bottom.Controls.Add(Spacer());
            bottom.Controls.Add(btnReload);
            bottom.Controls.Add(Spacer());
            bottom.Controls.Add(btnPreview);
            bottom.Controls.Add(Spacer());
            bottom.Controls.Add(btnPublish);

            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.None };

            // ---- left: list + buttons
            thumbs = new ImageList { ImageSize = new Size(128, 72), ColorDepth = ColorDepth.Depth32Bit };
            list = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false,
                SmallImageList = thumbs, AllowDrop = true, HeaderStyle = ColumnHeaderStyle.Nonclickable
            };
            list.Columns.Add("Banner", 300);
            list.Columns.Add("Seconds", 75);
            list.Columns.Add("Dates", 150);
            list.SelectedIndexChanged += (s, e) => ShowSelected();
            list.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            list.DragDrop += (s, e) => AddFiles((string[])e.Data.GetData(DataFormats.FileDrop));

            var tools = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(0, 6, 0, 0), WrapContents = false };
            btnAdd = new Button { Text = "+ Add photo / video…", AutoSize = true, Font = BigFont };
            btnAdd.Click += (s, e) => PickFiles();
            btnRemove = new Button { Text = "Remove", AutoSize = true };
            btnRemove.Click += (s, e) => RemoveSelected();
            btnUp = new Button { Text = "▲ Up", AutoSize = true };
            btnUp.Click += (s, e) => MoveSelected(-1);
            btnDown = new Button { Text = "▼ Down", AutoSize = true };
            btnDown.Click += (s, e) => MoveSelected(1);
            tools.Controls.AddRange(new Control[] { btnAdd, btnRemove, btnUp, btnDown });

            var hint = new Label
            {
                Dock = DockStyle.Top, Height = 26, ForeColor = Color.DimGray,
                Text = "Tip: drag photos or videos from a folder straight into this list."
            };
            split.Panel1.Controls.Add(list);
            split.Panel1.Controls.Add(hint);
            split.Panel1.Controls.Add(tools);

            // ---- right: editor
            editPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 0, 0), AutoScroll = true };
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            preview = new PictureBox { Height = 230, Dock = DockStyle.Top, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(16, 24, 32), Margin = new Padding(0, 0, 0, 8) };
            txtTitle = new TextBox { Dock = DockStyle.Top, Font = BigFont };
            txtText = new TextBox { Dock = DockStyle.Top, Multiline = true, Height = 90, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
            numSeconds = new NumericUpDown { Minimum = 0, Maximum = 600, Width = 90 };
            dtFrom = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy", ShowCheckBox = true, Checked = false, Width = 150 };
            dtUntil = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy", ShowCheckBox = true, Checked = false, Width = 150 };
            chkEnabled = new CheckBox { Text = "Show this banner on the TV", AutoSize = true, Checked = true };

            t.Controls.Add(preview);
            t.Controls.Add(Caption("Title (bold line)"));
            t.Controls.Add(txtTitle);
            t.Controls.Add(Caption("Text (1–3 short lines, Hebrew is fine)"));
            t.Controls.Add(txtText);
            var row1 = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 8, 0, 0) };
            row1.Controls.Add(new Label { Text = "Seconds on screen:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            row1.Controls.Add(numSeconds);
            row1.Controls.Add(new Label { Text = "(0 = default)", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(4, 6, 0, 0) });
            t.Controls.Add(row1);
            var row2 = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 8, 0, 0) };
            row2.Controls.Add(new Label { Text = "Show from:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            row2.Controls.Add(dtFrom);
            row2.Controls.Add(new Label { Text = "until:", AutoSize = true, Margin = new Padding(10, 6, 4, 0) });
            row2.Controls.Add(dtUntil);
            t.Controls.Add(row2);
            t.Controls.Add(new Label { Text = "Tick a date box only if the banner is for a limited time.", AutoSize = true, ForeColor = Color.DimGray });
            t.Controls.Add(chkEnabled);
            editPanel.Controls.Add(t);
            split.Panel2.Controls.Add(editPanel);

            txtTitle.TextChanged += (s, e) => { AutoRtl(txtTitle); EditChanged(); };
            txtText.TextChanged += (s, e) => { AutoRtl(txtText); EditChanged(); };
            numSeconds.ValueChanged += (s, e) => EditChanged();
            dtFrom.ValueChanged += (s, e) => EditChanged();
            dtUntil.ValueChanged += (s, e) => EditChanged();
            chkEnabled.CheckedChanged += (s, e) => EditChanged();

            page.Controls.Add(split);
            page.Controls.Add(bottom);
            page.Resize += (s, e) => { try { split.SplitterDistance = Math.Max(300, page.Width / 2); } catch { } };
            return page;
        }

        TabPage BuildSettingsTab()
        {
            var page = new TabPage("  Timing & look  ") { Padding = new Padding(16), AutoScroll = true };
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            numInterval = new NumericUpDown { Minimum = 1, Maximum = 240, Width = 90 };
            numDuration = new NumericUpDown { Minimum = 3, Maximum = 300, Width = 90 };
            numWidth = new NumericUpDown { Minimum = 10, Maximum = 60, Width = 90 };
            cboPosition = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
            cboPosition.Items.AddRange(new object[] { "bottom-right", "bottom-left", "top-right", "top-left" });
            chkAllDay = new CheckBox { Text = "All day", AutoSize = true };
            dtStart = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 90 };
            dtEnd = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 90 };
            chkMute = new CheckBox { Text = "Play videos without sound (recommended)", AutoSize = true };
            chkDays = new CheckBox[7];
            var days = new FlowLayoutPanel { AutoSize = true };
            for (int i = 0; i < 7; i++) { chkDays[i] = new CheckBox { Text = DayNames[i], AutoSize = true }; days.Controls.Add(chkDays[i]); }
            var hours = new FlowLayoutPanel { AutoSize = true };
            hours.Controls.Add(dtStart);
            hours.Controls.Add(new Label { Text = "to", AutoSize = true, Margin = new Padding(6, 6, 6, 0) });
            hours.Controls.Add(dtEnd);
            hours.Controls.Add(chkAllDay);
            chkAllDay.CheckedChanged += (s, e) => { dtStart.Enabled = dtEnd.Enabled = !chkAllDay.Checked; SettingsChanged(); };

            AddRow(t, "Show a banner every (minutes):", numInterval);
            AddRow(t, "Photo stays on screen (seconds):", numDuration);
            AddRow(t, "Corner of the screen:", cboPosition);
            AddRow(t, "Banner size (% of screen width):", numWidth);
            AddRow(t, "Show between:", hours);
            AddRow(t, "Days:", days);
            AddRow(t, "Videos:", chkMute);

            foreach (var c in new Control[] { numInterval, numDuration, numWidth }) ((NumericUpDown)c).ValueChanged += (s, e) => SettingsChanged();
            cboPosition.SelectedIndexChanged += (s, e) => SettingsChanged();
            dtStart.ValueChanged += (s, e) => SettingsChanged();
            dtEnd.ValueChanged += (s, e) => SettingsChanged();
            chkMute.CheckedChanged += (s, e) => SettingsChanged();
            foreach (var c in chkDays) c.CheckedChanged += (s, e) => SettingsChanged();

            var btnSaveSettings = new Button
            {
                Text = "Save && send to TV", AutoSize = true, Font = BigFont, BackColor = Accent, ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat, Padding = new Padding(16, 4, 16, 4), Margin = new Padding(0, 18, 0, 0)
            };
            btnSaveSettings.FlatAppearance.BorderSize = 0;
            btnSaveSettings.Click += async (s, e) => { await Publish(); if (!lblStatus.Text.StartsWith("Publish failed")) MessageBox.Show(this, lblStatus.Text, "TV Banners", MessageBoxButtons.OK, MessageBoxIcon.Information); };
            int r0 = t.RowCount; t.RowCount = r0 + 1;
            t.Controls.Add(btnSaveSettings, 0, r0);
            t.SetColumnSpan(btnSaveSettings, 2);
            var note = lblSaveNote = new Label
            {
                Text = "",
                AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 8, 0, 0)
            };
            t.Controls.Add(note, 0, r0 + 1);
            t.SetColumnSpan(note, 2);

            var adv = new GroupBox { Text = "Advanced", Dock = DockStyle.Top, Height = 190, Padding = new Padding(10) };
            var advFlow = new FlowLayoutPanel { Dock = DockStyle.Fill };
            txtRepo = new TextBox { Width = 260, Text = cfg.Repo };
            var btnSaveRepo = new Button { Text = "Change repository", AutoSize = true };
            btnSaveRepo.Click += async (s, e) =>
            {
                string repo = txtRepo.Text.Trim();
                if (repo == "" || repo == cfg.Repo) { txtRepo.Text = cfg.Repo; return; }
                if (MessageBox.Show(this, "Switch to the repository \"" + repo + "\"?\nUnpublished changes will be lost.", "Repository", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                cfg.Repo = repo; cfg.Save(); await LoadFromGitHub();
            };
            var btnSignOut = new Button { Text = "Sign out of GitHub", AutoSize = true };
            btnSignOut.Click += (s, e) => { cfg.Token = ""; cfg.Save(); UpdateGitHubLabel(null); };
            var btnFolder = new Button { Text = "Open app data folder", AutoSize = true };
            btnFolder.Click += (s, e) => Process.Start("explorer.exe", AppConfig.DataDir);
            lblPlace = new Label { AutoSize = true, Margin = new Padding(0, 6, 0, 6) };
            advFlow.Controls.Add(lblPlace);
            advFlow.SetFlowBreak(lblPlace, true);
            btnCloudMode = new Button { Text = "Use my online list (GitHub)…", AutoSize = true };
            btnCloudMode.Click += async (s, e) => { if (ConfirmSwitch()) await SwitchToCloud(); };
            btnLocalMode = new Button { Text = "Use a separate list for this place…", AutoSize = true };
            btnLocalMode.Click += async (s, e) => { if (ConfirmSwitch()) { SwitchToLocal(); await LoadList(); } };
            advFlow.Controls.Add(btnCloudMode);
            advFlow.Controls.Add(btnLocalMode);
            var lblRepo = new Label { Text = "GitHub repository:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
            advFlow.Controls.Add(lblRepo);
            cloudOnly = new Control[] { lblRepo, txtRepo, btnSaveRepo, btnSignOut };
            var btnUpdate = new Button { Text = "Check for updates", AutoSize = true };
            btnUpdate.Click += async (s, e) => await CheckForUpdate(false);
            var btnInstallPc = new Button { Text = "Install on this computer", AutoSize = true, Enabled = !Installer.RunningInstalledCopy };
            btnInstallPc.Click += (s, e) =>
            {
                try { Installer.Install(); MessageBox.Show(this, "Installed ✔  Icons were added to the Desktop and the Start menu.", Installer.AppName); }
                catch (Exception ex) { MessageBox.Show(this, "Could not install: " + ex.Message, Installer.AppName); }
            };
            advFlow.Controls.AddRange(new Control[] { txtRepo, btnSaveRepo, btnSignOut, btnFolder, btnUpdate, btnInstallPc });
            adv.Controls.Add(advFlow);

            page.Controls.Add(adv);
            page.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 20 });
            page.Controls.Add(t);
            return page;
        }

        TabPage BuildTvTab()
        {
            var page = new TabPage("  TV box setup  ") { Padding = new Padding(16) };
            var steps = new Label
            {
                Dock = DockStyle.Top, Height = 150,
                Text =
                    "ONE TIME, on the Xiaomi TV box with the remote:\n" +
                    "   1.  Settings → System → About → click \"Android TV OS build\" 7 times (until it says you are a developer).\n" +
                    "   2.  Settings → System → Developer options → turn ON \"USB debugging\".\n" +
                    "   3.  Make sure the box is on the same Wi-Fi / network as this computer.\n\n" +
                    "Then click \"Find TV box\" and \"Install app on TV\". When the TV asks \"Allow USB debugging?\",\n" +
                    "tick \"Always allow from this computer\" and press OK. That's all."
            };
            var row = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, WrapContents = false };
            cboIp = new ComboBox { Width = 180, Text = cfg.TvIp, Margin = new Padding(4, 8, 8, 0) };
            btnFind = new Button { Text = "Find TV box", AutoSize = true, Margin = new Padding(0, 6, 16, 0) };
            btnFind.Click += async (s, e) => await FindTv();
            btnInstall = new Button { Text = "Install / update app on TV", AutoSize = true, Font = BigFont, BackColor = Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 4, 8, 0) };
            btnInstall.FlatAppearance.BorderSize = 0;
            btnInstall.Click += async (s, e) => await InstallOnTv();
            btnShowNow = new Button { Text = "Show a banner now", AutoSize = true, Margin = new Padding(0, 6, 8, 0) };
            btnShowNow.Click += async (s, e) => await TvCommand("show_now", "Asked the TV to show a banner now.");
            btnCheck = new Button { Text = "Check TV", AutoSize = true, Margin = new Padding(0, 6, 8, 0) };
            btnCheck.Click += async (s, e) => await CheckTv();
            row.Controls.Add(new Label { Text = "TV box address:", AutoSize = true, Margin = new Padding(0, 12, 0, 0) });
            row.Controls.AddRange(new Control[] { cboIp, btnFind, btnInstall, btnShowNow, btnCheck });

            txtLog = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.FromArgb(250, 250, 250), Font = new Font("Consolas", 10f) };
            page.Controls.Add(txtLog);
            page.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10 });
            page.Controls.Add(row);
            page.Controls.Add(steps);
            return page;
        }

        static Control Spacer() => new Panel { Dock = DockStyle.Right, Width = 8 };
        static Label Caption(string s) => new Label { Text = s, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 8, 0, 2) };

        static void AddRow(TableLayoutPanel t, string label, Control c)
        {
            int r = t.RowCount;
            t.RowCount = r + 1;
            t.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 10, 8, 4) }, 0, r);
            c.Margin = new Padding(0, 6, 0, 4);
            t.Controls.Add(c, 1, r);
        }

        static bool HasHebrew(string s) => !string.IsNullOrEmpty(s) && Regex.IsMatch(s, @"[\u0590-\u05FF]");

        static void AutoRtl(TextBox tb)
        {
            var want = HasHebrew(tb.Text) ? RightToLeft.Yes : RightToLeft.No;
            if (tb.RightToLeft != want) tb.RightToLeft = want;
        }

        static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        void Log(string s)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(Log), s); return; }
            txtLog.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + Environment.NewLine);
        }

        void Status(string s)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(Status), s); return; }
            lblStatus.Text = s;
        }

        void SetBusy(bool b)
        {
            busy = b;
            UseWaitCursor = b;
            foreach (var c in new Control[] { btnPublish, btnReload, btnAdd, btnRemove, btnUp, btnDown, btnInstall, btnFind, btnShowNow, btnCheck, btnGitHub })
                c.Enabled = !b;
        }

        // =====================================================================  start-up & GitHub

        async Task Startup()
        {
            Log("Ready. TV box address: " + (string.IsNullOrEmpty(cfg.TvIp) ? "(not set yet – click Find TV box)" : cfg.TvIp));
            // No sign-in needed to look at banners or to set up a TV box.
            // GitHub approval is asked only when you publish changes.
            if (cfg.NeedsChoice)
            {
                if (ChooseListDialog.Ask(this, cfg.Repo) != DialogResult.No || !await SwitchToCloud(false)) SwitchToLocal();
            }
            else cfg.Save();
            await LoadList();
            if (Environment.GetEnvironmentVariable("TVB_SELFTEST") == null) await CheckForUpdate(true);
        }

        // =====================================================================  which list this computer uses

        bool ConfirmSwitch() =>
            !busy && MessageBox.Show(this, "Show a different banner list on this computer?\n\nNo banners are deleted. The TV changes only when you click \"Publish to TV\"." +
                (dirty ? "\nYour unpublished changes will be lost." : ""), Installer.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

        /// <summary>From now on this computer has its own private list and no access to the online one.</summary>
        void SwitchToLocal()
        {
            cfg.NeedsChoice = false;
            cfg.Mode = AppConfig.Local;
            cfg.Token = "";
            cfg.Save();
        }

        /// <summary>Uses the online list. Only for someone who can sign in as its owner.</summary>
        async Task<bool> SwitchToCloud(bool load = true)
        {
            bool allowed = false;
            try
            {
                if (cfg.Token == "" && !await ConnectGitHub(false)) return false;
                allowed = await Api().CanWrite();
                if (!allowed)
                    MessageBox.Show(this, "This GitHub account cannot change the list " + cfg.Repo + ".\nThis computer keeps its own separate list.", "GitHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (GitHubException ex) when (ex.Status == 401)
            {
                MessageBox.Show(this, "The GitHub sign-in expired. Try again to sign in.", "GitHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not reach GitHub: " + ex.Message, "GitHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            if (!allowed)
            {
                cfg.Token = "";
                if (!cfg.NeedsChoice) cfg.Save();
                return false;
            }
            cfg.NeedsChoice = false;
            cfg.Mode = AppConfig.Cloud;
            cfg.Save();
            if (load) await LoadList();
            return true;
        }

        void ShowMode()
        {
            bool local = cfg.IsLocal;
            foreach (var c in cloudOnly) c.Visible = !local;
            btnLocalMode.Visible = !local;
            btnCloudMode.Visible = local;
            btnGitHub.Parent.Visible = !local;
            if (local) lblGitHub.Text = "Private list · only on this computer";
            lblPlace.Text = local
                ? "This computer has its own private list. It is not shared with any other computer."
                : "This computer uses the online list. Changes here appear on every computer and TV that uses it.";
            lblSaveNote.Text = local
                ? "This saves these settings together with your banners and sends them to the TV. The TV must be on."
                : "This saves these settings together with your banners. The TV updates within about 2 minutes.";
        }

        internal async Task LoadList()
        {
            ShowMode();
            if (cfg.IsLocal) LoadLocal(); else await LoadFromGitHub();
        }

        void LoadLocal()
        {
            if (store == null) { store = new LocalStore(cfg.PlaceId); feed = new LocalFeed(cfg.PlaceId); }
            banners.Clear();
            try
            {
                banners.AddRange(store.Load(out settings));
                Status(banners.Count == 0
                    ? "No banners here yet. Click \"+ Add photo / video…\" to start."
                    : banners.Count + " banner(s) loaded. Add, edit or reorder, then click \"Publish to TV\".");
            }
            catch (Exception ex) { settings = new Dictionary<string, object>(); Status("Could not load: " + ex.Message); }
            foreach (var b in banners) b.Thumb = MakeThumb(b);
            ShowSettings();
            ReadSettingsFromUi();
            feed.SetList(banners, settings);
            RefreshList(banners.Count > 0 ? 0 : -1);
            SetDirty(false);
        }

        internal void SaveLocal()
        {
            store.Save(banners, settings);
            feed.SetList(banners, settings);
            RefreshList(list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : (banners.Count > 0 ? 0 : -1));
            SetDirty(false);
        }

        async Task PublishLocal()
        {
            SetBusy(true);
            bool saved = false;
            try
            {
                SaveLocal();
                saved = true;
                if (CurrentIp() == "") { Status("Saved on this computer. To show it, set up the TV in the \"TV box setup\" tab."); return; }
                Status("Sending to the TV…");
                var adb = await ConnectTv();
                if (adb == null) throw new Exception("could not connect to the TV. Is it on? See the \"TV box setup\" tab.");
                await SendToTv(adb, false);
                Status("Published ✔  " + banners.Count(b => !b.Disabled) + " banner(s) are on the TV  (size " + Json.Int(settings, "widthPercent", 28) + "%, every " + (Json.Int(settings, "intervalSeconds", 180) / 60) + " min)");
            }
            catch (Exception ex)
            {
                string msg = (saved ? "Your banners are saved on this computer, but were not sent to the TV:\n" : "Could not save:\n") + ex.Message;
                Status("Publish failed: " + ex.Message);
                MessageBox.Show(this, msg, "Publish", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { SetBusy(false); }
        }

        /// <summary>Installs or updates the TV app when needed, then sends this place's list.</summary>
        async Task SendToTv(Adb adb, bool forceInstall)
        {
            var need = new Version(1, 1);
            if (forceInstall || await adb.AppVersion(cfg.TvIp) < need)
            {
                Status("Installing the TV app…");
                if (!await adb.InstallApp(cfg.TvIp, cfg.ApkUrl, null)) throw new Exception("the TV app could not be installed. See the \"TV box setup\" tab.");
                if (await adb.AppVersion(cfg.TvIp) < need) throw new Exception("the TV app is too old. Try again in a few minutes.");
            }
            Log("Sending this place's banners to the TV…");
            Status("Sending to the TV…");
            await adb.SendLocal(cfg.TvIp, feed);
            Log("The TV now has this place's banners ✔");
            if (banners.Any(b => !b.Disabled)) await adb.Command(cfg.TvIp, "show_now");
        }

        async Task CheckForUpdate(bool silent)
        {
            try
            {
                var v = await Installer.UpdateFromGitHub(AppConfig.ProgramRepo);
                if (v == null)
                {
                    if (!silent) MessageBox.Show(this, "You have the latest version (v" + Installer.Short(Installer.CurrentVersion) + ").", Installer.AppName);
                    return;
                }
                if (MessageBox.Show(this, "A new version was downloaded: v" + Installer.Short(v) + ".\n\nRestart the program now to use it?",
                        Installer.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Installer.Restart();
            }
            catch (Exception ex)
            {
                if (!silent) MessageBox.Show(this, "Could not check for updates: " + ex.Message, Installer.AppName);
            }
        }

        void UpdateGitHubLabel(string login)
        {
            lblGitHub.Text = login == null ? "Not signed in (asked only when you publish)" : "GitHub: " + login + "  ·  " + cfg.Repo;
            btnGitHub.Text = login == null ? "Sign in to GitHub" : "Switch account";
        }

        async Task<bool> ConnectGitHub(bool reload = true)
        {
            string token = null;
            try
            {
                var dc = await GitHub.StartDeviceFlow();
                using (var dlg = new DeviceCodeDialog(dc.User, dc.Uri))
                {
                    bool cancelled = false;
                    var poll = GitHub.PollDeviceFlow(dc, () => cancelled);
                    var _ = poll.ContinueWith(t => { try { BeginInvoke(new Action(() => { try { if (!dlg.IsDisposed) dlg.Close(); } catch { } })); } catch { } });
                    try { Clipboard.SetText(dc.User); } catch { }
                    OpenUrl(dc.Uri);
                    dlg.ShowDialog(this);
                    cancelled = true;
                    if (poll.IsCompleted && !poll.IsFaulted) token = poll.Result;
                    else if (poll.IsFaulted) throw poll.Exception.InnerException;
                    if (dlg.PastedToken != null) token = dlg.PastedToken;
                }
            }
            catch (Exception ex)
            {
                if (MessageBox.Show(this, ex.Message + "\n\nUse a token instead?", "GitHub", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    token = TokenPrompt.Ask(this);
            }
            if (string.IsNullOrEmpty(token)) return false;
            try
            {
                string login = await new GitHub(cfg.Repo, token).UserLogin();
                cfg.Token = token;
                cfg.Save();
                UpdateGitHubLabel(login);
                if (reload) await LoadFromGitHub();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "That did not work: " + ex.Message, "GitHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        GitHub Api() => new GitHub(cfg.Repo, cfg.Token);

        async Task LoadFromGitHub()
        {
            SetBusy(true);
            Status("Loading banners from GitHub…");
            try
            {
                var api = Api();
                if (api.SignedIn)
                {
                    try { UpdateGitHubLabel(await api.UserLogin()); }
                    catch (GitHubException ex) when (ex.Status == 401)
                    {
                        cfg.Token = ""; cfg.Save(); api = Api(); UpdateGitHubLabel(null);
                    }
                }
                else UpdateGitHubLabel(null);
                var head = await api.GetHead();
                var entries = (await api.Tree(head.TreeSha))
                    .Where(e => e.Type == "blob" && e.Path.StartsWith("banners/") && e.Path.IndexOf('/', 8) < 0)
                    .ToList();

                var newList = new List<Banner>();
                var byName = entries.ToDictionary(e => e.Path.Substring(8), e => e, StringComparer.OrdinalIgnoreCase);
                var media = entries.Where(e => Banner.IsMedia(e.Path))
                    .OrderBy(e => Path.GetFileName(e.Path).TrimStart('_'), StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var e in media)
                {
                    string file = Path.GetFileName(e.Path);
                    string noExt = Path.GetFileNameWithoutExtension(file);
                    var b = new Banner
                    {
                        BaseName = Banner.CleanBase(noExt),
                        Ext = Path.GetExtension(file),
                        MediaSha = e.Sha,
                        Disabled = file.StartsWith("_")
                    };
                    GitHub.Entry txt;
                    if (byName.TryGetValue(noExt + ".txt", out txt))
                        b.ParseCaption(Encoding.UTF8.GetString(await api.File(head.CommitSha, txt.Path, txt.Sha)));
                    if (!b.IsVideo && e.Size < 30_000_000)
                    {
                        try { b.ImageBytes = await api.File(head.CommitSha, e.Path, e.Sha); } catch { }
                    }
                    newList.Add(b);
                }

                settings = new Dictionary<string, object>();
                GitHub.Entry st;
                if (byName.TryGetValue("settings.json", out st))
                {
                    try { settings = Json.Parse(Encoding.UTF8.GetString(await api.File(head.CommitSha, st.Path, st.Sha)).TrimStart('\uFEFF')); } catch { }
                }

                banners.Clear();
                banners.AddRange(newList);
                foreach (var b in banners) b.Thumb = MakeThumb(b);
                ShowSettings();
                RefreshList(banners.Count > 0 ? 0 : -1);
                SetDirty(false);
                Status(banners.Count + " banner(s) loaded. Add, edit or reorder, then click \"Publish to TV\".");
            }
            catch (GitHubException ex) when (ex.Status == 401)
            {
                cfg.Token = ""; cfg.Save(); UpdateGitHubLabel(null);
                Status("GitHub connection expired – click \"Connect GitHub\".");
            }
            catch (Exception ex)
            {
                Status("Could not load: " + ex.Message);
            }
            finally { SetBusy(false); }
        }

        // =====================================================================  banners list

        static Image MakeThumb(Banner b)
        {
            var bmp = new Bitmap(128, 72);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.FromArgb(16, 24, 32));
                Image src = null;
                try
                {
                    if (b.ImageBytes != null) src = Image.FromStream(new MemoryStream(b.ImageBytes));
                    else if (!b.IsVideo && b.LocalPath != null) src = Image.FromStream(new MemoryStream(File.ReadAllBytes(b.LocalPath)));
                }
                catch { src = null; }
                if (src != null)
                {
                    float sc = Math.Min(128f / src.Width, 72f / src.Height);
                    int w = (int)(src.Width * sc), h = (int)(src.Height * sc);
                    g.DrawImage(src, (128 - w) / 2, (72 - h) / 2, w, h);
                    src.Dispose();
                }
                else
                {
                    using (var f = new Font("Segoe UI Semibold", 12f))
                        g.DrawString(b.IsVideo ? "▶ VIDEO" : "PHOTO", f, Brushes.White, new RectangleF(0, 0, 128, 72),
                            new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
                }
                if (b.Disabled)
                {
                    using (var br = new SolidBrush(Color.FromArgb(170, 0, 0, 0))) g.FillRectangle(br, 0, 0, 128, 72);
                    using (var f = new Font("Segoe UI Semibold", 10f))
                        g.DrawString("OFF", f, Brushes.Orange, 4, 4);
                }
            }
            return bmp;
        }

        void RefreshList(int select)
        {
            try { RefreshListInner(select); } finally { loading = false; }
            if (select >= 0 && select < list.Items.Count)
            {
                list.Items[select].Selected = true;
                list.Items[select].EnsureVisible();
            }
            ShowSelected();
        }

        void RefreshListInner(int select)
        {
            loading = true;
            list.BeginUpdate();
            list.Items.Clear();
            thumbs.Images.Clear();
            for (int i = 0; i < banners.Count; i++)
            {
                var b = banners[i];
                thumbs.Images.Add(b.Thumb ?? MakeThumb(b));
                string name = (i + 1) + ".  " + (string.IsNullOrWhiteSpace(b.Title) ? "(no title)" : b.Title);
                if (b.Disabled) name += "   [off]";
                if (b.IsNew) name += "   [new]";
                string dates = (b.From != "" || b.Until != "") ? (Nice(b.From) + " → " + Nice(b.Until)) : "always";
                var it = new ListViewItem(name, i);
                it.SubItems.Add(b.Duration > 0 ? b.Duration.ToString() : "default");
                it.SubItems.Add(dates);
                if (b.Disabled) it.ForeColor = Color.Gray;
                list.Items.Add(it);
            }
            list.EndUpdate();
        }

        static string Nice(string iso)
        {
            DateTime d;
            return DateTime.TryParse(iso, out d) ? d.ToString("dd/MM/yy") : "…";
        }

        Banner Selected => list.SelectedIndices.Count > 0 && list.SelectedIndices[0] < banners.Count ? banners[list.SelectedIndices[0]] : null;

        void ShowSelected()
        {
            if (loading) return;
            var b = Selected;
            loading = true;
            editPanel.Enabled = b != null;
            if (b == null)
            {
                preview.Image = null; txtTitle.Text = ""; txtText.Text = ""; numSeconds.Value = 0;
                dtFrom.Checked = false; dtUntil.Checked = false;
                loading = false;
                return;
            }
            try
            {
                if (b.ImageBytes != null) preview.Image = Image.FromStream(new MemoryStream(b.ImageBytes));
                else if (b.LocalPath != null && !b.IsVideo) preview.Image = Image.FromStream(new MemoryStream(File.ReadAllBytes(b.LocalPath)));
                else preview.Image = b.Thumb;
            }
            catch { preview.Image = b.Thumb; }
            txtTitle.Text = b.Title;
            txtText.Text = (b.Text ?? "").Replace("\n", "\r\n");
            AutoRtl(txtTitle); AutoRtl(txtText);
            numSeconds.Value = Math.Max(0, Math.Min(600, b.Duration));
            SetDate(dtFrom, b.From);
            SetDate(dtUntil, b.Until);
            chkEnabled.Checked = !b.Disabled;
            loading = false;
        }

        static void SetDate(DateTimePicker p, string iso)
        {
            DateTime d;
            if (!string.IsNullOrEmpty(iso) && DateTime.TryParse(iso, out d)) { p.Value = d; p.Checked = true; }
            else { p.Value = DateTime.Today; p.Checked = false; }
        }

        void EditChanged()
        {
            if (loading) return;
            var b = Selected;
            if (b == null) return;
            b.Title = txtTitle.Text.Trim();
            b.Text = txtText.Text.Replace("\r\n", "\n").Trim();
            b.Duration = (int)numSeconds.Value;
            b.From = dtFrom.Checked ? dtFrom.Value.ToString("yyyy-MM-dd") : "";
            b.Until = dtUntil.Checked ? dtUntil.Value.ToString("yyyy-MM-dd") : "";
            bool wasDisabled = b.Disabled;
            b.Disabled = !chkEnabled.Checked;
            if (wasDisabled != b.Disabled) b.Thumb = MakeThumb(b);
            int idx = banners.IndexOf(b);
            var it = list.Items[idx];
            loading = true;
            string name = (idx + 1) + ".  " + (string.IsNullOrWhiteSpace(b.Title) ? "(no title)" : b.Title) + (b.Disabled ? "   [off]" : "") + (b.IsNew ? "   [new]" : "");
            it.Text = name;
            it.SubItems[1].Text = b.Duration > 0 ? b.Duration.ToString() : "default";
            it.SubItems[2].Text = (b.From != "" || b.Until != "") ? (Nice(b.From) + " → " + Nice(b.Until)) : "always";
            it.ForeColor = b.Disabled ? Color.Gray : list.ForeColor;
            if (wasDisabled != b.Disabled) { thumbs.Images[idx] = b.Thumb; list.Invalidate(); }
            loading = false;
            SetDirty(true);
        }

        void SetDirty(bool d)
        {
            dirty = d;
            btnPublish.Text = d ? "Publish to TV  ●" : "Publish to TV";
            btnPublish.BackColor = d ? Color.FromArgb(16, 137, 62) : Accent;
        }

        internal List<Banner> TestBanners => banners;
        internal void TestAdd(string file) => AddFiles(new[] { file });
        internal void TestTab(int i) => tabs.SelectedIndex = i;

        void PickFiles()
        {
            using (var dlg = new OpenFileDialog
            {
                Multiselect = true,
                Title = "Choose photos or videos for the TV",
                Filter = "Photos and videos|*.jpg;*.jpeg;*.png;*.webp;*.gif;*.bmp;*.mp4;*.webm;*.mkv;*.m4v;*.mov;*.3gp|All files|*.*"
            })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK) AddFiles(dlg.FileNames);
            }
        }

        void AddFiles(string[] files)
        {
            int added = 0;
            foreach (var f in files)
            {
                if (!Banner.IsMedia(f)) continue;
                var fi = new FileInfo(f);
                if (fi.Length > 95L * 1024 * 1024)
                {
                    MessageBox.Show(this, fi.Name + " is larger than 95 MB. Please use a shorter or smaller video.", "Too large");
                    continue;
                }
                var b = new Banner
                {
                    BaseName = Banner.Slug(Path.GetFileNameWithoutExtension(f)),
                    Ext = Path.GetExtension(f).ToLowerInvariant(),
                    LocalPath = f
                };
                if (!b.IsVideo) { try { b.ImageBytes = File.ReadAllBytes(f); } catch { } }
                if (b.IsVideo && fi.Length > 25L * 1024 * 1024)
                    MessageBox.Show(this, fi.Name + " is " + (fi.Length / 1048576) + " MB. It will work, but videos under 20 MB load faster on the TV.", "Large video");
                b.Thumb = MakeThumb(b);
                banners.Add(b);
                added++;
            }
            if (added == 0) return;
            RefreshList(banners.Count - 1);
            SetDirty(true);
            txtTitle.Focus();
            Status(added + " added. Type a title and text on the right, then click \"Publish to TV\".");
        }

        void RemoveSelected()
        {
            var b = Selected;
            if (b == null) return;
            if (MessageBox.Show(this, "Remove \"" + (string.IsNullOrEmpty(b.Title) ? "this banner" : b.Title) + "\"?\n(Tip: you can also just untick \"Show this banner\".)",
                    "Remove banner", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            int i = banners.IndexOf(b);
            banners.RemoveAt(i);
            RefreshList(Math.Min(i, banners.Count - 1));
            SetDirty(true);
        }

        void MoveSelected(int delta)
        {
            var b = Selected;
            if (b == null) return;
            int i = banners.IndexOf(b), j = i + delta;
            if (j < 0 || j >= banners.Count) return;
            banners.RemoveAt(i);
            banners.Insert(j, b);
            RefreshList(j);
            SetDirty(true);
        }

        // =====================================================================  settings

        void ShowSettings()
        {
            loadingSettings = true;
            numInterval.Value = Clamp((int)Math.Round(Json.Int(settings, "intervalSeconds", 180) / 60.0), 1, 240);
            numDuration.Value = Clamp(Json.Int(settings, "durationSeconds", 15), 3, 300);
            numWidth.Value = Clamp(Json.Int(settings, "widthPercent", 28), 10, 60);
            string pos = Json.Str(settings, "position", "bottom-right");
            cboPosition.SelectedItem = cboPosition.Items.Contains(pos) ? pos : "bottom-right";
            string hours = Json.Str(settings, "activeHours", "");
            var m = Regex.Match(hours, @"^\s*(\d{1,2}):(\d{2})\s*-\s*(\d{1,2}):(\d{2})\s*$");
            chkAllDay.Checked = !m.Success;
            dtStart.Value = DateTime.Today.AddHours(m.Success ? int.Parse(m.Groups[1].Value) : 8).AddMinutes(m.Success ? int.Parse(m.Groups[2].Value) : 0);
            dtEnd.Value = DateTime.Today.AddHours(m.Success ? int.Parse(m.Groups[3].Value) : 20).AddMinutes(m.Success ? int.Parse(m.Groups[4].Value) : 0);
            dtStart.Enabled = dtEnd.Enabled = !chkAllDay.Checked;
            var days = Json.Arr(settings, "activeDays").Select(o => Convert.ToString(o).ToLowerInvariant()).ToList();
            for (int i = 0; i < 7; i++) chkDays[i].Checked = days.Count == 0 || days.Any(d => d.StartsWith(DayKeys[i]));
            object mute;
            chkMute.Checked = !settings.TryGetValue("mute", out mute) || !(mute is bool) || (bool)mute;
            loadingSettings = false;
            settingsLoaded = true;
        }

        static int Clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(hi, v));

        void SettingsChanged()
        {
            if (loadingSettings) return;
            if (ReadSettingsFromUi()) SetDirty(true);
        }

        /// <summary>Copies the Timing & look controls into the settings. Returns true if anything changed.</summary>
        bool ReadSettingsFromUi()
        {
            if (loadingSettings || !settingsLoaded || numWidth == null) return false;
            string before = Json.Pretty(settings);
            // Reading .Value also commits a number that was typed but not yet confirmed.
            settings["intervalSeconds"] = (int)numInterval.Value * 60;
            settings["durationSeconds"] = (int)numDuration.Value;
            settings["widthPercent"] = (int)numWidth.Value;
            settings["position"] = (string)cboPosition.SelectedItem ?? "bottom-right";
            settings["activeHours"] = chkAllDay.Checked ? "" : dtStart.Value.ToString("HH:mm") + "-" + dtEnd.Value.ToString("HH:mm");
            var days = new List<string>();
            for (int i = 0; i < 7; i++) if (chkDays[i].Checked) days.Add(DayKeys[i]);
            settings["activeDays"] = days.Count == 7 ? new List<string>() : days;
            settings["mute"] = chkMute.Checked;
            return Json.Pretty(settings) != before;
        }

        // =====================================================================  publish

        async Task Publish()
        {
            if (busy) return;
            ValidateChildren();
            ReadSettingsFromUi();
            if (cfg.IsLocal) { await PublishLocal(); return; }
            if (string.IsNullOrEmpty(cfg.Token))
            {
                if (MessageBox.Show(this, "To publish, approve this computer on GitHub once.\n\nA short code will be copied for you and GitHub will open – paste the code and click Authorize.\n\nContinue?",
                        "Publish", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
                if (!await ConnectGitHub(false)) return;
            }
            if (banners.Count == 0 && MessageBox.Show(this, "There are no banners. Publish an empty list?", "Publish", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            SetBusy(true);
            var started = DateTime.UtcNow;
            try
            {
                var api = Api();
                Status("Preparing…");
                var head = await api.GetHead();
                var existing = (await api.Tree(head.TreeSha))
                    .Where(e => e.Type == "blob" && e.Path.StartsWith("banners/") && e.Path.IndexOf('/', 8) < 0).ToList();

                var blobs = new Dictionary<string, string>();
                var texts = new Dictionary<string, string>();
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < banners.Count; i++)
                {
                    var b = banners[i];
                    string baseName = Banner.Slug(b.BaseName);
                    string name = (i + 1).ToString("00") + "-" + baseName;
                    int n = 2;
                    while (used.Contains(name)) name = (i + 1).ToString("00") + "-" + baseName + "-" + n++;
                    used.Add(name);
                    if (b.Disabled) name = "_" + name;
                    string sha = b.MediaSha;
                    if (sha == null)
                    {
                        Status("Uploading " + Path.GetFileName(b.LocalPath) + " (" + (new FileInfo(b.LocalPath).Length / 1024) + " KB)…");
                        var bytes = await Task.Run(() => File.ReadAllBytes(b.LocalPath));
                        sha = await api.CreateBlob(bytes);
                        b.MediaSha = sha;
                    }
                    blobs["banners/" + name + b.Ext.ToLowerInvariant()] = sha;
                    string cap = b.BuildCaption();
                    if (cap.Trim().Length > 0) texts["banners/" + name + ".txt"] = cap;
                }
                if (settings.Count > 0) texts["banners/settings.json"] = Json.Pretty(settings);
                foreach (var e in existing)
                {
                    bool ours = Banner.IsMedia(e.Path) || e.Path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
                    if (ours && !blobs.ContainsKey(e.Path) && !texts.ContainsKey(e.Path)) blobs[e.Path] = null;
                }
                Status("Saving…");
                string commit = await api.Commit(head, blobs, texts, "Update banners from TV Banners Manager (" + DateTime.Now.ToString("dd/MM HH:mm") + ")");
                foreach (var b in banners) b.LocalPath = null;
                SetDirty(false);
                RefreshList(list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : 0);
                if (commit == null) { Status("Nothing changed – the TV already has these banners."); return; }
                Status("Published ✔  (size " + Json.Int(settings, "widthPercent", 28) + "%, every " + (Json.Int(settings, "intervalSeconds", 180) / 60) + " min)  The TV will update within about 2 minutes.");
                var __ = PushToTvWhenReady(started);
            }
            catch (Exception ex)
            {
                Status("Publish failed: " + ex.Message);
                MessageBox.Show(this, "Publish failed:\n" + ex.Message, "Publish", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { SetBusy(false); }
        }

        /// <summary>Waits until GitHub Pages serves the new playlist, then tells the TV to reload right away.</summary>
        async Task PushToTvWhenReady(DateTime publishedUtc)
        {
            try
            {
                var until = DateTime.UtcNow.AddMinutes(6);
                bool live = false;
                while (DateTime.UtcNow < until)
                {
                    await Task.Delay(10000);
                    try
                    {
                        string json = await Net.Client.GetStringAsync(cfg.PagesUrl + "playlist.json?t=" + DateTime.UtcNow.Ticks);
                        DateTime gen;
                        if (DateTime.TryParse(Json.Str(Json.Parse(json), "generated"), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out gen)
                            && gen > publishedUtc.AddSeconds(-30)) { live = true; break; }
                    }
                    catch { }
                }
                if (!live) { Status("Published. GitHub is still processing – the TV will pick it up on its next check."); return; }
                Status("New banners are online ✔");
                if (string.IsNullOrEmpty(cfg.TvIp) || !File.Exists(Adb.AdbExe)) return;
                var adb = new Adb(new Progress<string>(Log));
                var c = await adb.Run("connect " + cfg.TvIp + ":5555", 15);
                var st = await adb.Run("-s " + cfg.TvIp + ":5555 get-state", 10);
                if (!st.Out.Trim().EndsWith("device")) return;
                await adb.SetFeed(cfg.TvIp, cfg.PagesUrl + "playlist.json");
                Log("Told the TV to download the new banners.");
                await Task.Delay(25000);
                await adb.Command(cfg.TvIp, "show_now");
                Status("New banners are online ✔ and the TV was refreshed.");
            }
            catch { }
        }

        // =====================================================================  TV box

        string CurrentIp()
        {
            string ip = (cboIp.Text ?? "").Trim();
            var m = Regex.Match(ip, @"\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}");
            return m.Success ? m.Value : "";
        }

        async Task FindTv()
        {
            SetBusy(true);
            try
            {
                var found = await Adb.ScanNetwork(new Progress<string>(Log));
                if (found.Count == 0)
                {
                    Log("No TV box found. On the TV: Developer options → USB debugging must be ON, and the box must be on the same network.");
                    Log("You can also type the address by hand (TV: Settings → Network & Internet → your network → IP address).");
                    return;
                }
                cboIp.Items.Clear();
                foreach (var f in found) cboIp.Items.Add(f);
                cboIp.SelectedIndex = 0;
                cfg.TvIp = found[0]; cfg.Save();
                Log("Found: " + string.Join(", ", found) + (found.Count > 1 ? "  (more than one – pick the right one in the list)" : ""));
            }
            catch (Exception ex) { Log("Search failed: " + ex.Message); }
            finally { SetBusy(false); }
        }

        Adb NewAdb() => new Adb(new Progress<string>(Log));

        async Task<Adb> ConnectTv()
        {
            string ip = CurrentIp();
            if (ip == "") { Log("First click \"Find TV box\" (or type the TV's IP address)."); return null; }
            cfg.TvIp = ip; cfg.Save();
            var adb = NewAdb();
            bool ok = await adb.Connect(ip, () => BeginInvoke(new Action(() =>
            {
                Activate();
                MessageBox.Show(this, "Look at the TV now:\n\n\"Allow USB debugging?\"\n\nTick \"Always allow from this computer\" and press OK.\n\n(Then click OK here.)",
                    "Approve on the TV", MessageBoxButtons.OK, MessageBoxIcon.Information);
            })));
            return ok ? adb : null;
        }

        async Task InstallOnTv()
        {
            tabs.SelectedIndex = 2;
            SetBusy(true);
            try
            {
                var adb = await ConnectTv();
                if (adb == null) return;
                string model = await adb.Model(cfg.TvIp);
                if (model != "") Log("TV box model: " + model);
                if (cfg.IsLocal)
                {
                    await SendToTv(adb, true);
                    MessageBox.Show(this, "The TV app is installed and shows only this place's banners.\n\nFrom now on just add banners in the Banners tab and click \"Publish to TV\".",
                        "Done", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else if (await adb.InstallApp(cfg.TvIp, cfg.ApkUrl, cfg.PagesUrl + "playlist.json"))
                {
                    Log("✔ All done. A banner will appear on the TV in a few seconds, then every few minutes.");
                    await Task.Delay(8000);
                    await adb.Command(cfg.TvIp, "show_now");
                    MessageBox.Show(this, "The TV app is installed and running.\n\nFrom now on just add banners in the Banners tab and click \"Publish to TV\".",
                        "Done", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else Log("✘ Install did not finish – see the messages above.");
            }
            catch (Exception ex) { Log("Error: " + ex.Message); }
            finally { SetBusy(false); }
        }

        async Task TvCommand(string extra, string done)
        {
            SetBusy(true);
            try
            {
                var adb = await ConnectTv();
                if (adb == null) return;
                if (!await adb.IsInstalled(cfg.TvIp)) { Log("The app is not installed yet – click \"Install / update app on TV\"."); return; }
                await adb.Command(cfg.TvIp, extra);
                Log(done + " (Press HOME on the remote to see it over the home screen.)");
            }
            catch (Exception ex) { Log("Error: " + ex.Message); }
            finally { SetBusy(false); }
        }

        async Task CheckTv()
        {
            SetBusy(true);
            try
            {
                var adb = await ConnectTv();
                if (adb == null) return;
                Log("Model: " + await adb.Model(cfg.TvIp));
                bool inst = await adb.IsInstalled(cfg.TvIp);
                Log("TV Banners app installed: " + (inst ? "yes" : "no"));
                if (inst)
                {
                    var r = await adb.Run("-s " + cfg.TvIp + ":5555 shell appops get " + Adb.Package + " SYSTEM_ALERT_WINDOW", 20);
                    Log("Show-over-other-apps permission: " + r.Out);
                }
            }
            catch (Exception ex) { Log("Error: " + ex.Message); }
            finally { SetBusy(false); }
        }
    }

    // =========================================================================  small dialogs

    /// <summary>Shown once after updating from a version in which all computers shared one list. Yes = own list, No = online list.</summary>
    static class ChooseListDialog
    {
        public static Form Build(string repo)
        {
            var f = new Form
            {
                Text = Installer.AppName, Font = new Font("Segoe UI", 10f), ClientSize = new Size(560, 300), FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent
            };
            var lbl = new Label { Text = "Which banners belong on this computer?", Font = new Font("Segoe UI Semibold", 13f), Dock = DockStyle.Top, Height = 54, Padding = new Padding(16, 16, 16, 0) };
            var own = new Button
            {
                Text = "A new, separate list for this place\nStarts empty. Not connected to any other computer.",
                DialogResult = DialogResult.Yes, Bounds = new Rectangle(20, 64, 520, 90), BackColor = Color.FromArgb(0, 120, 212), ForeColor = Color.White, FlatStyle = FlatStyle.Flat
            };
            var online = new Button
            {
                Text = "The existing online list (" + repo + ")\nOnly for its owner. Needs GitHub sign-in.",
                DialogResult = DialogResult.No, Bounds = new Rectangle(20, 166, 520, 74)
            };
            var note = new Label { Text = "Nothing is deleted. You can change this later under Timing && look → Advanced.", ForeColor = Color.DimGray, Bounds = new Rectangle(20, 254, 520, 30) };
            f.Controls.AddRange(new Control[] { own, online, note, lbl });
            f.AcceptButton = own;
            return f;
        }

        public static DialogResult Ask(IWin32Window owner, string repo)
        {
            using (var f = Build(repo)) return f.ShowDialog(owner);
        }
    }

    class DeviceCodeDialog : Form
    {
        public string PastedToken;

        public DeviceCodeDialog(string code, string uri)
        {
            Text = "Connect GitHub";
            Font = new Font("Segoe UI", 10f);
            Size = new Size(520, 330);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            var lbl = new Label
            {
                Text = "A GitHub page opened in your browser.\nPaste this code there (it is already copied), then click \"Authorize\":",
                Dock = DockStyle.Top, Height = 60, Padding = new Padding(16, 12, 16, 0)
            };
            var big = new TextBox
            {
                Text = code, ReadOnly = true, Font = new Font("Consolas", 26f, FontStyle.Bold),
                TextAlign = HorizontalAlignment.Center, Dock = DockStyle.Top, BorderStyle = BorderStyle.None, BackColor = SystemColors.Control
            };
            var wait = new Label { Text = "Waiting for GitHub…  this window closes by itself.", Dock = DockStyle.Top, Height = 40, ForeColor = Color.DimGray, TextAlign = ContentAlignment.MiddleCenter };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 50, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10) };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var reopen = new Button { Text = "Open the page again", AutoSize = true };
            reopen.Click += (s, e) => { try { Clipboard.SetText(code); Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { } };
            var paste = new Button { Text = "Use a token instead…", AutoSize = true };
            paste.Click += (s, e) => { var t = TokenPrompt.Ask(this); if (!string.IsNullOrEmpty(t)) { PastedToken = t; Close(); } };
            flow.Controls.AddRange(new Control[] { cancel, reopen, paste });
            Controls.Add(wait);
            Controls.Add(big);
            Controls.Add(lbl);
            Controls.Add(flow);
            CancelButton = cancel;
        }
    }

    static class TokenPrompt
    {
        public static string Ask(IWin32Window owner)
        {
            using (var f = new Form
            {
                Text = "GitHub token", Font = new Font("Segoe UI", 10f), Size = new Size(560, 260),
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent
            })
            {
                var lbl = new Label
                {
                    Dock = DockStyle.Top, Height = 90, Padding = new Padding(14, 12, 14, 0),
                    Text = "1. Click \"Create token\" – GitHub opens with everything filled in.\n" +
                           "2. Set Expiration to \"No expiration\", scroll down, click \"Generate token\".\n" +
                           "3. Copy the token (starts with ghp_) and paste it below."
                };
                var tb = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true, Margin = new Padding(14) };
                var holder = new Panel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(14, 4, 14, 4) };
                holder.Controls.Add(tb);
                var flow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 50, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10) };
                var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
                var create = new Button { Text = "Create token", AutoSize = true };
                create.Click += (s, e) =>
                {
                    try { Process.Start(new ProcessStartInfo("https://github.com/settings/tokens/new?scopes=public_repo&description=TV%20Banners%20Manager") { UseShellExecute = true }); } catch { }
                };
                flow.Controls.AddRange(new Control[] { ok, cancel, create });
                f.Controls.Add(holder);
                f.Controls.Add(lbl);
                f.Controls.Add(flow);
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                return f.ShowDialog(owner) == DialogResult.OK ? tb.Text.Trim() : null;
            }
        }
    }
}
