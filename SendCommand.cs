using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RdpPanel
{
    // send a command (or typed text) to one or more sessions
    class SendCommandDialog : Form
    {
        readonly MainForm main;
        readonly List<SessionTile> tiles;
        readonly CheckedListBox clb = new CheckedListBox { CheckOnClick = true, BorderStyle = BorderStyle.None, IntegralHeight = false };
        readonly ComboBox cmbSaved = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly RadioButton rbBackground = new RadioButton { Text = "Run on the PC, in the background", AutoSize = true, Checked = true };
        readonly RadioButton rbVisible = new RadioButton { Text = "Run on the PC, visible in the session (experimental)", AutoSize = true };
        readonly RadioButton rbType = new RadioButton { Text = "Type into the session", AutoSize = true };
        readonly TextBox txt = new TextBox { Multiline = true };
        readonly CheckBox chkEnter = new CheckBox { Text = "Press Enter after typing", AutoSize = true, Checked = true };
        readonly CheckBox chkDiscord = new CheckBox { Text = "Allow this saved command from Discord (/run)", AutoSize = true };
        readonly ListBox results = new ListBox { BorderStyle = BorderStyle.None, IntegralHeight = false };
        readonly Button btnSend;
        bool filling;

        public SendCommandDialog(MainForm main, SessionTile start)
        {
            this.main = main;
            tiles = main.Tiles.ToList();
            UI.Init(this, "Send a command to sessions", 660, 800);
            AutoScroll = true;

            UI.Lbl(this, "1. Which sessions?", 16, 12, 400, false).Font = Theme.UI(10f, FontStyle.Bold);
            clb.BackColor = Theme.Raised;
            clb.ForeColor = Theme.Fg;
            clb.Font = Theme.UI(9.5f);
            clb.SetBounds(16, 40, 470, 130);
            foreach (var t in tiles) clb.Items.Add(t.Config.Name + "   (" + t.Config.Host + ")" + (t.Online ? "" : "   – offline"), start != null && t == start);
            Controls.Add(clb);
            var all = UI.Btn(this, "All", 500, 40, 70, false);
            all.Click += (s, e) => { for (int i = 0; i < clb.Items.Count; i++) clb.SetItemChecked(i, true); };
            var none = UI.Btn(this, "None", 574, 40, 70, false);
            none.Click += (s, e) => { for (int i = 0; i < clb.Items.Count; i++) clb.SetItemChecked(i, false); };
            var online = UI.Btn(this, "Online", 500, 76, 144, false);
            online.Click += (s, e) => { for (int i = 0; i < clb.Items.Count; i++) clb.SetItemChecked(i, tiles[i].Online); };

            UI.Lbl(this, "2. What?", 16, 184, 400, false).Font = Theme.UI(10f, FontStyle.Bold);
            UI.Lbl(this, "Saved", 16, 218, 60, true);
            UI.Put(this, cmbSaved, 76, 214, 250);
            var save = UI.Btn(this, "Save as…", 338, 211, 100, false);
            save.Click += (s, e) => SaveAs();
            var del = UI.Btn(this, "Delete", 446, 211, 90, false);
            del.Click += (s, e) => DeleteSaved();
            FillSaved(null);
            cmbSaved.SelectedIndexChanged += (s, e) => LoadSaved();

            rbBackground.Location = new Point(16, 258);
            rbVisible.Location = new Point(16, 284);
            rbType.Location = new Point(16, 310);
            foreach (var rb in new[] { rbBackground, rbVisible, rbType }) { rb.ForeColor = Theme.Fg; Controls.Add(rb); rb.CheckedChanged += (s, e) => UpdateMode(); }

            txt.Height = 90;
            UI.Put(this, txt, 16, 342, 628);
            chkEnter.Location = new Point(16, 446);
            chkEnter.ForeColor = Theme.Fg;
            Controls.Add(chkEnter);
            chkDiscord.Location = new Point(16, 472);
            chkDiscord.ForeColor = Theme.Fg;
            Controls.Add(chkDiscord);
            UI.Lbl(this, "Run on the PC needs the admin account in the session settings and runs without a window. To see something in the session use the second choice, or type it in (a US keyboard is assumed).", 16, 500, 628, true).Height = 52;

            UI.Lbl(this, "Keys into the session", 16, 558, 300, false).Font = Theme.UI(10f, FontStyle.Bold);
            int bx = 16;
            foreach (var k in new[] { new[] { "Win+R", "win-r" }, new[] { "Task manager", "task" }, new[] { "Ctrl+Alt+End", "cad" }, new[] { "Alt+Tab", "alttab" }, new[] { "Esc", "esc" }, new[] { "Enter", "enter" } })
            {
                string key = k[1];
                var b = UI.Btn(this, k[0], bx, 588, k[0].Length > 8 ? 120 : 86, false);
                b.Click += async (s, e) => await SendKey(key);
                bx += (k[0].Length > 8 ? 120 : 86) + 6;
            }

            UI.Lbl(this, "Result", 16, 636, 300, false).Font = Theme.UI(10f, FontStyle.Bold);
            results.BackColor = Theme.Raised;
            results.ForeColor = Theme.Fg;
            results.Font = Theme.UI(9.5f);
            results.SetBounds(16, 664, 628, 90);
            Controls.Add(results);

            btnSend = UI.Btn(this, "Send", 436, 760, 100, true);
            var close = UI.Btn(this, "Close", 544, 760, 100, false);
            btnSend.Click += async (s, e) => await SendNow();
            close.Click += (s, e) => Close();
            CancelButton = close;
            AutoScrollMinSize = new Size(0, 810);
            UpdateMode();
        }

        int Mode { get { return rbType.Checked ? 2 : rbVisible.Checked ? 1 : 0; } }

        void UpdateMode()
        {
            chkEnter.Enabled = rbType.Checked;
            chkDiscord.Enabled = !rbType.Checked;
        }

        List<SessionTile> Chosen()
        {
            var l = new List<SessionTile>();
            for (int i = 0; i < clb.Items.Count; i++) if (clb.GetItemChecked(i)) l.Add(tiles[i]);
            return l;
        }

        // ---------- saved commands ----------

        void FillSaved(string select)
        {
            filling = true;
            cmbSaved.Items.Clear();
            cmbSaved.Items.Add("(new)");
            foreach (var c in main.Cfg.Commands) cmbSaved.Items.Add(c.Name);
            int idx = select == null ? 0 : cmbSaved.Items.IndexOf(select);
            cmbSaved.SelectedIndex = idx < 0 ? 0 : idx;
            filling = false;
        }

        SavedCommand CurrentSaved()
        {
            int i = cmbSaved.SelectedIndex;
            return i <= 0 || i - 1 >= main.Cfg.Commands.Count ? null : main.Cfg.Commands[i - 1];
        }

        void LoadSaved()
        {
            if (filling) return;
            var c = CurrentSaved();
            if (c == null) return;
            txt.Text = c.Text;
            rbBackground.Checked = c.Mode == 0;
            rbVisible.Checked = c.Mode == 1;
            rbType.Checked = c.Mode == 2;
            chkEnter.Checked = c.PressEnter;
            chkDiscord.Checked = c.Discord;
        }

        void SaveAs()
        {
            if (txt.Text.Trim().Length == 0) { MessageBox.Show(this, "Type the command first.", "Send a command", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            var cur = CurrentSaved();
            string name = PromptDialog.Ask(this, "Save the command", "A name for this command (for example: Close Roblox)", cur == null ? "" : cur.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            var c = main.Cfg.Commands.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (c == null)
            {
                c = new SavedCommand { Id = Guid.NewGuid().ToString("N").Substring(0, 8) };
                main.Cfg.Commands.Add(c);
            }
            c.Name = name;
            c.Text = txt.Text.Trim();
            c.Mode = Mode;
            c.PressEnter = chkEnter.Checked;
            c.Discord = chkDiscord.Checked && Mode != 2;
            main.Cfg.Save();
            FillSaved(name);
        }

        void DeleteSaved()
        {
            var c = CurrentSaved();
            if (c == null) return;
            if (MessageBox.Show(this, "Delete the saved command '" + c.Name + "'?", "Send a command", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            main.Cfg.Commands.Remove(c);
            main.Cfg.Save();
            FillSaved(null);
        }

        // ---------- sending ----------

        void Add(string line)
        {
            results.Items.Add(line);
            results.TopIndex = Math.Max(0, results.Items.Count - 1);
        }

        async Task SendKey(string key)
        {
            var list = Chosen();
            if (list.Count == 0) { MessageBox.Show(this, "Tick at least one session.", "Send a command", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            foreach (var t in list)
            {
                string err;
                switch (key)
                {
                    case "win-r": err = await t.SendCombo(0x15B, 0x13); break;
                    case "task": err = await t.SendCombo(0x1D, 0x2A, 0x01); break;
                    case "cad": err = await t.SendCombo(0x1D, 0x38, 0x14F); break;
                    case "alttab": err = await t.SendCombo(0x38, 0x0F); break;
                    case "esc": err = await t.SendCombo(0x01); break;
                    default: err = await t.SendCombo(0x1C); break;
                }
                Add(t.Config.Name + ": " + (err == null ? "key sent" : err));
            }
        }

        async Task SendNow()
        {
            var list = Chosen();
            string text = txt.Text.Trim();
            if (list.Count == 0) { MessageBox.Show(this, "Tick at least one session.", "Send a command", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (text.Length == 0) { MessageBox.Show(this, "Type the command or the text first.", "Send a command", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            int mode = Mode;
            string what = mode == 2 ? "type this into" : "run this on the PC of";
            if (MessageBox.Show(this, "Really " + what + " " + list.Count + " session(s)?\r\n\r\n" + (text.Length > 300 ? text.Substring(0, 300) + "…" : text), "Send a command",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            btnSend.Enabled = false;
            results.Items.Clear();
            foreach (var t in list)
            {
                string name = t.Config.Name;
                string line;
                if (mode == 2)
                {
                    string err = await t.TypeText(text, chkEnter.Checked);
                    line = name + ": " + (err == null ? "typed" : err);
                }
                else
                {
                    var r = await RemoteCommand.RunOnSession(t.Config, text, mode == 1);
                    line = name + ": " + (r.Error == null ? "started" + (r.Pid > 0 ? " (process " + r.Pid + ")" : "") : r.Error);
                }
                Add(line);
                string logText = (mode == 2 ? "typed: " : mode == 1 ? "run (visible): " : "run: ") + (text.Length > 200 ? text.Substring(0, 200) + "…" : text) + "  →  " + line.Substring(name.Length + 2);
                LogService.Write(name, "Command", logText, 0);
                if (list.Count > 1) await Task.Delay(300);
            }
            btnSend.Enabled = true;
        }
    }
}
