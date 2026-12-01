using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace RdpPanel
{
    // one setting on the Settings page: a title, a short explanation and the control on the right
    class SettingRow
    {
        public string Category = "";
        public string Title = "";
        public string Description = "";
        public string Hay = "";           // what the search looks in
        public bool Advanced;
        public bool Visible;
        public Panel Panel;
        public Control Control;
        public Control Extra;             // for example the Show button next to a secret
        public int ControlWidth = 220;
        public Label LblTitle, LblDesc, LblError;
        public Action Refresh;
    }

    // the row with a thin line below it
    class SettingRowPanel : Panel
    {
        public SettingRowPanel()
        {
            DoubleBuffered = true;
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Color.FromArgb(70, Theme.Line.R, Theme.Line.G, Theme.Line.B)))
                e.Graphics.DrawLine(pen, 18, Height - 1, Width - 18, Height - 1);
        }
    }

    // choose which quick buttons are in the bar at the bottom
    class FavPickerDialog : Form
    {
        readonly MainForm main;
        readonly CheckedListBox clb = new CheckedListBox { CheckOnClick = true, BorderStyle = BorderStyle.None, IntegralHeight = false };

        public FavPickerDialog(MainForm main)
        {
            this.main = main;
            UI.Init(this, "Quick buttons", 440, 520);
            UI.Lbl(this, "Tick the buttons you want in the bar above the status line.", 16, 14, 400, true);
            clb.BackColor = Theme.Raised;
            clb.ForeColor = Theme.Fg;
            clb.Font = Theme.UI(10f);
            clb.SetBounds(16, 44, 400, 380);
            var on = (main.Cfg.FavActions ?? "").Split(',').Select(x => x.Trim()).ToList();
            foreach (var d in MainForm.FavDefs) clb.Items.Add(d[1], on.Contains(d[0]));
            Controls.Add(clb);
            var ok = UI.Btn(this, "Save", 200, 440, 100, true);
            var cancel = UI.Btn(this, "Cancel", 310, 440, 106, false);
            ok.Click += (s, e) =>
            {
                var l = new List<string>();
                for (int i = 0; i < MainForm.FavDefs.Length; i++) if (clb.GetItemChecked(i)) l.Add(MainForm.FavDefs[i][0]);
                main.Cfg.FavActions = string.Join(",", l);
                main.Cfg.Save();
                main.RebuildFavBar();
                DialogResult = DialogResult.OK;
            };
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; };
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }

    // the Settings page: categories on the left, search, simple or advanced, and every change is saved at once
    class SettingsPage : Panel
    {
        readonly MainForm main;
        readonly List<SettingRow> rows = new List<SettingRow>();
        readonly List<Action> live = new List<Action>();   // lines that follow the state (bot status ...)
        readonly Dictionary<string, RoundedPanel> cards = new Dictionary<string, RoundedPanel>();
        readonly string[] categories = { "General", "Notifications", "Discord", "Performance", "Updates", "Backup & data" };
        readonly string[] icons = { "⚙", "🔔", "💬", "⚡", "⟳", "💾" };
        readonly ListBox lstCat = new ListBox { BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 44, IntegralHeight = false };
        readonly TextBox txtSearch = new TextBox();
        readonly ToggleSwitch swAdv = new ToggleSwitch();
        readonly Panel content = new Panel { AutoScroll = true };
        readonly Label lblTitle = new Label();
        readonly Label lblNone = new Label();
        readonly System.Windows.Forms.Timer saveTimer = new System.Windows.Forms.Timer { Interval = 500 };
        readonly System.Windows.Forms.Timer statusTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        string selected = "General";
        bool loading;
        string lastBotState = "";
        DateTime lastBotChange = DateTime.Now;
        string reportMsg = "";
        string updateMsg = "";
        string memoryMsg = "";

        AppConfig Cfg { get { return main.Cfg; } }

        public SettingsPage(MainForm main)
        {
            this.main = main;
            Dock = DockStyle.Fill;
            BackColor = Theme.Bg;

            // ---- left: search, categories, simple/advanced
            var left = new Panel { Dock = DockStyle.Left, Width = 250, BackColor = Theme.Bg, Padding = new Padding(16, 16, 8, 8) };
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 64, BackColor = Theme.Bg };
            swAdv.Location = new Point(20, 20);
            bottom.Controls.Add(swAdv);
            bottom.Controls.Add(new Label { Text = "Show advanced settings", ForeColor = Theme.Fg, AutoSize = true, Location = new Point(72, 23), BackColor = Color.Transparent });
            lstCat.BackColor = Theme.Bg;
            lstCat.ForeColor = Theme.Fg;
            lstCat.Dock = DockStyle.Fill;
            foreach (var c in categories) lstCat.Items.Add(c);
            lstCat.SelectedIndex = 0;
            lstCat.DrawItem += DrawCategory;
            lstCat.SelectedIndexChanged += (s, e) =>
            {
                if (lstCat.SelectedIndex < 0) return;
                selected = categories[lstCat.SelectedIndex];
                if (txtSearch.Text.Length > 0) txtSearch.Text = ""; else ApplyFilter();
            };
            var searchHost = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = Theme.Bg };
            Theme.StyleInput(txtSearch);
            txtSearch.SetBounds(8, 12, 210, 24);
            txtSearch.HandleCreated += (s, e) => NativeCue.Set(txtSearch, "Find a setting…");
            txtSearch.TextChanged += (s, e) => { lstCat.Invalidate(); ApplyFilter(); };
            searchHost.Controls.Add(txtSearch);
            left.Controls.Add(lstCat);
            left.Controls.Add(searchHost);
            left.Controls.Add(bottom);

            // ---- right: title and the rows
            var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            var header = new Panel { Dock = DockStyle.Top, Height = 78, BackColor = Theme.Bg };
            lblTitle.Font = Theme.UI(15f, FontStyle.Bold);
            lblTitle.ForeColor = Theme.Fg;
            lblTitle.AutoSize = true;
            lblTitle.Location = new Point(20, 18);
            lblTitle.BackColor = Color.Transparent;
            header.Controls.Add(lblTitle);
            header.Controls.Add(new Label { Text = "Every change is saved at once.", ForeColor = Theme.FgMuted, AutoSize = true, Location = new Point(22, 50), BackColor = Color.Transparent });
            content.Dock = DockStyle.Fill;
            content.BackColor = Theme.Bg;
            lblNone.Text = "No settings found. Try another word, or switch on 'Show advanced settings'.";
            lblNone.ForeColor = Theme.FgMuted;
            lblNone.AutoSize = true;
            lblNone.Location = new Point(24, 20);
            lblNone.Visible = false;
            content.Controls.Add(lblNone);
            right.Controls.Add(content);
            right.Controls.Add(header);

            Controls.Add(right);
            Controls.Add(left);

            BuildRows();

            swAdv.CheckedChanged += (s, e) =>
            {
                if (loading) return;
                Cfg.SettingsAdvanced = swAdv.Checked;
                Changed();
                ApplyFilter();
            };
            content.Resize += (s, e) => Relayout();
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); Cfg.Save(); };
            statusTimer.Tick += (s, e) => { if (Visible && !IsDisposed) foreach (var a in live) a(); };
            statusTimer.Start();
            Load();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { saveTimer.Dispose(); statusTimer.Dispose(); }
            base.Dispose(disposing);
        }

        void DrawCategory(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var g = e.Graphics;
            using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, e.Bounds);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(e.Bounds.X + 4, e.Bounds.Y + 3, e.Bounds.Width - 12, e.Bounds.Height - 6);
            bool sel = e.Index == lstCat.SelectedIndex && txtSearch.Text.Length == 0;
            if (sel)
                using (var path = Rounded.Path(r, 10))
                using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, path);
            var tr = new Rectangle(r.X + 14, r.Y, r.Width - 14, r.Height);
            TextRenderer.DrawText(g, icons[e.Index] + "   " + categories[e.Index], Theme.UI(10.5f), tr, sel ? Color.White : Theme.Fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        }

        // ---------- saving ----------

        void Changed()
        {
            saveTimer.Stop();
            saveTimer.Start();
        }

        // ---------- building rows ----------

        RoundedPanel Card(string cat)
        {
            RoundedPanel card;
            if (cards.TryGetValue(cat, out card)) return card;
            card = new RoundedPanel { Radius = 14 };
            card.Controls.Add(new Label { Text = cat.ToUpperInvariant(), Font = Theme.UI(8.5f, FontStyle.Bold), ForeColor = Theme.FgMuted, AutoSize = true, Location = new Point(20, 14), BackColor = Color.Transparent });
            cards[cat] = card;
            content.Controls.Add(card);
            return card;
        }

        SettingRow AddRow(string cat, string title, string desc, bool adv, Control ctl, int ctlWidth, Action refresh, string keywords, Control extra = null, int extraWidth = 0)
        {
            var row = new SettingRow
            {
                Category = cat, Title = title, Description = desc, Advanced = adv, Control = ctl, Extra = extra,
                ControlWidth = ctlWidth + (extra != null ? extraWidth + 8 : 0), Refresh = refresh,
                Hay = (title + " " + desc + " " + keywords + " " + cat).ToLowerInvariant()
            };
            var p = new SettingRowPanel();
            row.Panel = p;
            row.LblTitle = new Label { Text = title, Font = Theme.UI(10f, FontStyle.Bold), ForeColor = Theme.Fg, BackColor = Color.Transparent, AutoSize = false, AutoEllipsis = true };
            row.LblDesc = new Label { Text = desc, Font = Theme.UI(9f), ForeColor = Theme.FgMuted, BackColor = Color.Transparent, AutoSize = false };
            row.LblError = new Label { Font = Theme.UI(8.5f), ForeColor = Theme.Bad, BackColor = Color.Transparent, AutoSize = false, Visible = false };
            p.Controls.Add(row.LblTitle);
            p.Controls.Add(row.LblDesc);
            p.Controls.Add(row.LblError);
            if (ctl != null)
            {
                if (ctl is TextBox || ctl is ComboBox || ctl is DateTimePicker) Theme.StyleInput(ctl);
                p.Controls.Add(ctl);
            }
            if (extra != null) p.Controls.Add(extra);
            Card(cat).Controls.Add(p);
            rows.Add(row);
            return row;
        }

        SettingRow Toggle(string cat, string title, string desc, Func<bool> get, Action<bool> set, bool adv = false, string kw = "")
        {
            var sw = new ToggleSwitch();
            var row = AddRow(cat, title, desc, adv, sw, 46, () => { loading = true; sw.Checked = get(); loading = false; }, kw);
            sw.CheckedChanged += (s, e) => { if (loading) return; set(sw.Checked); Changed(); };
            return row;
        }

        SettingRow Number(string cat, string title, string desc, Func<int> get, Action<int> set, int min, int max, bool adv = false, string kw = "")
        {
            var nb = new NumBox { Minimum = min, Maximum = max, ThousandsSeparator = false };
            var row = AddRow(cat, title, desc, adv, nb, 100, () => { loading = true; nb.Value = Math.Max(min, Math.Min(max, get())); loading = false; }, kw);
            nb.ValueChanged += (s, e) => { if (loading) return; set((int)nb.Value); Changed(); };
            return row;
        }

        SettingRow Choice(string cat, string title, string desc, string[] items, Func<int> get, Action<int> set, bool adv = false, string kw = "", int width = 280)
        {
            var cb = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList };
            cb.Items.AddRange(items);
            var row = AddRow(cat, title, desc, adv, cb, width, () => { loading = true; cb.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, get())); loading = false; }, kw);
            cb.SelectedIndexChanged += (s, e) => { if (loading || cb.SelectedIndex < 0) return; set(cb.SelectedIndex); Changed(); };
            return row;
        }

        SettingRow TimeRow(string cat, string title, string desc, Func<string> get, Action<string> set, bool adv = false, string kw = "")
        {
            var dtp = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true };
            var row = AddRow(cat, title, desc, adv, dtp, 90, () =>
            {
                TimeSpan t;
                if (!TimeSpan.TryParse(get(), CultureInfo.InvariantCulture, out t)) t = new TimeSpan(8, 0, 0);
                loading = true; dtp.Value = DateTime.Today.Add(t); loading = false;
            }, kw);
            dtp.ValueChanged += (s, e) => { if (loading) return; set(dtp.Value.ToString("HH:mm", CultureInfo.InvariantCulture)); Changed(); };
            return row;
        }

        // a text field; the value is saved when you leave the field or press Enter (and only when it is valid)
        SettingRow TextRow(string cat, string title, string desc, Func<string> get, Action<string> set, bool secret = false, Func<string, string> validate = null, bool adv = false, string kw = "", int width = 320)
        {
            var tb = new TextBox { UseSystemPasswordChar = secret };
            Button show = null;
            if (secret)
            {
                show = Theme.MakeButton("Show");
                show.AutoSize = false;
                show.Size = new Size(64, 30);
                show.Click += (s, e) => { tb.UseSystemPasswordChar = !tb.UseSystemPasswordChar; show.Text = tb.UseSystemPasswordChar ? "Show" : "Hide"; };
            }
            SettingRow row = null;
            row = AddRow(cat, title, desc, adv, tb, width, () => { loading = true; tb.Text = get() ?? ""; row.LblError.Visible = false; loading = false; }, kw, show, 64);
            Action commit = () =>
            {
                if (loading) return;
                string v = tb.Text.Trim();
                string err = validate == null ? null : validate(v);
                row.LblError.Text = err ?? "";
                row.LblError.Visible = err != null;
                if (err != null) return;
                if (v == (get() ?? "")) return;
                set(v);
                Changed();
            };
            tb.Leave += (s, e) => commit();
            tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { commit(); e.SuppressKeyPress = true; } };
            return row;
        }

        SettingRow ActionRow(string cat, string title, string desc, string button, Action<Button> click, bool adv = false, string kw = "")
        {
            var b = Theme.MakeButton(button);
            b.AutoSize = false;
            b.Size = new Size(200, 32);
            b.Click += (s, e) => click(b);
            return AddRow(cat, title, desc, adv, b, 200, null, kw);
        }

        // a line that only shows something (a status)
        SettingRow InfoRow(string cat, string title, string desc, Func<string> text, bool adv = false, string kw = "")
        {
            var l = new Label { ForeColor = Theme.FgMuted, BackColor = Color.Transparent, AutoSize = false, TextAlign = ContentAlignment.MiddleRight, Height = 30 };
            Action refresh = () => { l.Text = text(); };
            var row = AddRow(cat, title, desc, adv, l, 330, refresh, kw);
            live.Add(refresh);
            return row;
        }

        static string DigitsOnly(string v, string what)
        {
            return v.Length == 0 || v.All(char.IsDigit) ? null : what + " consists of digits only.";
        }

        void BuildRows()
        {
            // ================= General
            Toggle("General", "Start with Windows", "Starts the panel when you log in and connects the sessions that have 'connect automatically' on.",
                () => StartupHelper.IsEnabled(),
                v =>
                {
                    Cfg.StartWithWindows = v;
                    if (!StartupHelper.Set(v)) MessageBox.Show(main, "Setting up automatic start with Windows failed.", "Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }, false, "autostart startup boot");
            Toggle("General", "Start minimised", "Only when Windows starts the panel: it starts in the tray and not as a window.",
                () => Cfg.StartMinimized, v => Cfg.StartMinimized = v, true, "tray");
            Toggle("General", "Background mode", "The minimise button hides the panel but keeps it working. Open it again from the tray icon.",
                () => Cfg.BackgroundMode, v => Cfg.BackgroundMode = v, false, "tray hide minimize");
            SettingRow rLight = null;
            rLight = Toggle("General", "Light theme", "A light look instead of the dark one. The panel restarts to apply it.",
                () => Cfg.LightTheme,
                v =>
                {
                    if (MessageBox.Show(main, "The panel restarts to apply the theme. Continue?", "Settings", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { rLight.Refresh(); return; }
                    Cfg.LightTheme = v;
                    Cfg.Save();
                    main.RestartForTheme();
                }, false, "dark theme colors");
            TextRow("General", "Your name", "Used in the greeting at the top of the overview.", () => Cfg.UserName, v => Cfg.UserName = v, false, null, false, "welcome greeting hello", 240);
            SettingRow rAccent = null;
            rAccent = Choice("General", "Accent color", "The color of buttons and highlights. The panel restarts to apply it.",
                new[] { "Blue", "Violet", "Green", "Orange", "Pink", "Teal" },
                () => Math.Max(0, Array.IndexOf(Theme.AccentNames, (Cfg.AccentName ?? "blue").ToLowerInvariant())),
                v =>
                {
                    if (MessageBox.Show(main, "The panel restarts to apply the color. Continue?", "Settings", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { rAccent.Refresh(); return; }
                    Cfg.AccentName = Theme.AccentNames[Math.Max(0, Math.Min(Theme.AccentNames.Length - 1, v))];
                    Cfg.Save();
                    main.RestartForTheme();
                }, false, "colour theme style", 200);
            Toggle("General", "Show FPS in the tiles", "Shows how often the picture of a session changes. It is also used to find frozen sessions.",
                () => Cfg.ShowFps, v => Cfg.ShowFps = v, true, "fps frames");
            ActionRow("General", "Quick buttons", "Choose the buttons in the bar at the bottom of the panel.", "Choose…", b => { using (var d = new FavPickerDialog(main)) d.ShowDialog(main); }, false, "favorites bar actions");

            // ================= Notifications
            Toggle("Notifications", "Sound on a notification", "Plays a sound when a session drops or has a problem. The switch 'Sound' at the bottom turns all sound off.",
                () => Cfg.AlertSound, v => { Cfg.AlertSound = v; main.SetSound(v); }, false, "beep audio");
            Number("Notifications", "Warn when a session has been gone for more than (seconds)", "A short interruption does not give a warning.",
                () => Cfg.AlertAfterSeconds, v => Cfg.AlertAfterSeconds = v, 10, 3600, false, "drop delay");
            Number("Notifications", "Warn at CPU usage from (%)", "A warning when the CPU of a PC is above this value (a session can have its own value).",
                () => Cfg.CpuWarn, v => Cfg.CpuWarn = v, 30, 100, false, "processor");
            Number("Notifications", "Warn at RAM usage from (%)", "A warning when the memory of a PC is above this value.",
                () => Cfg.RamWarn, v => Cfg.RamWarn = v, 30, 100, false, "memory");
            Number("Notifications", "Warn when less than this much memory is free (MB)", "0 = off.",
                () => Cfg.MinFreeMb, v => Cfg.MinFreeMb = v, 0, 64000, true, "ram low");
            Toggle("Notifications", "Save a screenshot when a session drops", "A picture of the panel is saved on this PC, so you can see what happened.",
                () => Cfg.ScreenshotOnDrop, v => Cfg.ScreenshotOnDrop = v, false, "picture");
            ActionRow("Notifications", "Test screenshot", "Makes a screenshot now, to check that it works.", "Test", b => main.TestScreenshot(), true);

            // ================= Discord
            TextRow("Discord", "Webhook link", "The link from your channel settings (Integrations, Webhooks). The panel sends its messages to it.",
                () => Cfg.WebhookUrl, v => Cfg.WebhookUrl = v, true,
                v => v.Length == 0 || Discord.IsValid(v) ? null : "This is not a valid Discord webhook link. It starts with https://discord.com/api/webhooks/", false, "url");
            ActionRow("Discord", "Test the webhook", "Sends a short message to the webhook.", "Send test", async b =>
            {
                string url = Cfg.WebhookUrl;
                if (!Discord.IsValid(url)) { MessageBox.Show(main, "There is no valid webhook link yet.", "Discord", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                b.Enabled = false;
                string err = await Discord.SendAsync(url, "✅ Test from RDP Panel – the webhook works.", null);
                b.Enabled = true;
                MessageBox.Show(main, err == null ? "Test sent. Check your Discord channel." : "Failed: " + err, "Discord");
            });
            Toggle("Discord", "Send a screenshot when a session drops", "When a session drops, a picture is sent to Discord.",
                () => Cfg.DiscordOnDrop, v => Cfg.DiscordOnDrop = v);
            Toggle("Discord", "Also send warnings as text", "Every warning is also sent to Discord as a message.",
                () => Cfg.DiscordAlerts, v => Cfg.DiscordAlerts = v);
            Number("Discord", "Send an overview with pictures every (minutes)", "0 = off.",
                () => Cfg.DiscordIntervalMin, v => Cfg.DiscordIntervalMin = v, 0, 1440);
            Choice("Discord", "Which picture is sent", "With an overview or a drop: the whole panel in one picture, or one picture per session.",
                new[] { "The whole panel", "A picture per session" }, () => Cfg.DiscordShotMode == 1 ? 1 : 0, v => Cfg.DiscordShotMode = v == 1 ? 1 : 0, true);
            Toggle("Discord", "Discord bot", "Turns the bot on: you can use commands like /overview and press the buttons in Discord.",
                () => Cfg.BotEnabled, v => { Cfg.BotEnabled = v; main.ApplyBotSettings(); }, false, "commands");
            TextRow("Discord", "Bot token", "The secret code of your bot (discord.com/developers, Bot, Reset Token). Keep it private.",
                () => Cfg.BotToken, v => { Cfg.BotToken = v; main.ApplyBotSettings(); }, true, null, false, "secret");
            TextRow("Discord", "Channel ID", "Notifications with buttons appear here and commands only work here. Empty = everywhere.",
                () => Cfg.BotChannelId, v => { Cfg.BotChannelId = v; main.ApplyBotSettings(); }, false, v => DigitsOnly(v, "The channel ID"), true, "bot", 260);
            TextRow("Discord", "Allowed users", "Discord user IDs, separated by commas. Empty = everyone in the channel may use the bot.",
                () => Cfg.BotAllowedUsers, v => { Cfg.BotAllowedUsers = v; main.ApplyBotSettings(); }, false,
                v => v.Length == 0 || v.All(ch => char.IsDigit(ch) || ch == ',' || ch == ';' || ch == ' ') ? null : "User IDs consist of digits only, separated by commas.", true, "bot users", 260);
            InfoRow("Discord", "Bot status", "Whether the bot is connected.", () =>
            {
                string st = main.BotState;
                if (st != lastBotState) { lastBotState = st; lastBotChange = DateTime.Now; }
                return st + "  (since " + lastBotChange.ToString("HH:mm") + ")";
            }, false, "bot connected");
            Toggle("Discord", "Pause all automatic messages", "For maintenance: no automatic messages until you switch it off again.",
                () => Cfg.DiscordPaused, v => Cfg.DiscordPaused = v);
            Toggle("Discord", "Quiet hours", "Fewer messages in a time window (for example at night).",
                () => Cfg.QuietHoursOn, v => Cfg.QuietHoursOn = v);
            TimeRow("Discord", "Quiet hours start", "", () => Cfg.QuietFrom, v => Cfg.QuietFrom = v, true, "from night");
            TimeRow("Discord", "Quiet hours end", "", () => Cfg.QuietTo, v => Cfg.QuietTo = v, true, "until morning");
            Choice("Discord", "During quiet hours", "", new[] { "Send no messages", "Only drops and PCs that stop responding" },
                () => Cfg.QuietMode == 1 ? 1 : 0, v => Cfg.QuietMode = v == 1 ? 1 : 0, true, "night");
            Number("Discord", "Maximum messages per hour", "Above this the messages wait and you get one summary. 0 = no limit.",
                () => Cfg.MaxMsgsPerHour, v => Cfg.MaxMsgsPerHour = v, 0, 500, true, "limit spam");
            Toggle("Discord", "Daily report", "Every morning a message with, per session, the uptime of the day before, the drops and the average CPU, RAM and FPS.",
                () => Cfg.ReportEnabled, v => Cfg.ReportEnabled = v, false, "summary");
            TimeRow("Discord", "Time of the daily report", "", () => Cfg.ReportTime, v => Cfg.ReportTime = v);
            ActionRow("Discord", "Send the report now", "Shows today so far. The real report covers the whole previous day.", "Send now", async b =>
            {
                b.Enabled = false;
                reportMsg = "Sending…";
                string res;
                try { res = await main.SendReport(true); } catch (Exception ex) { res = ex.Message; }
                b.Enabled = true;
                if (res == null) reportMsg = "Sent. Check your Discord channel.";
                else if (res == DailyReport.NoData) reportMsg = "No data for today yet. Try again in a minute or two.";
                else reportMsg = "Failed: " + res;
            }, false, "report");
            InfoRow("Discord", "Last report", "", () => reportMsg.Length > 0 ? reportMsg : (string.IsNullOrEmpty(Cfg.LastReportDate) ? "–" : "Last daily report: " + Cfg.LastReportDate), true);
            InfoRow("Discord", "Right now", "What the pause, quiet hours and limit do at this moment.", () => main.DiscordRulesState(), true);
            ActionRow("Discord", "More Discord options", "Second webhook with a mention, reminders, bundling, the weekly report, your own message texts and tests.", "Open the Discord page", b => main.ShowPageIndex(10), false, "webhook reminder weekly texts");

            // ================= Performance
            Choice("Performance", "Eco mode", "Uses less memory and CPU: no FPS measuring, compact tiles, background mode and memory is given back when the panel is hidden.",
                new[] { "Normal", "Eco" },
                () => (!Cfg.ShowFps && Cfg.CompactView && Cfg.TrimWhenHidden && Cfg.BackgroundMode) ? 1 : 0,
                v =>
                {
                    if (v == 1) { Cfg.ShowFps = false; Cfg.CompactView = true; Cfg.TrimWhenHidden = true; Cfg.BackgroundMode = true; }
                    else { Cfg.ShowFps = true; Cfg.CompactView = false; }
                    Cfg.Save();
                    main.ApplyViewSettings();
                    foreach (var r in rows) if (r.Refresh != null) r.Refresh();
                }, false, "memory ram cpu light", 200);
            Toggle("Performance", "Free memory when the panel is hidden", "When the window is minimised or in the tray, Windows gets back the memory that is not in use. The panel keeps working.",
                () => Cfg.TrimWhenHidden, v => Cfg.TrimWhenHidden = v, false, "ram memory");
            Toggle("Performance", "Compact tiles", "Small tiles without the live screen. The sessions keep running; this saves a lot of work for the panel.",
                () => Cfg.CompactView, v => { Cfg.CompactView = v; main.ApplyViewSettings(); }, false, "small cpu");
            Toggle("Performance", "Show the memory use of the panel", "Shows 'panel RAM' in the bar at the bottom.",
                () => Cfg.ShowRamInFooter, v => Cfg.ShowRamInFooter = v, true, "ram footer");
            ActionRow("Performance", "Free memory now", "Gives memory back to Windows right now.", "Free memory", b =>
            {
                long before = MemoryTrim.WorkingSetMb;
                MemoryTrim.Trim();
                long after = MemoryTrim.WorkingSetMb;
                memoryMsg = "Panel memory: " + before + " MB → " + after + " MB";
            }, false, "ram");
            InfoRow("Performance", "Memory of the panel", "The memory the panel itself uses now.", () => memoryMsg.Length > 0 ? memoryMsg : MemoryTrim.WorkingSetMb + " MB", false, "ram");
            InfoRow("Performance", "Sessions", "Your sessions already use 16-bit colors and no wallpaper, themes or animations, so that part is as light as it can be.", () => "", true);

            // ================= Updates
            Toggle("Updates", "Check for updates", "Looks for a new version at startup and every 6 hours.",
                () => Cfg.CheckForUpdates, v => Cfg.CheckForUpdates = v);
            ActionRow("Updates", "Check now", "Looks for a new version right now, also when the automatic check is off.", "Check now", async b =>
            {
                b.Enabled = false;
                updateMsg = "Checking…";
                string res;
                try { res = await main.CheckUpdateNow(); }
                catch (Exception ex) { res = "Could not check for updates: " + ex.Message; }
                if (IsDisposed) return;
                b.Enabled = true;
                updateMsg = res;
            });
            InfoRow("Updates", "Version", "With the installer version the panel can download and install an update itself.", () => updateMsg.Length > 0 ? updateMsg : "You have v" + AppInfo.Version);

            // ================= Backup & data
            ActionRow("Backup & data", "Export settings", "Saves your sessions, profiles and settings to a file, without passwords and tokens.", "Export…", b => main.ExportSettings());
            ActionRow("Backup & data", "Import settings", "Loads sessions, profiles and settings from a file, for example on a new PC.", "Import…", b => main.ImportSettings());
            ActionRow("Backup & data", "Diagnostic file", "Makes a zip with the log and system information for when something is wrong, without passwords, tokens or links.", "Create…", b => DiagnosticFile.RunWithDialog(main));
            ActionRow("Backup & data", "Open the data folder", "The folder with your settings, the log and the alt pictures.", "Open", b =>
            {
                try { System.Diagnostics.Process.Start("explorer.exe", "\"" + System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RdpPanel") + "\""); }
                catch { }
            }, true);
        }

        // ---------- show / filter / layout ----------

        public void Load()
        {
            loading = true;
            swAdv.Checked = Cfg.SettingsAdvanced;
            loading = false;
            foreach (var r in rows) if (r.Refresh != null) r.Refresh();
            ApplyFilter();
        }

        void ApplyFilter()
        {
            var words = txtSearch.Text.Trim().ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            bool searching = words.Length > 0;
            foreach (var r in rows)
            {
                bool catOk = searching || r.Category == selected;
                bool match = !searching || words.All(w => r.Hay.Contains(w));
                bool advOk = !r.Advanced || swAdv.Checked || searching;
                r.Visible = catOk && match && advOk;
                r.Panel.Visible = r.Visible;
            }
            lblTitle.Text = searching ? "Search results" : selected;
            Relayout();
        }

        static int TextHeight(string text, Font f, int width)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(text, f, new Size(Math.Max(100, width), 2000), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height;
        }

        void Relayout()
        {
            int w = Math.Max(520, content.ClientSize.Width - 40);
            int y = 6;
            bool any = false;
            foreach (var cat in categories)
            {
                RoundedPanel card;
                if (!cards.TryGetValue(cat, out card)) continue;
                var vis = rows.Where(r => r.Category == cat && r.Visible).ToList();
                card.Visible = vis.Count > 0;
                if (vis.Count == 0) continue;
                any = true;
                int cy = 40;
                foreach (var r in vis)
                {
                    int textW = w - 40 - r.ControlWidth - 24;
                    int descH = TextHeight(r.Description, r.LblDesc.Font, textW);
                    int errH = r.LblError.Visible ? 18 : 0;
                    int h = Math.Max(62, 12 + 22 + 4 + descH + errH + 14);
                    r.Panel.SetBounds(0, cy, w, h);
                    r.LblTitle.SetBounds(20, 12, textW, 22);
                    r.LblDesc.SetBounds(20, 34, textW, descH);
                    r.LblError.SetBounds(20, 34 + descH + 2, textW, 16);
                    int right = w - 20;
                    if (r.Extra != null)
                    {
                        r.Extra.Location = new Point(right - r.Extra.Width, (h - r.Extra.Height) / 2);
                        right -= r.Extra.Width + 8;
                    }
                    if (r.Control != null)
                    {
                        if (r.Control is Label) r.Control.Width = r.ControlWidth;
                        r.Control.Location = new Point(right - r.Control.Width, (h - r.Control.Height) / 2);
                    }
                    cy += h;
                }
                card.SetBounds(20, y, w, cy + 8);
                y += card.Height + 16;
            }
            lblNone.Visible = !any;
            content.AutoScrollMinSize = new Size(0, y + 20);
        }
    }
}
