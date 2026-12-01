using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RdpPanel
{
    // a session of another panel in a window: you see the screen and use the mouse and the keyboard
    class RemoteViewerForm : Form, IMessageFilter
    {
        readonly MainForm main;
        readonly RemoteClient client;
        readonly string session;
        readonly PictureBox pic = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black, TabStop = true };
        readonly Label lblStatus = new Label();
        readonly CheckBox chkMouse = new CheckBox { Text = "Mouse", AutoSize = true, Checked = true };
        readonly CheckBox chkKeys = new CheckBox { Text = "Keyboard", AutoSize = true, Checked = true };
        readonly ComboBox cmbFps = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly ComboBox cmbQuality = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList };
        DateTime lastMove = DateTime.MinValue;
        int frames;
        DateTime fpsSince = DateTime.Now;
        readonly System.Windows.Forms.Timer statusTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly Action<string, byte[], bool> onPicture;
        readonly Action<string> onClosed;
        bool canControl, canSee;

        public RemoteViewerForm(MainForm main, RemoteClient client, RemoteSessionInfo info)
        {
            this.main = main;
            this.client = client;
            session = info.Name;
            canControl = client.Can(Perm.Control);
            canSee = client.Can(Perm.Screens);

            Text = session + " – remote (" + client.ServerName + ")";
            var icon = Branding.AppIcon;
            if (icon != null) Icon = icon;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Math.Min(1280, Math.Max(800, info.Width > 0 ? info.Width : 1100)), Math.Min(820, Math.Max(540, info.Height > 0 ? info.Height + 56 : 700)));
            ShowInTaskbar = true;
            KeyPreview = false;

            var bar = new Panel { Dock = DockStyle.Top, Height = 52, BackColor = Theme.Surface };
            int x = 10;
            var keys = UI.Btn(bar, "Keys ▾", x, 10, 90, false); x += 98;
            keys.Click += (s, e) => ShowKeysMenu(keys);
            keys.Enabled = canControl;
            var type = UI.Btn(bar, "Type text…", x, 10, 110, false); x += 118;
            type.Click += async (s, e) => await TypeText();
            type.Enabled = client.Can(Perm.FreeCmd);
            var act = UI.Btn(bar, "Session ▾", x, 10, 100, false); x += 108;
            act.Click += (s, e) => ShowSessionMenu(act);

            chkMouse.Location = new Point(x, 16); chkMouse.ForeColor = Theme.Fg; chkMouse.Enabled = canControl; bar.Controls.Add(chkMouse); x += 76;
            chkKeys.Location = new Point(x, 16); chkKeys.ForeColor = Theme.Fg; chkKeys.Enabled = canControl; bar.Controls.Add(chkKeys); x += 92;

            foreach (var f in new[] { "2 fps", "5 fps", "8 fps", "12 fps" }) cmbFps.Items.Add(f);
            cmbFps.SelectedIndex = 1;
            UI.Put(bar, cmbFps, x, 12, 90); x += 100;
            foreach (var q in new[] { "Quality: low", "Quality: medium", "Quality: high" }) cmbQuality.Items.Add(q);
            cmbQuality.SelectedIndex = 1;
            UI.Put(bar, cmbQuality, x, 12, 140); x += 150;
            cmbFps.SelectedIndexChanged += async (s, e) => await Watch();
            cmbQuality.SelectedIndexChanged += async (s, e) => await Watch();

            lblStatus.ForeColor = Theme.FgMuted;
            lblStatus.AutoSize = false;
            lblStatus.SetBounds(x, 16, 260, 22);
            lblStatus.BackColor = Color.Transparent;
            bar.Controls.Add(lblStatus);

            pic.Dock = DockStyle.Fill;
            Controls.Add(pic);
            Controls.Add(bar);

            pic.MouseDown += (s, e) => { pic.Focus(); SendMouse(e.Location, "down", e.Button, 0); };
            pic.MouseUp += (s, e) => SendMouse(e.Location, "up", e.Button, 0);
            pic.MouseMove += (s, e) =>
            {
                if ((DateTime.Now - lastMove).TotalMilliseconds < 30) return;
                lastMove = DateTime.Now;
                SendMouse(e.Location, "move", MouseButtons.None, 0);
            };
            pic.MouseWheel += (s, e) => SendMouse(e.Location, "wheel", MouseButtons.None, e.Delta);

            onPicture = (name, jpg, isThumb) => { if (!isThumb && name == session) BeginInvoke(new Action(() => ShowFrame(jpg))); };
            onClosed = reason => BeginInvoke(new Action(() => { lblStatus.Text = "Disconnected: " + reason; lblStatus.ForeColor = Theme.Bad; }));
            client.Picture += onPicture;
            client.Closed += onClosed;

            statusTimer.Tick += (s, e) =>
            {
                double secs = Math.Max(0.5, (DateTime.Now - fpsSince).TotalSeconds);
                if (client.Connected) { lblStatus.ForeColor = Theme.FgMuted; lblStatus.Text = (frames / secs).ToString("0.0") + " frames per second"; }
                frames = 0;
                fpsSince = DateTime.Now;
            };
            statusTimer.Start();

            Shown += async (s, e) => { Application.AddMessageFilter(this); await Watch(); };
            FormClosed += (s, e) =>
            {
                Application.RemoveMessageFilter(this);
                statusTimer.Dispose();
                client.Picture -= onPicture;
                client.Closed -= onClosed;
                if (client.Connected) client.Unwatch();
                if (pic.Image != null) pic.Image.Dispose();
            };
        }

        async Task Watch()
        {
            if (!canSee || !client.Connected) { lblStatus.Text = "Your role does not allow seeing this screen."; return; }
            int fps = new[] { 2, 5, 8, 12 }[Math.Max(0, cmbFps.SelectedIndex)];
            int idx = Math.Max(0, cmbQuality.SelectedIndex);
            int w = new[] { 800, 1280, 1920 }[idx];
            int q = new[] { 45, 60, 75 }[idx];
            string err = await client.WatchAsync(session, fps, w, q);
            if (err != null) { lblStatus.ForeColor = Theme.Bad; lblStatus.Text = err; }
        }

        void ShowFrame(byte[] jpg)
        {
            try
            {
                using (var ms = new MemoryStream(jpg))
                using (var img = Image.FromStream(ms))
                {
                    var old = pic.Image;
                    pic.Image = new Bitmap(img);
                    if (old != null) old.Dispose();
                }
                frames++;
            }
            catch { }
        }

        // from a point on the picture to 0..1 over the screen of the session
        bool Norm(Point p, out double nx, out double ny)
        {
            nx = ny = 0;
            var img = pic.Image;
            if (img == null) return false;
            float sc = Math.Min((float)pic.ClientSize.Width / img.Width, (float)pic.ClientSize.Height / img.Height);
            float w = img.Width * sc, h = img.Height * sc;
            float ox = (pic.ClientSize.Width - w) / 2f, oy = (pic.ClientSize.Height - h) / 2f;
            nx = (p.X - ox) / w;
            ny = (p.Y - oy) / h;
            return nx >= 0 && nx <= 1 && ny >= 0 && ny <= 1;
        }

        void SendMouse(Point p, string kind, MouseButtons button, int delta)
        {
            if (!canControl || !chkMouse.Checked || !client.Connected) return;
            double nx, ny;
            if (!Norm(p, out nx, out ny)) return;
            string b = button == MouseButtons.Right ? "right" : button == MouseButtons.Middle ? "middle" : "left";
            client.Post(Wire.Msg("mouse", "s", session, "k", kind, "b", b, "x", nx, "y", ny, "d", delta));
        }

        // the keys you press go to the session (the key messages of Windows, with the scan code)
        public bool PreFilterMessage(ref Message msg)
        {
            if (canControl && chkKeys.Checked && client.Connected && pic.Focused && Form.ActiveForm == this &&
                (msg.Msg == 0x100 || msg.Msg == 0x101 || msg.Msg == 0x104 || msg.Msg == 0x105))
            {
                long lp = msg.LParam.ToInt64();
                int scan = (int)((lp >> 16) & 0xFF);
                bool ext = ((lp >> 24) & 1) != 0;
                bool up = msg.Msg == 0x101 || msg.Msg == 0x105;
                client.Post(Wire.Msg("key", "s", session, "scan", scan, "ext", ext, "up", up));
                return true;
            }
            return false;
        }

        async Task SendCombo(params int[] codes)
        {
            foreach (int k in codes) { client.Post(Wire.Msg("key", "s", session, "scan", k & 0xFF, "ext", (k & 0x100) != 0, "up", false)); await Task.Delay(30); }
            await Task.Delay(40);
            foreach (int k in codes.Reverse()) { client.Post(Wire.Msg("key", "s", session, "scan", k & 0xFF, "ext", (k & 0x100) != 0, "up", true)); await Task.Delay(30); }
        }

        void ShowKeysMenu(Control anchor)
        {
            var m = Theme.MakeMenu();
            m.Items.Add("Windows + R", null, async (s, e) => await SendCombo(0x15B, 0x13));
            m.Items.Add("Task manager (Ctrl+Shift+Esc)", null, async (s, e) => await SendCombo(0x1D, 0x2A, 0x01));
            m.Items.Add("Ctrl+Alt+Del (Ctrl+Alt+End)", null, async (s, e) => await SendCombo(0x1D, 0x38, 0x14F));
            m.Items.Add("Alt + Tab", null, async (s, e) => await SendCombo(0x38, 0x0F));
            m.Items.Add("Esc", null, async (s, e) => await SendCombo(0x01));
            m.Items.Add("Enter", null, async (s, e) => await SendCombo(0x1C));
            m.Show(anchor, new Point(0, anchor.Height));
        }

        async Task TypeText()
        {
            string text = PromptDialog.Ask(this, "Type text", "The text to type into '" + session + "' (Enter is pressed after it)", "");
            if (string.IsNullOrEmpty(text)) return;
            string err = await client.TypeAsync(session, text, true);
            lblStatus.ForeColor = err == null ? Theme.FgMuted : Theme.Bad;
            lblStatus.Text = err == null ? "Typed." : err;
        }

        void ShowSessionMenu(Control anchor)
        {
            var m = Theme.MakeMenu();
            if (client.Can(Perm.Connect))
            {
                m.Items.Add("Connect", null, (s, e) => Run("connect", false));
                m.Items.Add("Disconnect", null, (s, e) => Run("disconnect", false));
                m.Items.Add("Reconnect", null, (s, e) => Run("reconnect", false));
            }
            if (client.Can(Perm.Power))
            {
                if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Turn on (Wake-on-LAN)", null, (s, e) => Run("wol", false));
                m.Items.Add("Restart the PC", null, (s, e) => Run("restart", true));
                m.Items.Add("Shut down the PC", null, (s, e) => Run("shutdown", true));
            }
            if (m.Items.Count == 0) m.Items.Add("Your role has no actions here").Enabled = false;
            m.Show(anchor, new Point(0, anchor.Height));
        }

        async void Run(string action, bool confirm)
        {
            if (confirm && MessageBox.Show(this, "Really " + (action == "restart" ? "restart" : "shut down") + " the PC of '" + session + "'?", "Remote", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string err = await client.ActAsync(session, action);
            lblStatus.ForeColor = err == null ? Theme.FgMuted : Theme.Bad;
            lblStatus.Text = err == null ? "Done: " + action : err;
        }
    }
}
