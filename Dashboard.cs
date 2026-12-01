using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RdpPanel
{
    // the state of one block on the dashboard (saved in the config)
    public class DashState
    {
        public string Id = "";
        public bool Visible = true;
        public int Span = 4;   // width in twelfths of the row
    }

    // CPU, memory, disk and network of the PC the panel runs on
    static class HostStats
    {
        public static float Cpu, Ram, Disk;
        public static double Down, Up;   // bytes per second

        static PerformanceCounter cpuCounter;
        static long lastRx = -1, lastTx;
        static DateTime lastNet = DateTime.MinValue;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        class MemStatus
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MemStatus() { dwLength = (uint)Marshal.SizeOf(typeof(MemStatus)); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        static extern bool GlobalMemoryStatusEx([In, Out] MemStatus buffer);

        public static void Sample()
        {
            try
            {
                if (cpuCounter == null) { cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", true); cpuCounter.NextValue(); }
                else Cpu = Math.Min(100f, cpuCounter.NextValue());
            }
            catch { cpuCounter = null; }
            try { var m = new MemStatus(); if (GlobalMemoryStatusEx(m)) Ram = m.dwMemoryLoad; } catch { }
            try
            {
                var di = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                if (di.IsReady) Disk = (float)(100.0 * (di.TotalSize - di.AvailableFreeSpace) / di.TotalSize);
            }
            catch { }
            try
            {
                long rx = 0, tx = 0;
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var st = ni.GetIPv4Statistics();
                    rx += st.BytesReceived;
                    tx += st.BytesSent;
                }
                var now = DateTime.Now;
                if (lastRx >= 0)
                {
                    double dt = (now - lastNet).TotalSeconds;
                    if (dt > 0.5)
                    {
                        Down = Math.Max(0, (rx - lastRx) / dt);
                        Up = Math.Max(0, (tx - lastTx) / dt);
                    }
                }
                lastRx = rx; lastTx = tx; lastNet = now;
            }
            catch { }
        }

        public static string Speed(double bytes)
        {
            if (bytes >= 1024 * 1024) return (bytes / (1024 * 1024)).ToString("0.0") + " MB/s";
            if (bytes >= 1024) return (bytes / 1024).ToString("0") + " KB/s";
            return bytes.ToString("0") + " B/s";
        }
    }

    // a ring with a percentage in the middle
    class DonutGauge : Control
    {
        public float Value;
        public string Center = "";
        public string Caption = "";
        public Color Ring = Theme.Accent;

        public DonutGauge()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            ButtonRenderer.DrawParentBackground(g, ClientRectangle, this);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            const int captionH = 22;
            int d = Math.Min(Width - 12, Height - captionH - 8);
            if (d < 24) return;
            var r = new Rectangle((Width - d) / 2, 4, d, d);
            using (var pen = new Pen(Theme.Raised, 7f)) g.DrawEllipse(pen, r);
            if (Value > 0.5f)
                using (var pen = new Pen(Ring, 7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pen, r, -90, Math.Min(359f, Value * 3.6f));
            using (var f = Theme.UI(d > 70 ? 11f : 9f, FontStyle.Bold))
                TextRenderer.DrawText(g, Center, f, r, Theme.Fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            using (var f = Theme.UI(8.5f, FontStyle.Regular))
                TextRenderer.DrawText(g, Caption, f, new Rectangle(0, Height - captionH, Width, captionH), Theme.FgMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    // a number card with a small line chart (total, online, CPU, RAM)
    class StatCard : Control
    {
        public string Glyph = "";
        public string Big = "";
        public string Caption = "";
        public Color Tint = Theme.Accent;
        public readonly List<float> History = new List<float>();

        public StatCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void Push(float v)
        {
            History.Add(v);
            while (History.Count > 40) History.RemoveAt(0);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            ButtonRenderer.DrawParentBackground(g, ClientRectangle, this);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var p = Rounded.Path(r, 14))
            {
                using (var b = new SolidBrush(Theme.Surface)) g.FillPath(b, p);
                using (var pen = new Pen(Theme.Line)) g.DrawPath(pen, p);
            }
            using (var f = new Font("Segoe UI Symbol", 20f, FontStyle.Regular))
                TextRenderer.DrawText(g, Glyph, f, new Rectangle(12, 0, 50, Height), Tint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            using (var f = Theme.UI(18f, FontStyle.Bold))
                TextRenderer.DrawText(g, Big, f, new Rectangle(64, 10, Width / 2 - 40, 34), Theme.Fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            using (var f = Theme.UI(9f, FontStyle.Regular))
                TextRenderer.DrawText(g, Caption, f, new Rectangle(64, 44, Width / 2 - 40, 20), Theme.FgMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // line chart on the right
            if (History.Count >= 2)
            {
                var c = new Rectangle(Width / 2 + 4, 16, Width / 2 - 22, Height - 32);
                if (c.Width > 20)
                {
                    float min = History.Min(), max = History.Max();
                    if (max - min < 0.001f) { min -= 1; max += 1; }
                    var pts = new List<PointF>();
                    for (int i = 0; i < History.Count; i++)
                        pts.Add(new PointF(c.Left + c.Width * i / (float)(History.Count - 1), c.Bottom - c.Height * (History[i] - min) / (max - min)));
                    var area = new List<PointF>(pts) { new PointF(c.Right, c.Bottom), new PointF(c.Left, c.Bottom) };
                    using (var br = new LinearGradientBrush(c, Color.FromArgb(70, Tint), Color.FromArgb(0, Tint), 90f)) g.FillPolygon(br, area.ToArray());
                    using (var pen = new Pen(Tint, 2.2f) { LineJoin = LineJoin.Round }) g.DrawLines(pen, pts.ToArray());
                }
            }
        }
    }

    // the greeting and the number cards above the tiles
    class StatsRow : Panel
    {
        readonly MainForm main;
        readonly Label lblHello = new Label();
        readonly Label lblSub = new Label();
        readonly StatCard cTotal = new StatCard { Glyph = "🖥", Caption = "Sessions", Tint = Theme.Accent };
        readonly StatCard cOnline = new StatCard { Glyph = "●", Caption = "Online", Tint = Theme.Good };
        readonly StatCard cCpu = new StatCard { Glyph = "▦", Caption = "CPU of the PCs (average)", Tint = Color.FromArgb(139, 92, 246) };
        readonly StatCard cRam = new StatCard { Glyph = "▤", Caption = "RAM of the PCs (average)", Tint = Color.FromArgb(34, 197, 94) };

        public StatsRow(MainForm main)
        {
            this.main = main;
            Dock = DockStyle.Top;
            Height = 150;
            BackColor = Theme.Bg;
            lblHello.Font = Theme.UI(18f, FontStyle.Bold);
            lblHello.ForeColor = Theme.Fg;
            lblHello.AutoSize = true;
            lblHello.Location = new Point(20, 6);
            lblHello.BackColor = Color.Transparent;
            lblSub.ForeColor = Theme.FgMuted;
            lblSub.AutoSize = true;
            lblSub.Location = new Point(22, 42);
            lblSub.BackColor = Color.Transparent;
            Controls.Add(lblHello);
            Controls.Add(lblSub);
            foreach (var c in new[] { cTotal, cOnline, cCpu, cRam }) { c.Height = 76; Controls.Add(c); }
            Resize += (s, e) => LayoutCards();
            LayoutCards();
            Tick();
        }

        void LayoutCards()
        {
            int gap = 12;
            int w = Math.Max(200, Width - 40 - gap * 3) / 4;
            int x = 20;
            foreach (var c in new[] { cTotal, cOnline, cCpu, cRam })
            {
                c.SetBounds(x, 68, w, 76);
                x += w + gap;
            }
        }

        public void Tick()
        {
            var shown = main.Tiles.Where(t => !main.IsHiddenByProfile(t)).ToList();
            int online = shown.Count(t => t.Online);
            var cpus = shown.Where(t => t.Online && !double.IsNaN(t.Cpu)).Select(t => t.Cpu).ToList();
            var rams = shown.Where(t => t.Online && !double.IsNaN(t.Ram)).Select(t => t.Ram).ToList();
            double cpu = cpus.Count > 0 ? cpus.Average() : 0;
            double ram = rams.Count > 0 ? rams.Average() : 0;

            string name = (main.Cfg.UserName ?? "").Trim();
            lblHello.Text = "Welcome back" + (name.Length > 0 ? ", " + name : "") + "!";
            lblSub.Text = shown.Count == 0 ? "You have no sessions yet. Add one with the button at the top."
                : "You have " + shown.Count + " session" + (shown.Count == 1 ? "" : "s") + ", " + online + " online.";
            cTotal.Big = shown.Count.ToString();
            cOnline.Big = online.ToString();
            cCpu.Big = cpu.ToString("0") + "%";
            cRam.Big = ram.ToString("0") + "%";
            cTotal.Push(shown.Count);
            cOnline.Push(online);
            cCpu.Push((float)cpu);
            cRam.Push((float)ram);
        }
    }

    // the list "Recent activity"
    class ActivityList : Control
    {
        public class Item { public string Time = ""; public Color Dot; public string Text = ""; }
        public List<Item> Items = new List<Item>();

        public ActivityList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            ButtonRenderer.DrawParentBackground(g, ClientRectangle, this);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int y = 2;
            using (var f = Theme.UI(9f, FontStyle.Regular))
            {
                if (Items.Count == 0)
                    TextRenderer.DrawText(g, "Nothing happened yet today.", f, new Rectangle(4, y, Width - 8, 24), Theme.FgMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                foreach (var it in Items)
                {
                    if (y + 24 > Height) break;
                    TextRenderer.DrawText(g, it.Time, f, new Rectangle(4, y, 46, 24), Theme.FgMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    using (var br = new SolidBrush(it.Dot)) g.FillEllipse(br, 56, y + 8, 9, 9);
                    TextRenderer.DrawText(g, it.Text, f, new Rectangle(74, y, Width - 78, 24), Theme.Fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                    y += 26;
                }
            }
        }
    }

    class DashWidgetDef
    {
        public string Id = "";
        public string Title = "";
        public Control Content;
        public int DefaultSpan = 4;
        public bool DefaultVisible = true;
        public Panel Overlay;
    }

    // the row of blocks at the bottom of the overview: you choose which, in what order and how wide
    class DashboardGrid : Panel
    {
        const int RowH = 212, Gap = 12;
        static readonly int[] Spans = { 3, 4, 5, 6, 8, 12 };

        readonly MainForm main;
        readonly List<DashWidgetDef> defs = new List<DashWidgetDef>();
        bool edit;

        // the blocks that are built here
        readonly DonutGauge gCpu = new DonutGauge { Caption = "CPU", Ring = Color.FromArgb(79, 140, 255) };
        readonly DonutGauge gRam = new DonutGauge { Caption = "RAM", Ring = Color.FromArgb(34, 197, 94) };
        readonly DonutGauge gDisk = new DonutGauge { Caption = "Disk", Ring = Color.FromArgb(139, 92, 246) };
        readonly DonutGauge gNet = new DonutGauge { Caption = "Network", Ring = Color.FromArgb(249, 115, 22) };
        readonly ActivityList activity = new ActivityList();
        readonly FlowLayoutPanel quick = new FlowLayoutPanel();

        public event Action LayoutChanged;
        public int PreferredHeight;

        public DashboardGrid(MainForm main)
        {
            this.main = main;
            BackColor = Theme.Bg;
            Resize += (s, e) => Relayout();
        }

        public bool EditMode
        {
            get { return edit; }
            set { edit = value; Relayout(); }
        }

        List<DashState> State { get { return main.Cfg.Dash; } }

        // ---------- the blocks ----------

        public Card BuildSystemWidget()
        {
            var card = new Card("System overview");
            var tl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Color.Transparent };
            for (int i = 0; i < 4; i++) tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            foreach (var g in new[] { gCpu, gRam, gDisk, gNet }) { g.Dock = DockStyle.Fill; g.Margin = new Padding(2); }
            tl.Controls.Add(gCpu, 0, 0);
            tl.Controls.Add(gRam, 1, 0);
            tl.Controls.Add(gDisk, 2, 0);
            tl.Controls.Add(gNet, 3, 0);
            card.Body.Controls.Add(tl);
            return card;
        }

        public Card BuildActivityWidget()
        {
            var card = new Card("Recent activity");
            activity.Dock = DockStyle.Fill;
            var link = new Label { Text = "View all  →", Dock = DockStyle.Bottom, Height = 22, ForeColor = Theme.Accent, Cursor = Cursors.Hand, TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent };
            link.Click += (s, e) => main.ShowPageIndex(2);
            card.Body.Controls.Add(activity);
            card.Body.Controls.Add(link);
            return card;
        }

        public Card BuildQuickWidget()
        {
            var card = new Card("Quick actions");
            quick.Dock = DockStyle.Fill;
            quick.BackColor = Color.Transparent;
            quick.WrapContents = true;
            quick.AutoScroll = true;
            card.Body.Controls.Add(quick);
            RefreshQuick();
            return card;
        }

        static string Glyph(string id)
        {
            switch (id)
            {
                case "connectall": return "⚡";
                case "disconnectall": return "⏻";
                case "reconnectproblems": return "↻";
                case "screenshot": return "📷";
                case "pause": return "⏸";
                case "sound": return "🔊";
                case "compact": return "▦";
                case "health": return "✚";
                case "activity": return "📈";
                case "search": return "🔍";
                case "add": return "＋";
                case "alts": return "🐝";
                case "sendcmd": return ">_";
                default: return "•";
            }
        }

        // the buttons of the block come from the quick buttons you chose in Settings
        public void RefreshQuick()
        {
            foreach (var c in quick.Controls.Cast<Control>().ToList()) { quick.Controls.Remove(c); c.Dispose(); }
            foreach (var raw in (main.Cfg.FavActions ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string id = raw.Trim();
                var def = MainForm.FavDefs.FirstOrDefault(d => d[0] == id);
                if (def == null) continue;
                var b = Theme.MakeButton(Glyph(id) + "\n" + def[1]);
                b.AutoSize = false;
                b.Size = new Size(92, 82);
                b.Margin = new Padding(0, 0, 8, 8);
                b.Click += (s, e) => main.RunFav(id);
                quick.Controls.Add(b);
            }
            if (quick.Controls.Count == 0)
                quick.Controls.Add(new Label { Text = "Choose the buttons in Settings (General, Quick buttons).", ForeColor = Theme.FgMuted, AutoSize = true, BackColor = Color.Transparent });
        }

        // numbers for the gauges
        public void Tick()
        {
            gCpu.Value = HostStats.Cpu; gCpu.Center = HostStats.Cpu.ToString("0") + "%";
            gRam.Value = HostStats.Ram; gRam.Center = HostStats.Ram.ToString("0") + "%";
            gDisk.Value = HostStats.Disk; gDisk.Center = HostStats.Disk.ToString("0") + "%";
            gNet.Value = (float)Math.Min(100, (HostStats.Down + HostStats.Up) / (1024.0 * 1024.0) * 10);
            gNet.Center = "↓" + HostStats.Speed(HostStats.Down).Replace("/s", "") + "\n↑" + HostStats.Speed(HostStats.Up).Replace("/s", "");
            foreach (var g in new[] { gCpu, gRam, gDisk, gNet }) g.Invalidate();
        }

        public void SetActivity(List<LogService.Entry> all)
        {
            var items = new List<ActivityList.Item>();
            foreach (var e in all.OrderByDescending(x => x.Time).Take(8))
            {
                Color c = e.Event == "Connected" ? Theme.Good : (e.Event == "Disconnected" || e.Event == "Failed") ? Theme.Bad : e.Event == "Notification" ? Theme.Warn : Theme.FgMuted;
                string text = (e.Session.Length > 0 ? e.Session + " " : "") + e.Event.ToLowerInvariant() + (e.Detail.Length > 0 ? " – " + e.Detail : "");
                items.Add(new ActivityList.Item { Time = e.Time.ToString("HH:mm"), Dot = c, Text = text });
            }
            activity.Items = items;
            activity.Invalidate();
        }

        // ---------- registering and layout ----------

        public void Register(string id, string title, Control content, int span, bool visible)
        {
            var d = new DashWidgetDef { Id = id, Title = title, Content = content, DefaultSpan = span, DefaultVisible = visible };
            content.Dock = DockStyle.None;
            content.Margin = new Padding(0);
            defs.Add(d);
            Controls.Add(content);
            d.Overlay = BuildOverlay(d);
            content.Controls.Add(d.Overlay);
            if (!State.Any(s => s.Id == id)) State.Add(new DashState { Id = id, Visible = visible, Span = span });
        }

        Panel BuildOverlay(DashWidgetDef d)
        {
            var ov = new Panel { Size = new Size(168, 28), BackColor = Theme.Raised, Visible = false };
            Func<string, int, Button> mk = (text, x) =>
            {
                var b = Theme.MakeButton(text);
                b.AutoSize = false;
                b.SetBounds(x, 2, 38, 24);
                b.Padding = new Padding(0);
                ov.Controls.Add(b);
                return b;
            };
            var left = mk("◀", 3);
            var right = mk("▶", 44);
            var size = mk("", 85);
            var close = mk("✕", 126);
            left.Click += (s, e) => Move(d.Id, -1);
            right.Click += (s, e) => Move(d.Id, +1);
            size.Click += (s, e) => CycleSize(d.Id);
            close.Click += (s, e) => SetVisible(d.Id, false);
            ov.Tag = size;
            return ov;
        }

        DashState StateOf(string id) { return State.FirstOrDefault(s => s.Id == id); }

        void Move(string id, int dir)
        {
            int i = State.FindIndex(s => s.Id == id);
            if (i < 0) return;
            int j = i + dir;
            while (j >= 0 && j < State.Count && !State[j].Visible) j += dir;
            if (j < 0 || j >= State.Count) return;
            var t = State[i]; State[i] = State[j]; State[j] = t;
            main.Cfg.Save();
            Relayout();
        }

        void CycleSize(string id)
        {
            var st = StateOf(id);
            if (st == null) return;
            int next = Spans.FirstOrDefault(x => x > st.Span);
            st.Span = next == 0 ? Spans[0] : next;
            main.Cfg.Save();
            Relayout();
        }

        void SetVisible(string id, bool v)
        {
            var st = StateOf(id);
            if (st == null) return;
            st.Visible = v;
            if (v) { State.Remove(st); State.Add(st); }   // a block that you add comes last
            main.Cfg.Save();
            Relayout();
        }

        public void FillAddMenu(ToolStripItemCollection items)
        {
            bool any = false;
            foreach (var d in defs)
            {
                var st = StateOf(d.Id);
                if (st != null && st.Visible) continue;
                any = true;
                string id = d.Id;
                items.Add(d.Title, null, (s, e) => { SetVisible(id, true); });
            }
            if (!any) items.Add("All blocks are on").Enabled = false;
        }

        public void ResetLayout()
        {
            State.Clear();
            foreach (var d in defs) State.Add(new DashState { Id = d.Id, Visible = d.DefaultVisible, Span = d.DefaultSpan });
            main.Cfg.Save();
            Relayout();
        }

        public void Relayout()
        {
            if (defs.Count == 0) return;
            int W = Math.Max(300, Width);
            double colW = (W - Gap * 11) / 12.0;
            int used = 0, y = 0;
            bool any = false;
            foreach (var d in defs) d.Content.Visible = false;
            foreach (var st in State.ToList())
            {
                var d = defs.FirstOrDefault(z => z.Id == st.Id);
                if (d == null || !st.Visible) continue;
                int span = Math.Max(2, Math.Min(12, st.Span));
                if (used > 0 && used + span > 12) { used = 0; y += RowH + Gap; }
                int width = (int)(span * colW + (span - 1) * Gap);
                int left = (int)(used * (colW + Gap));
                d.Content.SetBounds(left, y, width, RowH);
                d.Content.Visible = true;
                d.Overlay.Visible = edit;
                d.Overlay.Location = new Point(Math.Max(4, width - d.Overlay.Width - 12), 6);
                var sizeBtn = d.Overlay.Tag as Button;
                if (sizeBtn != null) sizeBtn.Text = span + "/12";
                d.Overlay.BringToFront();
                used += span;
                any = true;
            }
            PreferredHeight = any ? y + RowH : 0;
            if (Height != PreferredHeight) Height = PreferredHeight;
            if (LayoutChanged != null) LayoutChanged();
        }
    }
}
