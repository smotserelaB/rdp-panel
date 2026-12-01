using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RdpPanel
{
    // add or change a user who may log in to this panel
    class RemoteUserDialog : Form
    {
        readonly TextBox txtName = new TextBox();
        readonly TextBox txtPass = new TextBox { UseSystemPasswordChar = true };
        readonly TextBox txtPass2 = new TextBox { UseSystemPasswordChar = true };
        readonly ComboBox cmbRole = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly CheckBox chkOn = new CheckBox { Text = "This user may log in", AutoSize = true, Checked = true };

        public RemoteUserDialog(MainForm main, RemoteUser u, bool isNew)
        {
            UI.Init(this, isNew ? "Add a user" : "Change the user", 520, 440);
            UI.Lbl(this, "User name", 20, 22, 150, false);
            UI.Put(this, txtName, 180, 18, 310);
            UI.Lbl(this, isNew ? "Password" : "New password", 20, 66, 150, false);
            UI.Put(this, txtPass, 180, 62, 310);
            UI.Lbl(this, "Password again", 20, 110, 150, false);
            UI.Put(this, txtPass2, 180, 106, 310);
            UI.Lbl(this, "Role", 20, 154, 150, false);
            foreach (var r in main.Cfg.RemoteRoles) cmbRole.Items.Add(r.Name);
            UI.Put(this, cmbRole, 180, 150, 310);
            chkOn.Location = new Point(180, 196);
            chkOn.ForeColor = Theme.Fg;
            Controls.Add(chkOn);
            UI.Lbl(this, isNew
                ? "Use a long password (at least 10 characters) that you use nowhere else: the panel can be reached from the internet. Give the user name and password to the person yourself."
                : "Leave the password empty to keep the old one.", 20, 236, 470, true).Height = 70;

            txtName.Text = u.Name;
            txtName.Enabled = isNew;
            chkOn.Checked = u.Enabled;
            int ri = cmbRole.Items.IndexOf(u.Role);
            cmbRole.SelectedIndex = ri >= 0 ? ri : Math.Max(0, cmbRole.Items.IndexOf("Viewer"));

            var ok = UI.Btn(this, "Save", 280, 360, 100, true);
            var cancel = UI.Btn(this, "Cancel", 388, 360, 102, false);
            ok.Click += (s, e) =>
            {
                string name = txtName.Text.Trim();
                if (name.Length == 0) { MessageBox.Show(this, "Fill in a user name.", "User", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                if (isNew && main.Cfg.RemoteUsers.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                { MessageBox.Show(this, "There is already a user with this name.", "User", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                bool setPass = isNew || txtPass.Text.Length > 0;
                if (setPass)
                {
                    if (txtPass.Text.Length < 10) { MessageBox.Show(this, "The password must be at least 10 characters.", "User", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                    if (txtPass.Text != txtPass2.Text) { MessageBox.Show(this, "The two passwords are not the same.", "User", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                    if (string.Equals(txtPass.Text, name, StringComparison.OrdinalIgnoreCase)) { MessageBox.Show(this, "The password may not be the same as the user name.", "User", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                }
                u.Name = name;
                if (setPass) { u.Salt = RemoteCrypto.NewSalt(); u.Hash = RemoteCrypto.HashPassword(txtPass.Text, u.Salt); }
                u.Role = cmbRole.SelectedItem as string ?? "Viewer";
                u.Enabled = chkOn.Checked;
                DialogResult = DialogResult.OK;
            };
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; };
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }

    // add or change a role: what it may do, and on which sessions
    class RemoteRoleDialog : Form
    {
        readonly TextBox txtName = new TextBox();
        readonly CheckedListBox perms = new CheckedListBox { CheckOnClick = true, BorderStyle = BorderStyle.None, IntegralHeight = false };
        readonly RadioButton rbAll = new RadioButton { Text = "All sessions", AutoSize = true, Checked = true };
        readonly RadioButton rbSome = new RadioButton { Text = "Only these sessions:", AutoSize = true };
        readonly CheckedListBox sess = new CheckedListBox { CheckOnClick = true, BorderStyle = BorderStyle.None, IntegralHeight = false };

        public RemoteRoleDialog(MainForm main, RemoteRole r, bool isNew)
        {
            UI.Init(this, isNew ? "Add a role" : "Change the role", 560, 700);
            UI.Lbl(this, "Name of the role", 20, 22, 180, false);
            UI.Put(this, txtName, 200, 18, 330);
            txtName.Text = r.Name;
            txtName.Enabled = isNew;

            UI.Lbl(this, "What may this role do?", 20, 66, 400, false).Font = Theme.UI(10f, FontStyle.Bold);
            perms.BackColor = Theme.Raised;
            perms.ForeColor = Theme.Fg;
            perms.Font = Theme.UI(9.5f);
            perms.SetBounds(20, 96, 510, 250);
            foreach (var p in Perm.List) perms.Items.Add(p.Value, (r.Perms & p.Key) != 0);
            Controls.Add(perms);

            UI.Lbl(this, "On which sessions?", 20, 360, 400, false).Font = Theme.UI(10f, FontStyle.Bold);
            rbAll.Location = new Point(20, 392); rbAll.ForeColor = Theme.Fg; Controls.Add(rbAll);
            rbSome.Location = new Point(20, 418); rbSome.ForeColor = Theme.Fg; Controls.Add(rbSome);
            sess.BackColor = Theme.Raised;
            sess.ForeColor = Theme.Fg;
            sess.Font = Theme.UI(9.5f);
            sess.SetBounds(20, 448, 510, 150);
            foreach (var t in main.Tiles.ToList()) sess.Items.Add(t.Config.Name, r.Sessions != null && r.Sessions.Contains(t.Config.Name));
            Controls.Add(sess);
            bool some = r.Sessions != null && r.Sessions.Count > 0;
            rbAll.Checked = !some;
            rbSome.Checked = some;
            sess.Enabled = some;
            rbSome.CheckedChanged += (s, e) => sess.Enabled = rbSome.Checked;

            var ok = UI.Btn(this, "Save", 310, 616, 100, true);
            var cancel = UI.Btn(this, "Cancel", 418, 616, 112, false);
            ok.Click += (s, e) =>
            {
                string name = txtName.Text.Trim();
                if (name.Length == 0) { MessageBox.Show(this, "Fill in a name.", "Role", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                if (isNew && main.Cfg.RemoteRoles.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                { MessageBox.Show(this, "There is already a role with this name.", "Role", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                int mask = 0;
                for (int i = 0; i < Perm.List.Length; i++) if (perms.GetItemChecked(i)) mask |= Perm.List[i].Key;
                if (mask != 0 && (mask & Perm.View) == 0) mask |= Perm.View;   // without seeing the sessions nothing else makes sense
                r.Name = name;
                r.Perms = mask;
                r.Sessions = new List<string>();
                if (rbSome.Checked)
                    for (int i = 0; i < sess.Items.Count; i++) if (sess.GetItemChecked(i)) r.Sessions.Add((string)sess.Items[i]);
                DialogResult = DialogResult.OK;
            };
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; };
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }

    // the settings of the server of this panel: on or off, port, users, roles and who is connected
    class RemoteServerDialog : Form
    {
        readonly MainForm main;
        readonly Panel pServer = new Panel(), pUsers = new Panel(), pRoles = new Panel(), pActivity = new Panel();
        readonly CheckBox chkOn = new CheckBox { Text = "Allow other panels to connect to this panel", AutoSize = true };
        readonly NumBox numPort = new NumBox { Minimum = 1024, Maximum = 65535, ThousandsSeparator = false };
        readonly Label lblStatus = new Label();
        readonly TextBox txtThumb = new TextBox { ReadOnly = true };
        readonly ListView lvUsers = UI.NewList();
        readonly ListView lvRoles = UI.NewList();
        readonly ListView lvNow = UI.NewList();
        readonly ListView lvAudit = UI.NewList();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 2000 };
        bool loading;

        public RemoteServerDialog(MainForm main)
        {
            this.main = main;
            main.Cfg.EnsureRemoteRoles();
            UI.Init(this, "Server settings – other panels connecting to this panel", 960, 700);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;

            var tabs = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = Theme.Bg };
            var names = new[] { "Server", "Users", "Roles", "Activity" };
            var panels = new[] { pServer, pUsers, pRoles, pActivity };
            var buttons = new List<Button>();
            Action<int> choose = k =>
            {
                for (int j = 0; j < 4; j++) { panels[j].Visible = j == k; buttons[j].BackColor = j == k ? Theme.Accent : Theme.Raised; buttons[j].ForeColor = j == k ? Color.White : Theme.Fg; }
                Refill();
            };
            for (int i = 0; i < 4; i++)
            {
                int k = i;
                var b = UI.Btn(tabs, names[i], 16 + i * 130, 10, 120, false);
                buttons.Add(b);
                b.Click += (s, e) => choose(k);
            }
            foreach (var p in panels) { p.Dock = DockStyle.Fill; p.BackColor = Theme.Bg; p.Visible = false; p.Padding = new Padding(16); Controls.Add(p); }
            Controls.Add(tabs);

            BuildServer();
            BuildUsers();
            BuildRoles();
            BuildActivity();
            choose(0);
            timer.Tick += (s, e) => { if (pActivity.Visible || pServer.Visible) Refill(); };
            timer.Start();
            FormClosed += (s, e) => timer.Dispose();
        }

        // ---------- server ----------

        void BuildServer()
        {
            chkOn.Location = new Point(20, 20);
            chkOn.ForeColor = Theme.Fg;
            chkOn.Font = Theme.UI(10.5f, FontStyle.Bold);
            pServer.Controls.Add(chkOn);
            UI.Lbl(pServer, "Port", 20, 70, 60, false);
            UI.Put(pServer, numPort, 80, 66, 100);
            var apply = UI.Btn(pServer, "Apply port", 196, 62, 120, false);
            apply.Click += (s, e) => ApplyPort();
            lblStatus.SetBounds(20, 106, 880, 24);
            lblStatus.BackColor = Color.Transparent;
            lblStatus.ForeColor = Theme.FgMuted;
            pServer.Controls.Add(lblStatus);

            UI.Lbl(pServer, "Fingerprint of the certificate of this panel", 20, 150, 500, false).Font = Theme.UI(10f, FontStyle.Bold);
            UI.Lbl(pServer, "The person who connects sees this fingerprint the first time and compares it with the one here. That way they know they are connecting to this panel.", 20, 176, 880, true).Height = 36;
            txtThumb.SetBounds(20, 216, 860, 26);
            txtThumb.BackColor = Theme.Raised;
            txtThumb.ForeColor = Theme.Fg;
            txtThumb.Font = new Font("Consolas", 9.5f);
            pServer.Controls.Add(txtThumb);
            var copy = UI.Btn(pServer, "Copy", 20, 256, 100, false);
            copy.Click += (s, e) => { try { Clipboard.SetText(txtThumb.Text); } catch { } };
            var renew = UI.Btn(pServer, "New certificate…", 130, 256, 170, false);
            renew.Click += (s, e) =>
            {
                if (MessageBox.Show(this, "Make a new certificate? Everyone who connected before has to trust the new fingerprint again.", "Server", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                main.Remote.NewCertificate();
                Refill();
            };

            UI.Lbl(pServer, "How others reach this panel", 20, 310, 500, false).Font = Theme.UI(10f, FontStyle.Bold);
            UI.Lbl(pServer,
                "• Over the internet: forward the port above in your router to this PC (TCP), and give the other person your public address and the port. Windows may ask once if the panel may use the network: allow it.\r\n" +
                "• Safer: use a VPN or a tool such as Tailscale, so the port does not have to be open to the whole internet.\r\n" +
                "• Every login and every action is written in the log (tab Activity). After 5 wrong logins an address is blocked for 10 minutes.\r\n" +
                "• Passwords of your sessions and admin accounts are never sent to the other panel.", 20, 340, 880, true).Height = 150;
            chkOn.CheckedChanged += (s, e) => { if (!loading) ToggleServer(); };
        }

        void ToggleServer()
        {
            if (chkOn.Checked)
            {
                if (main.Cfg.RemoteUsers.Count == 0)
                {
                    MessageBox.Show(this, "Make at least one user first (tab Users), otherwise nobody can log in.", "Server", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    loading = true; chkOn.Checked = false; loading = false;
                    return;
                }
                if (MessageBox.Show(this, "Other panels will be able to see and control the sessions of this panel, with the roles you gave them. Use long passwords. Continue?", "Server", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                { loading = true; chkOn.Checked = false; loading = false; return; }
                main.Cfg.RemoteServerOn = true;
                main.Cfg.Save();
                if (!main.Remote.Start())
                {
                    MessageBox.Show(this, "The server could not start: " + main.Remote.LastError + "\r\n(Is the port already used by another program?)", "Server", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    main.Cfg.RemoteServerOn = false;
                    main.Cfg.Save();
                    loading = true; chkOn.Checked = false; loading = false;
                }
            }
            else
            {
                main.Cfg.RemoteServerOn = false;
                main.Cfg.Save();
                main.Remote.Stop();
            }
            Refill();
        }

        void ApplyPort()
        {
            main.Cfg.RemotePort = (int)numPort.Value;
            main.Cfg.Save();
            if (main.Remote.Running) { main.Remote.Stop(); main.Remote.Start(); }
            Refill();
        }

        // ---------- users ----------

        void BuildUsers()
        {
            lvUsers.Columns.Add("User name", 220);
            lvUsers.Columns.Add("Role", 160);
            lvUsers.Columns.Add("May log in", 120);
            lvUsers.Dock = DockStyle.Fill;
            var bar = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Theme.Bg };
            var add = UI.Btn(bar, "Add user…", 0, 10, 130, true);
            add.Click += (s, e) =>
            {
                var u = new RemoteUser();
                using (var d = new RemoteUserDialog(main, u, true)) if (d.ShowDialog(this) != DialogResult.OK) return;
                main.Cfg.RemoteUsers.Add(u);
                main.Cfg.Save();
                RemoteAudit.Add("", "", "user '" + u.Name + "' made");
                Refill();
            };
            var edit = UI.Btn(bar, "Change…", 140, 10, 120, false);
            edit.Click += (s, e) =>
            {
                var u = lvUsers.SelectedItems.Count == 0 ? null : lvUsers.SelectedItems[0].Tag as RemoteUser;
                if (u == null) return;
                using (var d = new RemoteUserDialog(main, u, false)) if (d.ShowDialog(this) != DialogResult.OK) return;
                main.Cfg.Save();
                RemoteAudit.Add("", "", "user '" + u.Name + "' changed");
                Refill();
            };
            var rem = UI.Btn(bar, "Remove", 270, 10, 110, false);
            rem.Click += (s, e) =>
            {
                var u = lvUsers.SelectedItems.Count == 0 ? null : lvUsers.SelectedItems[0].Tag as RemoteUser;
                if (u == null) return;
                if (MessageBox.Show(this, "Remove the user '" + u.Name + "'?", "Users", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                main.Cfg.RemoteUsers.Remove(u);
                main.Cfg.Save();
                foreach (var c in main.Remote.Clients().Where(x => string.Equals(x.User, u.Name, StringComparison.OrdinalIgnoreCase))) main.Remote.Kick(c);
                RemoteAudit.Add("", "", "user '" + u.Name + "' removed");
                Refill();
            };
            pUsers.Controls.Add(lvUsers);
            pUsers.Controls.Add(bar);
        }

        // ---------- roles ----------

        void BuildRoles()
        {
            lvRoles.Columns.Add("Role", 150);
            lvRoles.Columns.Add("May do", 480);
            lvRoles.Columns.Add("Sessions", 200);
            lvRoles.Dock = DockStyle.Fill;
            var bar = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Theme.Bg };
            var add = UI.Btn(bar, "Add role…", 0, 10, 130, true);
            add.Click += (s, e) =>
            {
                var r = new RemoteRole { Perms = Perm.View | Perm.Screens };
                using (var d = new RemoteRoleDialog(main, r, true)) if (d.ShowDialog(this) != DialogResult.OK) return;
                main.Cfg.RemoteRoles.Add(r);
                main.Cfg.Save();
                Refill();
            };
            var edit = UI.Btn(bar, "Change…", 140, 10, 120, false);
            edit.Click += (s, e) =>
            {
                var r = lvRoles.SelectedItems.Count == 0 ? null : lvRoles.SelectedItems[0].Tag as RemoteRole;
                if (r == null) return;
                if (r.Name == "Admin") { MessageBox.Show(this, "The role Admin cannot be changed: it keeps you from locking yourself out.", "Roles", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                using (var d = new RemoteRoleDialog(main, r, false)) if (d.ShowDialog(this) != DialogResult.OK) return;
                main.Cfg.Save();
                Refill();
            };
            var rem = UI.Btn(bar, "Remove", 270, 10, 110, false);
            rem.Click += (s, e) =>
            {
                var r = lvRoles.SelectedItems.Count == 0 ? null : lvRoles.SelectedItems[0].Tag as RemoteRole;
                if (r == null) return;
                if (r.Name == "Admin") { MessageBox.Show(this, "The role Admin cannot be removed.", "Roles", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                if (main.Cfg.RemoteUsers.Any(u => string.Equals(u.Role, r.Name, StringComparison.OrdinalIgnoreCase)))
                { MessageBox.Show(this, "There are users with this role. Give them another role first.", "Roles", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                main.Cfg.RemoteRoles.Remove(r);
                main.Cfg.Save();
                Refill();
            };
            pRoles.Controls.Add(lvRoles);
            pRoles.Controls.Add(bar);
        }

        // ---------- activity ----------

        void BuildActivity()
        {
            var top = new Panel { Dock = DockStyle.Top, Height = 220, BackColor = Theme.Bg };
            top.Controls.Add(new Label { Text = "Connected now", Font = Theme.UI(10f, FontStyle.Bold), ForeColor = Theme.Fg, AutoSize = true, Location = new Point(0, 0), BackColor = Color.Transparent });
            lvNow.Columns.Add("User", 150);
            lvNow.Columns.Add("From", 150);
            lvNow.Columns.Add("Since", 120);
            lvNow.Columns.Add("Watches", 200);
            lvNow.SetBounds(0, 28, 760, 140);
            lvNow.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            top.Controls.Add(lvNow);
            var kick = UI.Btn(top, "Disconnect this user", 0, 176, 200, false);
            kick.Click += (s, e) =>
            {
                var c = lvNow.SelectedItems.Count == 0 ? null : lvNow.SelectedItems[0].Tag as RemoteClientInfo;
                if (c != null) { main.Remote.Kick(c); Refill(); }
            };
            lvAudit.Columns.Add("Time", 120);
            lvAudit.Columns.Add("User", 120);
            lvAudit.Columns.Add("From", 130);
            lvAudit.Columns.Add("What", 520);
            lvAudit.Dock = DockStyle.Fill;
            pActivity.Controls.Add(lvAudit);
            pActivity.Controls.Add(top);
        }

        // ---------- fill the screens ----------

        void Refill()
        {
            loading = true;
            chkOn.Checked = main.Remote.Running;
            numPort.Value = main.Cfg.RemotePort;
            loading = false;
            lblStatus.ForeColor = main.Remote.Running ? Theme.Good : Theme.FgMuted;
            lblStatus.Text = main.Remote.Running ? "● Listening on port " + main.Cfg.RemotePort + ", " + main.Remote.Clients().Count + " connected" : "Off" + (main.Remote.LastError.Length > 0 ? "  –  " + main.Remote.LastError : "");
            if (pServer.Visible) txtThumb.Text = main.Remote.EnsureFingerprint();

            if (pUsers.Visible)
            {
                lvUsers.BeginUpdate();
                lvUsers.Items.Clear();
                foreach (var u in main.Cfg.RemoteUsers.ToList())
                {
                    var it = new ListViewItem(u.Name) { Tag = u };
                    it.SubItems.Add(u.Role);
                    it.SubItems.Add(u.Enabled ? "yes" : "no");
                    lvUsers.Items.Add(it);
                }
                lvUsers.EndUpdate();
            }
            if (pRoles.Visible)
            {
                lvRoles.BeginUpdate();
                lvRoles.Items.Clear();
                foreach (var r in main.Cfg.RemoteRoles.ToList())
                {
                    var it = new ListViewItem(r.Name) { Tag = r };
                    it.SubItems.Add(Perm.Summary(r.Perms));
                    it.SubItems.Add(r.Sessions == null || r.Sessions.Count == 0 ? "all" : string.Join(", ", r.Sessions));
                    lvRoles.Items.Add(it);
                }
                lvRoles.EndUpdate();
            }
            if (pActivity.Visible)
            {
                string sel = lvNow.SelectedItems.Count == 0 ? "" : (lvNow.SelectedItems[0].Tag as RemoteClientInfo)?.User ?? "";
                lvNow.BeginUpdate();
                lvNow.Items.Clear();
                foreach (var c in main.Remote.Clients())
                {
                    var it = new ListViewItem(c.User) { Tag = c, Selected = c.User == sel };
                    it.SubItems.Add(c.Ip);
                    it.SubItems.Add(c.Since.ToString("HH:mm:ss"));
                    it.SubItems.Add(c.Watching);
                    lvNow.Items.Add(it);
                }
                lvNow.EndUpdate();
                lvAudit.BeginUpdate();
                lvAudit.Items.Clear();
                foreach (var a in RemoteAudit.All().Take(200))
                {
                    var it = new ListViewItem(a[0]);
                    it.SubItems.Add(a[1]);
                    it.SubItems.Add(a[2]);
                    it.SubItems.Add(a[3]);
                    lvAudit.Items.Add(it);
                }
                lvAudit.EndUpdate();
            }
        }
    }
}
