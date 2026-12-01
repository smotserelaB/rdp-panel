using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace RdpPanel
{
    // ---- Monitoring: large charts per session ----
    class MonitoringPage : Panel
    {
        readonly MainForm main;
        readonly FlowLayoutPanel flow = new FlowLayoutPanel();
        readonly List<Tuple<SessionTile, Card, Label>> items = new List<Tuple<SessionTile, Card, Label>>();
        readonly Panel restoreBar = new Panel { Dock = DockStyle.Top, Height = 38, BackColor = Theme.Bg, Visible = false };
        readonly Label lblRestore = new Label { AutoSize = true, Location = new Point(0, 9), ForeColor = Theme.FgMuted, BackColor = Color.Transparent };

        public MonitoringPage(MainForm main)
        {
            this.main = main;
            Dock = DockStyle.Fill;
            BackColor = Theme.Bg;
            Padding = new Padding(16);
            flow.Dock = DockStyle.Fill;
            flow.AutoScroll = true;
            flow.BackColor = Theme.Bg;
            Controls.Add(flow);

            restoreBar.Controls.Add(lblRestore);
            var btnRestore = UI.Btn(restoreBar, "Show all again", 330, 3, 140, false);
            btnRestore.Click += (s, e) =>
            {
                foreach (var sc in main.Cfg.Sessions) sc.HideInMonitoring = false;
                main.Cfg.Save();
                Rebuild();
                main.RebuildPerfOverview();
            };
            Controls.Add(restoreBar);   // added last: docks above the charts
        }

        public void Rebuild()
        {
            flow.SuspendLayout();
            flow.Controls.Clear();
            items.Clear();
            int removed = main.Tiles.Count(x => x.Config.HideInMonitoring);
            restoreBar.Visible = removed > 0;
            lblRestore.Text = removed + (removed == 1 ? " session is" : " sessions are") + " removed from monitoring (it is still checked and reported).";
            foreach (var t in main.Tiles.Where(x => !x.Config.HideInMonitoring))
            {
                var tile = t;
                var card = new Card(t.Config.Name) { Width = 470, Height = 240, Margin = new Padding(0, 0, 14, 14) };
                var bottom = new Panel { Dock = DockStyle.Bottom, Height = 28, BackColor = Color.Transparent };
                var vals = new Label
                {
                    Dock = DockStyle.Fill,
                    ForeColor = Theme.FgMuted,
                    TextAlign = ContentAlignment.MiddleLeft,
                    BackColor = Color.Transparent
                };
                var rm = Theme.MakeButton("✕  Remove");
                rm.AutoSize = false;
                rm.Dock = DockStyle.Right;
                rm.Width = 110;
                rm.Click += (s, e) =>
                {
                    tile.Config.HideInMonitoring = true;
                    main.Cfg.Save();
                    Rebuild();
                    main.RebuildPerfOverview();
                };
                var hist14 = Theme.MakeButton("📈  14 days");
                hist14.AutoSize = false;
                hist14.Dock = DockStyle.Right;
                hist14.Width = 110;
                hist14.Click += (s, e) => new SessionHistoryForm(main, tile.Config.Name).Show(main);
                bottom.Controls.Add(vals);
                bottom.Controls.Add(hist14);
                bottom.Controls.Add(rm);
                var chart = new Spark { Dock = DockStyle.Fill, Grid = true, MaxPoints = 360, BackColor = Theme.Surface };
                chart.Lines.Add(new Spark.Series { V = t.CpuHist, C = Theme.Accent });
                chart.Lines.Add(new Spark.Series { V = t.RamHist, C = Color.FromArgb(160, 110, 255) });
                card.Body.Controls.Add(chart);
                card.Body.Controls.Add(bottom);
                flow.Controls.Add(card);
                items.Add(Tuple.Create(t, card, vals));
            }
            flow.ResumeLayout();
        }

        static string Fmt(double v, string unit)
        {
            return double.IsNaN(v) ? "–" : v.ToString("0") + unit;
        }

        public void RefreshData()
        {
            foreach (var it in items)
            {
                var t = it.Item1;
                it.Item2.Title.Text = t.Config.Name + "   " + t.Config.Host;
                it.Item3.Text = "CPU " + Fmt(t.Cpu, "%") + "   RAM " + Fmt(t.Ram, "%") + "   free " + Fmt(t.FreeMb, " MB")
                    + (main.Cfg.ShowFps ? "   FPS " + Fmt(t.Fps, "") : "")
                    + "     (blue = CPU, purple = RAM)";
                foreach (Control c in it.Item2.Body.Controls) c.Invalidate();
            }
        }
    }

    // ---- Log and daily summary ----
    class LogPage : Panel
    {
        readonly MainForm main;
        readonly DateTimePicker dtp = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 130 };
        readonly ComboBox cmbRange = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly ComboBox cmbSession = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly ComboBox cmbEvent = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly TextBox txtFind = new TextBox();
        readonly Label lblLog = new Label { Text = "Events", Dock = DockStyle.Top, Height = 32, ForeColor = Theme.Fg, Font = Theme.UI(10f, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft };
        readonly ListView lvSum = UI.NewList();
        readonly ListView lvLog = UI.NewList();
        List<LogService.Entry> shown = new List<LogService.Entry>();
        bool filling;

        public LogPage(MainForm main)
        {
            this.main = main;
            Dock = DockStyle.Fill;
            BackColor = Theme.Bg;
            Padding = new Padding(16);

            lvSum.Columns.Add("Session", 220);
            lvSum.Columns.Add("Connected time", 140);
            lvSum.Columns.Add("Times connected", 130);
            lvSum.Columns.Add("Drops / failed", 130);
            lvSum.Dock = DockStyle.Top;
            lvSum.Height = 200;

            lvLog.Columns.Add("Time", 150);
            lvLog.Columns.Add("Session", 170);
            lvLog.Columns.Add("Event", 120);
            lvLog.Columns.Add("Details", 520);
            lvLog.Dock = DockStyle.Fill;

            var lblSum = new Label { Text = "Summary per session", Dock = DockStyle.Top, Height = 32, ForeColor = Theme.Fg, Font = Theme.UI(10f, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft };
            var top = new Panel { Dock = DockStyle.Top, Height = 92, BackColor = Theme.Bg };

            // row 1: which days
            UI.Lbl(top, "Day:", 0, 12, 40, true);
            dtp.Location = new Point(44, 8);
            Theme.StyleInput(dtp);
            top.Controls.Add(dtp);
            foreach (var t in new[] { "Only this day", "Last 7 days", "Last 30 days", "All days" }) cmbRange.Items.Add(t);
            cmbRange.SelectedIndex = 0;
            UI.Put(top, cmbRange, 196, 8, 150);
            var shots = UI.Btn(top, "Open screenshots", 362, 4, 180, false);
            shots.Click += (s, e) => OpenShots();
            var export = UI.Btn(top, "Export to CSV", 550, 4, 150, false);
            export.Click += (s, e) => ExportCsv();

            // row 2: filters
            UI.Lbl(top, "Session:", 0, 56, 60, true);
            UI.Put(top, cmbSession, 64, 52, 190);
            UI.Lbl(top, "Event:", 272, 56, 50, true);
            UI.Put(top, cmbEvent, 326, 52, 160);
            UI.Lbl(top, "Find:", 504, 56, 40, true);
            UI.Put(top, txtFind, 546, 52, 200);

            Controls.Add(lvLog);
            Controls.Add(lblLog);
            Controls.Add(lvSum);
            Controls.Add(lblSum);
            Controls.Add(top);

            dtp.ValueChanged += (s, e) => { if (cmbRange.SelectedIndex == 0) RefreshData(); };
            cmbRange.SelectedIndexChanged += (s, e) => { dtp.Enabled = cmbRange.SelectedIndex == 0; RefreshData(); };
            cmbSession.SelectedIndexChanged += (s, e) => RefreshData();
            cmbEvent.SelectedIndexChanged += (s, e) => RefreshData();
            txtFind.TextChanged += (s, e) => RefreshData();
        }

        static void OpenShots()
        {
            try
            {
                System.IO.Directory.CreateDirectory(LogService.ShotDir);
                System.Diagnostics.Process.Start("explorer.exe", "\"" + LogService.ShotDir + "\"");
            }
            catch { }
        }

        static string Q(string v)
        {
            return "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
        }

        // the events that are on the screen now (with the filters), as a file
        void ExportCsv()
        {
            using (var sfd = new SaveFileDialog { Title = "Export the log", Filter = "CSV file|*.csv", FileName = "rdp-panel-log-" + DateTime.Now.ToString("yyyyMMdd") + ".csv" })
            {
                if (sfd.ShowDialog(main) != DialogResult.OK) return;
                try
                {
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine("\"Time\";\"Session\";\"Event\";\"Details\";\"Seconds\"");
                    foreach (var e in shown.OrderBy(x => x.Time))
                        sb.AppendLine(string.Join(";", new[] { Q(e.Time.ToString("yyyy-MM-dd HH:mm:ss")), Q(e.Session), Q(e.Event), Q(e.Detail), e.Seconds.ToString() }));
                    System.IO.File.WriteAllText(sfd.FileName, sb.ToString(), new System.Text.UTF8Encoding(true));
                    MessageBox.Show(main, shown.Count + " event(s) saved in " + sfd.FileName, "Log", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex) { MessageBox.Show(main, "Export failed: " + ex.Message, "Log", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        void FillCombo(ComboBox cb, string all, IEnumerable<string> items)
        {
            string keep = cb.SelectedItem as string;
            cb.Items.Clear();
            cb.Items.Add(all);
            foreach (var i in items) cb.Items.Add(i);
            int idx = keep == null ? 0 : cb.Items.IndexOf(keep);
            cb.SelectedIndex = idx < 0 ? 0 : idx;
        }

        public void RefreshData()
        {
            if (filling) return;
            var day = dtp.Value.Date;
            DateTime from, to = DateTime.Today.AddDays(1);
            switch (cmbRange.SelectedIndex)
            {
                case 1: from = DateTime.Today.AddDays(-6); break;
                case 2: from = DateTime.Today.AddDays(-29); break;
                case 3: from = DateTime.MinValue; break;
                default: from = day; to = day.AddDays(1); break;
            }
            bool incToday = from <= DateTime.Today && to > DateTime.Today;
            var running = main.RunningSeconds();
            var inRange = LogService.ReadAll().Where(e => e.Time >= from && e.Time < to).ToList();

            var names = inRange.Select(e => e.Session).Where(n => n.Length > 0).Distinct().ToList();
            if (incToday) foreach (var k in running.Keys) if (!names.Contains(k)) names.Add(k);
            names = names.OrderBy(x => x).ToList();

            filling = true;
            FillCombo(cmbSession, "All sessions", names);
            FillCombo(cmbEvent, "All events", inRange.Select(e => e.Event).Where(x => x.Length > 0).Distinct().OrderBy(x => x));
            filling = false;

            string sessFilter = cmbSession.SelectedIndex > 0 ? cmbSession.SelectedItem as string : null;
            string evFilter = cmbEvent.SelectedIndex > 0 ? cmbEvent.SelectedItem as string : null;
            string find = txtFind.Text.Trim().ToLowerInvariant();

            lvSum.BeginUpdate();
            lvSum.Items.Clear();
            foreach (var n in names.Where(x => sessFilter == null || x == sessFilter))
            {
                int secs = inRange.Where(e => e.Session == n && e.Event == "Disconnected").Sum(e => e.Seconds);
                if (incToday && running.ContainsKey(n)) secs += running[n];
                int times = inRange.Count(e => e.Session == n && e.Event == "Connected");
                int drops = inRange.Count(e => e.Session == n &&
                    ((e.Event == "Disconnected" && e.Detail != DiscReasons.ByUser && e.Detail != "Reconnect") || e.Event == "Failed"));
                var it = new ListViewItem(n);
                it.SubItems.Add(UI.Dur(secs));
                it.SubItems.Add(times.ToString());
                it.SubItems.Add(drops.ToString());
                lvSum.Items.Add(it);
            }
            lvSum.EndUpdate();

            shown = inRange.Where(e => (sessFilter == null || e.Session == sessFilter)
                                    && (evFilter == null || e.Event == evFilter)
                                    && (find.Length == 0 || (e.Session + " " + e.Event + " " + e.Detail).ToLowerInvariant().Contains(find)))
                           .OrderByDescending(x => x.Time).ToList();
            lblLog.Text = "Events (" + shown.Count + ")";

            lvLog.BeginUpdate();
            lvLog.Items.Clear();
            foreach (var e in shown.Take(3000))
            {
                var it = new ListViewItem(e.Time.ToString("dd-MM-yyyy HH:mm:ss"));
                it.SubItems.Add(e.Session);
                it.SubItems.Add(e.Event);
                it.SubItems.Add(e.Detail + (e.Seconds > 0 ? "  (" + UI.Dur(e.Seconds) + ")" : ""));
                lvLog.Items.Add(it);
            }
            lvLog.EndUpdate();
        }
    }

    // ---- PC management ----
    class PcPage : Panel
    {
        readonly MainForm main;
        readonly ListView lv = UI.NewList();
        Button btnRestorePc;

        public PcPage(MainForm main)
        {
            this.main = main;
            Dock = DockStyle.Fill;
            BackColor = Theme.Bg;
            Padding = new Padding(16);

            lv.Columns.Add("Session", 170);
            lv.Columns.Add("Host", 160);
            lv.Columns.Add("MAC address", 150);
            lv.Columns.Add("Ping", 80);
            lv.Columns.Add("Status", 120);
            lv.Columns.Add("Label", 180);
            lv.Dock = DockStyle.Fill;

            var bar = new Panel { Dock = DockStyle.Bottom, Height = 96, BackColor = Theme.Bg };
            int x = 0;
            AddBtn(bar, "Turn on (Wake-on-LAN)", ref x, 190, () => { var t = Sel(); if (t != null) t.DoWake(); });
            AddBtn(bar, "↻ Restart", ref x, 120, () => { var t = Sel(); if (t != null) t.DoPower(true); });
            AddBtn(bar, "Shut down", ref x, 100, () => { var t = Sel(); if (t != null) t.DoPower(false); }).ForeColor = Theme.Bad;
            AddBtn(bar, "Reconnect", ref x, 150, () => { var t = Sel(); if (t != null) t.Reconnect(); });
            AddBtn(bar, "Search network…", ref x, 150, () => main.ScanNetwork());
            AddBtn(bar, "Import users…", ref x, 180, () => main.ImportUsers());

            // second row: take a PC off this list (it keeps running, it is only not shown here)
            var btnRemovePc = UI.Btn(bar, "Remove from this list", 0, 54, 190, false);
            btnRemovePc.Click += (s, e) => { var t = Sel(); if (t != null) main.RemoveFrom(t, 2); };
            btnRestorePc = UI.Btn(bar, "Show removed again", 198, 54, 220, false);
            btnRestorePc.Click += (s, e) => main.RestoreAll(2);
            btnRestorePc.Visible = false;

            lv.ContextMenuStrip = main.MakePlaceMenu(2, "PC management", lv);

            Controls.Add(lv);
            Controls.Add(bar);
        }

        static Button AddBtn(Control p, string text, ref int x, int w, Action a)
        {
            var b = UI.Btn(p, text, x, 14, w, false);
            b.Click += (s, e) => a();
            x += w + 8;
            return b;
        }

        SessionTile Sel()
        {
            if (lv.SelectedItems.Count > 0) return lv.SelectedItems[0].Tag as SessionTile;
            return main.SelectedTile;
        }

        public void RefreshData()
        {
            var sel = Sel();
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (var t in main.Tiles.Where(x => !x.Config.HideInPcList))
            {
                var it = new ListViewItem(t.Config.Name) { Tag = t };
                it.SubItems.Add(t.Config.Host);
                it.SubItems.Add(t.Config.Mac);
                it.SubItems.Add(t.PingMs >= 0 ? t.PingMs + " ms" : "—");
                it.SubItems.Add(t.StatusLabel == "Good" ? "Connected" : t.StatusLabel);
                it.SubItems.Add(t.Config.Note);
                if (t == sel) it.Selected = true;
                lv.Items.Add(it);
            }
            lv.EndUpdate();
            int removed = main.RemovedCount(2);
            btnRestorePc.Visible = removed > 0;
            btnRestorePc.Text = "Show " + removed + " removed again";
        }
    }

    // ---- Profiles ----
    class ProfilesPage : Panel
    {
        readonly MainForm main;
        readonly ListView lv = UI.NewList();
        readonly Label lblActive = new Label();

        public ProfilesPage(MainForm main)
        {
            this.main = main;
            Dock = DockStyle.Fill;
            BackColor = Theme.Bg;
            Padding = new Padding(16);

            lblActive.Dock = DockStyle.Top;
            lblActive.Height = 36;
            lblActive.ForeColor = Theme.Fg;
            lblActive.Font = Theme.UI(10.5f, FontStyle.Bold);
            lblActive.TextAlign = ContentAlignment.MiddleLeft;

            lv.Columns.Add("Profile", 220);
            lv.Columns.Add("Sessions", 100);
            lv.Columns.Add("Columns", 100);
            lv.Columns.Add("Group by PC", 140);
            lv.Columns.Add("Schedule", 220);
            lv.Dock = DockStyle.Fill;

            var bar = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Theme.Bg };
            int x = 0;
            Add(bar, "Save current view…", ref x, 200, () => main.SaveCurrentAsProfile());
            Add(bar, "Apply", ref x, 110, () => { var p = Sel(); if (p != null) main.ApplyProfile(p); });
            Add(bar, "Show all sessions", ref x, 150, () => main.ApplyProfile(null));
            Add(bar, "Schedule…", ref x, 120, () => { var p = Sel(); if (p != null) main.EditSchedule(p); });
            Add(bar, "Remove", ref x, 110, () => { var p = Sel(); if (p != null) main.DeleteProfile(p); }).ForeColor = Theme.Bad;

            Controls.Add(lv);
            Controls.Add(bar);
            Controls.Add(lblActive);
        }

        static Button Add(Control p, string text, ref int x, int w, Action a)
        {
            var b = UI.Btn(p, text, x, 14, w, false);
            b.Click += (s, e) => a();
            x += w + 8;
            return b;
        }

        Profile Sel()
        {
            return lv.SelectedItems.Count > 0 ? lv.SelectedItems[0].Tag as Profile : null;
        }

        public void RefreshData()
        {
            lblActive.Text = "Active profile: " + (string.IsNullOrEmpty(main.Cfg.ActiveProfile) ? "(all sessions)" : main.Cfg.ActiveProfile);
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (var p in main.Cfg.Profiles)
            {
                var it = new ListViewItem(p.Name) { Tag = p };
                it.SubItems.Add(p.Sessions.Count.ToString());
                it.SubItems.Add(p.Columns.ToString());
                it.SubItems.Add(p.GroupByHost ? "yes" : "no");
                it.SubItems.Add(MainForm.ScheduleText(p));
                lv.Items.Add(it);
            }
            lv.EndUpdate();
        }
    }
}
