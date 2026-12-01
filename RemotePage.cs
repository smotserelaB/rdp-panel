using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RdpPanel
{
    // add or change another panel that you connect to
    class PanelConnDialog : Form
    {
        readonly TextBox txtName = new TextBox();
        readonly TextBox txtHost = new TextBox();
        readonly NumBox numPort = new NumBox { Minimum = 1, Maximum = 65535, ThousandsSeparator = false };
        readonly TextBox txtUser = new TextBox();
        readonly TextBox txtPass = new TextBox { UseSystemPasswordChar = true };
        readonly RemotePanelConn p;

        public PanelConnDialog(RemotePanelConn p, bool isNew)
        {
            this.p = p;
            UI.Init(this, isNew ? "Add a panel" : "Change the panel", 520, 430);
            int y = 18;
            Action<string, TextBox> row = (label, tb) => { UI.Lbl(this, label, 20, y + 4, 150, false); UI.Put(this, tb, 180, y, 310); y += 44; };
            row("Name", txtName);
            row("Address (IP or name)", txtHost);
            UI.Lbl(this, "Port", 20, y + 4, 150, false);
            UI.Put(this, numPort, 180, y, 110);
            y += 44;
            row("User name", txtUser);
            row("Password", txtPass);
            UI.Lbl(this, "The user name and password are the ones that the owner of the other panel made for you (page Remote panels, Server settings, Users). The password is kept on this PC, encrypted.", 20, y, 470, true).Height = 56;
            txtName.Text = p.Name; txtHost.Text = p.Host; numPort.Value = p.Port; txtUser.Text = p.User;
            txtPass.Text = isNew ? "" : p.Password;

            var ok = UI.Btn(this, "Save", 280, 350, 100, true);
            var cancel = UI.Btn(this, "Cancel", 388, 350, 102, false);
            ok.Click += (s, e) =>
            {
                if (txtHost.Text.Trim().Length == 0) { MessageBox.Show(this, "Fill in the address of the other panel.", "Panel", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                if (txtUser.Text.Trim().Length == 0) { MessageBox.Show(this, "Fill in your user name.", "Panel", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                bool hostChanged = !string.Equals(p.Host, txtHost.Text.Trim(), StringComparison.OrdinalIgnoreCase) || p.Port != (int)numPort.Value;
                p.Name = txtName.Text.Trim().Length > 0 ? txtName.Text.Trim() : txtHost.Text.Trim();
                p.Host = txtHost.Text.Trim();
                p.Port = (int)numPort.Value;
                p.User = txtUser.Text.Trim();
                p.Password = txtPass.Text;
                if (hostChanged) p.Thumb = "";   // another address: trust it again
                DialogResult = DialogResult.OK;
            };
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; };
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }

    // the page "Remote panels": other panels you are logged in to, with their sessions
    class RemotePage : Panel
    {
        readonly MainForm main;
        readonly ListView lv = UI.NewList();
        readonly Dictionary<string, RemoteClient> clients = new Dictionary<string, RemoteClient>();
        readonly FlowLayoutPanel flow = new FlowLayoutPanel();
        readonly Label lblHead = new Label();
        readonly Label lblInfo = new Label();
        readonly Dictionary<string, PictureBox> thumbs = new Dictionary<string, PictureBox>();
        readonly Dictionary<string, Label> stats = new Dictionary<string, Label>();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 4000 };
        readonly Button btnConnect;
        string shownId = "";

        public RemotePage(MainForm main)
        {
            this.main = main;
            Dock = DockStyle.Fill;
            BackColor = Theme.Bg;

            var left = new Panel { Dock = DockStyle.Left, Width = 400, BackColor = Theme.Bg, Padding = new Padding(16, 12, 8, 12) };
            var title = new Label { Text = "🌐  Remote panels", Font = Theme.UI(13f, FontStyle.Bold), ForeColor = Theme.Fg, AutoSize = true, Location = new Point(16, 14), BackColor = Color.Transparent };
            var top = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = Theme.Bg };
            top.Controls.Add(title);
            lv.Columns.Add("Panel", 140);
            lv.Columns.Add("Address", 140);
            lv.Columns.Add("State", 90);
            lv.Dock = DockStyle.Fill;
            lv.SelectedIndexChanged += (s, e) => UpdateButtons();
            lv.DoubleClick += (s, e) => ConnectOrDisconnect();

            var bar = new Panel { Dock = DockStyle.Bottom, Height = 112, BackColor = Theme.Bg };
            var add = UI.Btn(bar, "Add…", 0, 10, 110, false);
            add.Click += (s, e) => AddPanel();
            var edit = UI.Btn(bar, "Change…", 118, 10, 110, false);
            edit.Click += (s, e) => EditPanel();
            var rem = UI.Btn(bar, "Remove", 236, 10, 110, false);
            rem.Click += (s, e) => RemovePanel();
            btnConnect = UI.Btn(bar, "Connect", 0, 58, 170, true);
            btnConnect.Click += (s, e) => ConnectOrDisconnect();
            var server = UI.Btn(bar, "Server settings…", 178, 58, 168, false);
            server.Click += (s, e) => { using (var d = new RemoteServerDialog(main)) d.ShowDialog(main); };

            left.Controls.Add(lv);
            left.Controls.Add(bar);
            left.Controls.Add(top);

            var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            var head = new Panel { Dock = DockStyle.Top, Height = 84, BackColor = Theme.Bg };
            lblHead.Font = Theme.UI(13f, FontStyle.Bold);
            lblHead.ForeColor = Theme.Fg;
            lblHead.AutoSize = true;
            lblHead.Location = new Point(10, 18);
            lblHead.BackColor = Color.Transparent;
            lblInfo.ForeColor = Theme.FgMuted;
            lblInfo.AutoSize = false;
            lblInfo.SetBounds(12, 50, 900, 30);
            lblInfo.BackColor = Color.Transparent;
            head.Controls.Add(lblHead);
            head.Controls.Add(lblInfo);
            flow.Dock = DockStyle.Fill;
            flow.AutoScroll = true;
            flow.BackColor = Theme.Bg;
            flow.Padding = new Padding(10, 4, 0, 0);
            right.Controls.Add(flow);
            right.Controls.Add(head);

            Controls.Add(right);
            Controls.Add(left);

            timer.Tick += (s, e) => Poll();
            timer.Start();
            RefreshList();
            ShowIntro();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); foreach (var c in clients.Values) c.Close(); }
            base.Dispose(disposing);
        }

        // ---------- the list of panels ----------

        RemotePanelConn Selected()
        {
            return lv.SelectedItems.Count == 0 ? null : lv.SelectedItems[0].Tag as RemotePanelConn;
        }

        public void RefreshList()
        {
            string keep = Selected() == null ? shownId : Selected().Id;
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (var p in main.Cfg.RemotePanels)
            {
                RemoteClient c;
                bool on = clients.TryGetValue(p.Id, out c) && c.Connected;
                var it = new ListViewItem(p.Name) { Tag = p, UseItemStyleForSubItems = false };
                it.SubItems.Add(p.Host + ":" + p.Port);
                var st = it.SubItems.Add(on ? "● Connected" : "Not connected");
                st.ForeColor = on ? Theme.Good : Theme.FgMuted;
                if (p.Id == keep) it.Selected = true;
                lv.Items.Add(it);
            }
            lv.EndUpdate();
            UpdateButtons();
        }

        void UpdateButtons()
        {
            var p = Selected();
            RemoteClient c = null;
            bool on = p != null && clients.TryGetValue(p.Id, out c) && c.Connected;
            btnConnect.Text = on ? "Disconnect" : "Connect";
            btnConnect.Enabled = p != null;
        }

        void AddPanel()
        {
            var p = new RemotePanelConn { Id = Guid.NewGuid().ToString("N") };
            using (var d = new PanelConnDialog(p, true))
                if (d.ShowDialog(main) != DialogResult.OK) return;
            main.Cfg.RemotePanels.Add(p);
            main.Cfg.Save();
            shownId = p.Id;
            RefreshList();
        }

        void EditPanel()
        {
            var p = Selected();
            if (p == null) return;
            using (var d = new PanelConnDialog(p, false))
                if (d.ShowDialog(main) != DialogResult.OK) return;
            main.Cfg.Save();
            RefreshList();
        }

        void RemovePanel()
        {
            var p = Selected();
            if (p == null) return;
            if (MessageBox.Show(main, "Remove the panel '" + p.Name + "' from this list?", "Remote panels", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            RemoteClient c;
            if (clients.TryGetValue(p.Id, out c)) { c.Close(); clients.Remove(p.Id); }
            main.Cfg.RemotePanels.Remove(p);
            main.Cfg.Save();
            if (shownId == p.Id) { shownId = ""; ShowIntro(); }
            RefreshList();
        }

        // ---------- connecting ----------

        async void ConnectOrDisconnect()
        {
            var p = Selected();
            if (p == null) return;
            RemoteClient existing;
            if (clients.TryGetValue(p.Id, out existing) && existing.Connected)
            {
                existing.Close();
                return;
            }
            btnConnect.Enabled = false;
            try
            {
                if (string.IsNullOrEmpty(p.Thumb))
                {
                    // the first time: show the fingerprint of the certificate and ask if you trust it
                    string thumb = null;
                    string err = await RemoteClient.ProbeAsync(p.Host, p.Port, t => thumb = t);
                    if (err != null || string.IsNullOrEmpty(thumb))
                    {
                        MessageBox.Show(main, "Could not reach the other panel:\r\n" + err, "Remote panels", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (MessageBox.Show(main,
                        "This is the first time you connect to '" + p.Name + "'.\r\n\r\nThe fingerprint of its certificate is:\r\n" + thumb +
                        "\r\n\r\nCompare it with the fingerprint that the owner sees in Server settings. If they are the same, press Yes to trust it. If you are not sure, press No.",
                        "Trust this panel?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    p.Thumb = thumb;
                    main.Cfg.Save();
                }
                var c = new RemoteClient();
                string error = await c.ConnectAsync(p.Host, p.Port, p.User, p.Password, p.Thumb);
                if (error != null)
                {
                    if (error.StartsWith("The certificate"))
                    {
                        if (MessageBox.Show(main, error + "\r\n\r\nForget the trusted fingerprint of this panel, so you can check and trust it again?", "Remote panels", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                        { p.Thumb = ""; main.Cfg.Save(); }
                    }
                    else MessageBox.Show(main, error, "Remote panels", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                string id = p.Id;
                c.SessionsChanged += () => BeginInvoke(new Action(() => OnSessions(id)));
                c.Picture += (name, jpg, isThumb) => { if (isThumb) BeginInvoke(new Action(() => OnThumb(id, name, jpg))); };
                c.Closed += reason => BeginInvoke(new Action(() => OnClosed(id, reason)));
                clients[id] = c;
                shownId = id;
                RefreshList();
                BuildCards(c, p);
                c.RefreshList();
            }
            finally { btnConnect.Enabled = Selected() != null; }
        }

        void OnClosed(string id, string reason)
        {
            RemoteClient c;
            if (clients.TryGetValue(id, out c)) clients.Remove(id);
            RefreshList();
            if (shownId == id)
            {
                flow.Controls.Clear();
                thumbs.Clear();
                stats.Clear();
                lblHead.Text = "Not connected";
                lblInfo.Text = reason;
            }
        }

        void ShowIntro()
        {
            lblHead.Text = "Control another panel";
            lblInfo.Text = "Add a panel (its address, port, user name and password), connect, and you see and control its sessions here. Others can do the same with yours: Server settings.";
        }

        // ---------- the sessions of the panel you are connected to ----------

        void OnSessions(string id)
        {
            if (id != shownId) return;
            RemoteClient c;
            var p = main.Cfg.RemotePanels.FirstOrDefault(x => x.Id == id);
            if (!clients.TryGetValue(id, out c) || p == null) return;
            var names = c.Sessions.Select(s => s.Name).ToList();
            if (!names.SequenceEqual(thumbs.Keys.ToList())) { BuildCards(c, p); return; }
            foreach (var s in c.Sessions)
            {
                Label l;
                if (stats.TryGetValue(s.Name, out l)) l.Text = StatText(s);
            }
        }

        static string StatText(RemoteSessionInfo s)
        {
            if (!s.Online) return s.Status;
            return "CPU " + (s.Cpu >= 0 ? s.Cpu.ToString("0") + "%" : "–") + "   RAM " + (s.Ram >= 0 ? s.Ram.ToString("0") + "%" : "–") + (s.Fps >= 0 ? "   FPS " + s.Fps.ToString("0") : "");
        }

        void BuildCards(RemoteClient c, RemotePanelConn p)
        {
            flow.SuspendLayout();
            foreach (var ctl in flow.Controls.Cast<Control>().ToList()) { flow.Controls.Remove(ctl); ctl.Dispose(); }
            thumbs.Clear();
            stats.Clear();
            lblHead.Text = p.Name + "   –   " + c.Sessions.Count + " session" + (c.Sessions.Count == 1 ? "" : "s");
            lblInfo.Text = "Logged in as " + c.UserName + " (role " + c.Role + "): you may " + Perm.Summary(c.Perms) + ".";
            foreach (var s in c.Sessions) flow.Controls.Add(Card(c, s));
            if (c.Sessions.Count == 0)
                flow.Controls.Add(new Label { Text = c.Can(Perm.View) ? "This panel has no sessions you may see." : "Your role does not allow seeing the sessions.", ForeColor = Theme.FgMuted, AutoSize = true, BackColor = Color.Transparent });
            flow.ResumeLayout();
            if (c.Can(Perm.Screens)) foreach (var s in c.Sessions) c.RequestThumb(s.Name);
        }

        Control Card(RemoteClient c, RemoteSessionInfo s)
        {
            var card = new RoundedPanel { Width = 268, Height = 236, Margin = new Padding(0, 0, 14, 14) };
            card.Controls.Add(new Label { Text = (s.Pinned ? "★ " : "") + s.Name, Font = Theme.UI(10.5f, FontStyle.Bold), ForeColor = Theme.Fg, AutoEllipsis = true, AutoSize = false, Location = new Point(14, 10), Size = new Size(240, 22), BackColor = Color.Transparent });
            var st = new Label { Text = StatText(s), ForeColor = Theme.FgMuted, AutoSize = false, Location = new Point(14, 33), Size = new Size(240, 20), BackColor = Color.Transparent };
            card.Controls.Add(st);
            stats[s.Name] = st;
            var pic = new PictureBox { Location = new Point(14, 58), Size = new Size(240, 136), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Theme.Well, Cursor = Cursors.Hand };
            using (var rp = Rounded.Path(new Rectangle(0, 0, pic.Width, pic.Height), 10)) pic.Region = new Region(rp);
            string name = s.Name;
            pic.Click += (a, b) => OpenViewer(c, name);
            card.Controls.Add(pic);
            thumbs[s.Name] = pic;
            var open = UI.Btn(card, "Open", 14, 200, 92, true);
            open.Enabled = c.Can(Perm.Screens);
            open.Click += (a, b) => OpenViewer(c, name);
            var more = UI.Btn(card, "More ▾", 114, 200, 92, false);
            more.Click += (a, b) => ShowMore(c, name, more);
            return card;
        }

        void OnThumb(string id, string name, byte[] jpg)
        {
            if (id != shownId) return;
            PictureBox pb;
            if (!thumbs.TryGetValue(name, out pb)) return;
            try
            {
                using (var ms = new MemoryStream(jpg))
                using (var img = Image.FromStream(ms))
                {
                    var old = pb.Image;
                    pb.Image = new Bitmap(img);
                    if (old != null) old.Dispose();
                }
            }
            catch { }
        }

        void Poll()
        {
            if (!Visible) return;
            RemoteClient c;
            if (shownId.Length == 0 || !clients.TryGetValue(shownId, out c) || !c.Connected) return;
            c.RefreshList();
            if (c.Can(Perm.Screens)) foreach (var s in c.Sessions.ToList()) c.RequestThumb(s.Name);
        }

        void OpenViewer(RemoteClient c, string session)
        {
            if (!c.Connected) return;
            var info = c.Sessions.FirstOrDefault(x => x.Name == session);
            if (info == null) return;
            new RemoteViewerForm(main, c, info).Show(main);
        }

        // the menu with the actions on a session
        void ShowMore(RemoteClient c, string name, Control anchor)
        {
            var m = Theme.MakeMenu();
            if (c.Can(Perm.Connect))
            {
                m.Items.Add("Connect", null, (a, b) => Do(c, name, "connect", false));
                m.Items.Add("Disconnect", null, (a, b) => Do(c, name, "disconnect", false));
                m.Items.Add("Reconnect", null, (a, b) => Do(c, name, "reconnect", false));
            }
            if (c.Can(Perm.Power))
            {
                if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Turn on (Wake-on-LAN)", null, (a, b) => Do(c, name, "wol", false));
                m.Items.Add("Restart the PC", null, (a, b) => Do(c, name, "restart", true));
                m.Items.Add("Shut down the PC", null, (a, b) => Do(c, name, "shutdown", true));
            }
            if (c.Can(Perm.FreeCmd))
            {
                if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Run a command on the PC…", null, async (a, b) =>
                {
                    string text = PromptDialog.Ask(main, "Run a command", "The command to run on the PC of '" + name + "' (in the background)", "");
                    if (string.IsNullOrWhiteSpace(text)) return;
                    string err = await c.ActAsync(name, "exec", null, text.Trim());
                    MessageBox.Show(main, err == null ? "Started." : err, "Run a command", MessageBoxButtons.OK, err == null ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                });
            }
            if (m.Items.Count == 0) m.Items.Add("Your role has no actions here").Enabled = false;
            m.Show(anchor, new Point(0, anchor.Height));
        }

        async void Do(RemoteClient c, string name, string action, bool confirm)
        {
            if (confirm && MessageBox.Show(main, "Really " + (action == "restart" ? "restart" : "shut down") + " the PC of '" + name + "'?", "Remote panels", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string err = await c.ActAsync(name, action);
            if (err != null) MessageBox.Show(main, err, "Remote panels", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            c.RefreshList();
        }
    }
}
