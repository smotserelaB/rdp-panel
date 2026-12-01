using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace RdpPanel
{
    // someone who is connected to this panel
    class RemoteClientInfo
    {
        public string User = "";
        public string Ip = "";
        public DateTime Since = DateTime.Now;
        public string Watching = "";
        public RemoteRole Role;
        public int Perms;
        public TcpClient Tcp;
        public SslStream Stream;
        public readonly SemaphoreSlim WriteLock = new SemaphoreSlim(1, 1);
        public volatile bool Alive = true;
        public CancellationTokenSource WatchCts;
    }

    // what happened on the remote side: logins, actions, failures
    static class RemoteAudit
    {
        static readonly List<string[]> list = new List<string[]>();

        public static void Add(string user, string ip, string text)
        {
            lock (list)
            {
                list.Insert(0, new[] { DateTime.Now.ToString("dd-MM HH:mm:ss"), user, ip, text });
                while (list.Count > 300) list.RemoveAt(list.Count - 1);
            }
            LogService.Write("", "Remote", (user.Length > 0 ? user + " (" + ip + "): " : ip + ": ") + text, 0);
        }

        public static List<string[]> All()
        {
            lock (list) return list.ToList();
        }
    }

    // the server of this panel: other panels log in here (TLS, user name and password, roles)
    class RemoteServer
    {
        readonly MainForm main;
        TcpListener listener;
        X509Certificate2 cert;
        volatile bool running;
        readonly List<RemoteClientInfo> clients = new List<RemoteClientInfo>();
        readonly Dictionary<string, int[]> fails = new Dictionary<string, int[]>();   // ip -> [number of failures, locked until (ticks high), ...]
        readonly Dictionary<string, DateTime> lockedUntil = new Dictionary<string, DateTime>();

        public string LastError = "";
        public bool Running { get { return running; } }
        public string Fingerprint { get { return cert == null ? "" : RemoteCrypto.Thumb(cert); } }

        public RemoteServer(MainForm main) { this.main = main; }

        // the fingerprint can be shown before the server is switched on
        public string EnsureFingerprint()
        {
            if (cert == null)
            {
                try { Cfg.EnsureRemoteRoles(); cert = RemoteCrypto.LoadOrCreateCert(Cfg); } catch { }
            }
            return Fingerprint;
        }

        AppConfig Cfg { get { return main.Cfg; } }

        public List<RemoteClientInfo> Clients()
        {
            lock (clients) return clients.ToList();
        }

        public bool Start()
        {
            if (running) return true;
            try
            {
                Cfg.EnsureRemoteRoles();
                cert = RemoteCrypto.LoadOrCreateCert(Cfg);
                listener = new TcpListener(IPAddress.Any, Cfg.RemotePort);
                listener.Start();
                running = true;
                LastError = "";
                RemoteAudit.Add("", "", "server started on port " + Cfg.RemotePort);
                Task.Run(() => AcceptLoop());
                return true;
            }
            catch (Exception ex)
            {
                running = false;
                LastError = ex.Message;
                return false;
            }
        }

        public void Stop()
        {
            if (!running && listener == null) return;
            running = false;
            try { listener.Stop(); } catch { }
            listener = null;
            foreach (var c in Clients()) Drop(c);
            RemoteAudit.Add("", "", "server stopped");
        }

        public void Kick(RemoteClientInfo c)
        {
            RemoteAudit.Add(c.User, c.Ip, "removed by the owner of this panel");
            Drop(c);
        }

        // a new certificate: everyone has to trust the new fingerprint again
        public void NewCertificate()
        {
            bool was = running;
            Stop();
            cert = RemoteCrypto.LoadOrCreateCert(Cfg, true);
            RemoteAudit.Add("", "", "new certificate made");
            if (was) Start();
        }

        void Drop(RemoteClientInfo c)
        {
            c.Alive = false;
            try { if (c.WatchCts != null) c.WatchCts.Cancel(); } catch { }
            try { c.Tcp.Close(); } catch { }
            lock (clients) clients.Remove(c);
        }

        async Task AcceptLoop()
        {
            while (running)
            {
                TcpClient tcp;
                try { tcp = await listener.AcceptTcpClientAsync(); }
                catch { if (!running) break; await Task.Delay(300); continue; }
                var t = tcp;
                var ignore = Task.Run(() => HandleClient(t));
            }
        }

        // ---------- login and limits ----------

        bool Locked(string ip)
        {
            lock (lockedUntil)
            {
                DateTime until;
                if (lockedUntil.TryGetValue(ip, out until) && until > DateTime.Now) return true;
                return false;
            }
        }

        void Failed(string ip)
        {
            lock (fails)
            {
                int[] f;
                if (!fails.TryGetValue(ip, out f)) { f = new int[1]; fails[ip] = f; }
                f[0]++;
                if (f[0] >= 5)
                {
                    f[0] = 0;
                    lock (lockedUntil) lockedUntil[ip] = DateTime.Now.AddMinutes(10);
                    RemoteAudit.Add("", ip, "locked out for 10 minutes after 5 wrong logins");
                }
            }
        }

        void Succeeded(string ip)
        {
            lock (fails) fails.Remove(ip);
        }

        RemoteRole RoleOf(string name)
        {
            return Cfg.RemoteRoles.ToList().FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        bool Can(RemoteClientInfo c, int perm, string session)
        {
            if ((c.Perms & perm) == 0) return false;
            if (session == null || c.Role == null || c.Role.Sessions == null || c.Role.Sessions.Count == 0) return true;
            return c.Role.Sessions.Contains(session);
        }

        // ---------- one connection ----------

        async Task HandleClient(TcpClient tcp)
        {
            string ip = "?";
            try { ip = ((IPEndPoint)tcp.Client.RemoteEndPoint).Address.ToString(); } catch { }
            var c = new RemoteClientInfo { Ip = ip, Tcp = tcp };
            try
            {
                if (Locked(ip)) { tcp.Close(); return; }
                tcp.NoDelay = true;
                var ssl = new SslStream(tcp.GetStream(), false);
                await ssl.AuthenticateAsServerAsync(cert, false, SslProtocols.Tls12, false);
                c.Stream = ssl;

                // the first message must be a login, within 15 seconds
                var loginTask = Wire.ReadAsync(ssl);
                if (await Task.WhenAny(loginTask, Task.Delay(15000)) != loginTask) { Drop(c); return; }
                var frame = loginTask.Result;
                var login = frame != null && frame.Type == 0 ? Wire.FromJson(frame.Payload) : null;
                if (login == null || Wire.Str(login, "t") != "login") { Drop(c); return; }

                string user = Wire.Str(login, "user").Trim();
                string pass = Wire.Str(login, "pass");
                var u = Cfg.RemoteUsers.ToList().FirstOrDefault(x => string.Equals(x.Name, user, StringComparison.OrdinalIgnoreCase));
                var role = u == null ? null : RoleOf(u.Role);
                bool ok = u != null && u.Enabled && role != null && RemoteCrypto.Verify(u, pass);
                if (!ok)
                {
                    await Task.Delay(700);
                    Failed(ip);
                    RemoteAudit.Add(user, ip, "wrong user name or password");
                    await Send(c, Wire.Msg("loginres", "ok", false, "msg", "Wrong user name or password."));
                    Drop(c);
                    return;
                }
                Succeeded(ip);
                c.User = u.Name;
                c.Role = role;
                c.Perms = role.Perms;
                lock (clients) clients.Add(c);
                RemoteAudit.Add(c.User, ip, "logged in (role " + role.Name + ")");
                main.BeginInvoke(new Action(() => Notices.Add("Remote", c.User + " logged in from " + ip, 1)));
                await Send(c, Wire.Msg("loginres", "ok", true, "role", role.Name, "perms", c.Perms, "server", Environment.MachineName, "version", AppInfo.Version));
                await SendList(c);

                while (c.Alive)
                {
                    var f = await Wire.ReadAsync(ssl);
                    if (f == null) break;
                    if (f.Type != 0) continue;
                    var msg = Wire.FromJson(f.Payload);
                    if (msg == null) continue;
                    await Dispatch(c, msg);
                }
            }
            catch { }
            finally
            {
                if (c.User.Length > 0) RemoteAudit.Add(c.User, ip, "disconnected");
                Drop(c);
            }
        }

        async Task Send(RemoteClientInfo c, Dictionary<string, object> msg)
        {
            await SendRaw(c, 0, Wire.ToJson(msg));
        }

        async Task SendRaw(RemoteClientInfo c, byte type, byte[] payload)
        {
            if (!c.Alive || c.Stream == null) return;
            await c.WriteLock.WaitAsync();
            try { await Wire.WriteAsync(c.Stream, type, payload); }
            catch { c.Alive = false; }
            finally { c.WriteLock.Release(); }
        }

        async Task Reply(RemoteClientInfo c, int id, bool ok, string text)
        {
            await Send(c, Wire.Msg("res", "id", id, "ok", ok, "msg", text ?? ""));
        }

        // ---------- the list of sessions ----------

        async Task SendList(RemoteClientInfo c)
        {
            if (!Can(c, Perm.View, null)) { await Send(c, Wire.Msg("list", "sessions", new List<object>())); return; }
            List<object> list;
            try { list = (List<object>)main.Invoke(new Func<List<object>>(() => BuildList(c))); }
            catch { return; }
            await Send(c, Wire.Msg("list", "sessions", list));
        }

        List<object> BuildList(RemoteClientInfo c)
        {
            var l = new List<object>();
            foreach (var t in main.Tiles.ToList())
            {
                if (!Can(c, Perm.View, t.Config.Name)) continue;
                l.Add(new Dictionary<string, object>
                {
                    { "name", t.Config.Name }, { "host", t.Config.Host }, { "online", t.Online }, { "status", t.ActivityState },
                    { "cpu", double.IsNaN(t.Cpu) ? -1.0 : Math.Round(t.Cpu, 1) }, { "ram", double.IsNaN(t.Ram) ? -1.0 : Math.Round(t.Ram, 1) },
                    { "fps", double.IsNaN(t.Fps) ? -1.0 : Math.Round(t.Fps, 1) },
                    { "w", t.Config.Width }, { "h", t.Config.Height }, { "pinned", t.Config.Pinned }, { "muted", t.IsMuted }
                });
            }
            return l;
        }

        // ---------- pictures ----------

        static byte[] Jpeg(Bitmap bmp, int maxWidth, int quality)
        {
            Bitmap src = bmp;
            Bitmap scaled = null;
            try
            {
                if (maxWidth > 0 && bmp.Width > maxWidth)
                {
                    int h = Math.Max(1, bmp.Height * maxWidth / bmp.Width);
                    scaled = new Bitmap(maxWidth, h);
                    using (var g = Graphics.FromImage(scaled))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                        g.DrawImage(bmp, 0, 0, maxWidth, h);
                    }
                    src = scaled;
                }
                var codec = ImageCodecInfo.GetImageEncoders().First(e => e.MimeType == "image/jpeg");
                using (var ep = new EncoderParameters(1))
                using (var ms = new MemoryStream())
                {
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Max(20, Math.Min(95, quality)));
                    src.Save(ms, codec, ep);
                    return ms.ToArray();
                }
            }
            finally { if (scaled != null) scaled.Dispose(); }
        }

        // on the screen thread
        byte[] CaptureJpeg(string session, int maxWidth, int quality)
        {
            var t = main.Tiles.FirstOrDefault(x => x.Config.Name == session);
            if (t == null) return null;
            using (var bmp = t.Snapshot())
            {
                if (bmp == null) return null;
                return Jpeg(bmp, maxWidth, quality);
            }
        }

        async Task SendPicture(RemoteClientInfo c, byte type, string session, byte[] jpeg)
        {
            var name = System.Text.Encoding.UTF8.GetBytes(session);
            var payload = new byte[1 + name.Length + jpeg.Length];
            payload[0] = (byte)Math.Min(255, name.Length);
            Buffer.BlockCopy(name, 0, payload, 1, Math.Min(255, name.Length));
            Buffer.BlockCopy(jpeg, 0, payload, 1 + Math.Min(255, name.Length), jpeg.Length);
            await SendRaw(c, type, payload);
        }

        async Task WatchLoop(RemoteClientInfo c, string session, int fps, int maxWidth, int quality, CancellationToken ct)
        {
            int delay = Math.Max(60, 1000 / Math.Max(1, Math.Min(20, fps)));
            while (!ct.IsCancellationRequested && c.Alive && running)
            {
                var sw = Stopwatch.StartNew();
                byte[] jpg = null;
                try { jpg = (byte[])main.Invoke(new Func<byte[]>(() => CaptureJpeg(session, maxWidth, quality))); } catch { }
                if (jpg != null) await SendPicture(c, 1, session, jpg);
                int wait = delay - (int)sw.ElapsedMilliseconds;
                try { if (wait > 0) await Task.Delay(wait, ct); else await Task.Delay(10, ct); }
                catch (TaskCanceledException) { break; }
            }
        }

        // ---------- the messages ----------

        async Task Dispatch(RemoteClientInfo c, Dictionary<string, object> m)
        {
            string type = Wire.Str(m, "t");
            int id = Wire.Int(m, "id", 0);
            string s = Wire.Str(m, "s");
            try
            {
                switch (type)
                {
                    case "list": await SendList(c); break;

                    case "thumb":
                        {
                            if (!Can(c, Perm.Screens, s)) break;
                            byte[] jpg = null;
                            try { jpg = (byte[])main.Invoke(new Func<byte[]>(() => CaptureJpeg(s, 360, 55))); } catch { }
                            if (jpg != null) await SendPicture(c, 2, s, jpg);
                            break;
                        }

                    case "watch":
                        {
                            if (!Can(c, Perm.Screens, s)) { await Reply(c, id, false, "You may not see this screen."); break; }
                            try { if (c.WatchCts != null) c.WatchCts.Cancel(); } catch { }
                            c.WatchCts = new CancellationTokenSource();
                            c.Watching = s;
                            var token = c.WatchCts.Token;
                            int fps = Wire.Int(m, "fps", 5), w = Wire.Int(m, "w", 1280), q = Wire.Int(m, "q", 60);
                            RemoteAudit.Add(c.User, c.Ip, "watches '" + s + "'");
                            var ignore = Task.Run(() => WatchLoop(c, s, fps, w, q, token));
                            await Reply(c, id, true, "");
                            break;
                        }

                    case "unwatch":
                        try { if (c.WatchCts != null) c.WatchCts.Cancel(); } catch { }
                        c.Watching = "";
                        break;

                    case "mouse":
                        {
                            if (!Can(c, Perm.Control, s)) break;
                            int kind = Wire.Str(m, "k") == "down" ? 1 : Wire.Str(m, "k") == "up" ? 2 : Wire.Str(m, "k") == "wheel" ? 3 : 0;
                            int btn = Wire.Str(m, "b") == "right" ? 1 : Wire.Str(m, "b") == "middle" ? 2 : 0;
                            double x = Wire.Dbl(m, "x"), y = Wire.Dbl(m, "y");
                            int d = Wire.Int(m, "d", 0);
                            main.BeginInvoke(new Action(() =>
                            {
                                var t = main.Tiles.FirstOrDefault(z => z.Config.Name == s);
                                if (t != null) t.InjectMouse(kind, btn, x, y, d);
                            }));
                            break;
                        }

                    case "key":
                        {
                            if (!Can(c, Perm.Control, s)) break;
                            int scan = Wire.Int(m, "scan"); bool ext = Wire.Bool(m, "ext"), up = Wire.Bool(m, "up");
                            main.BeginInvoke(new Action(() =>
                            {
                                var t = main.Tiles.FirstOrDefault(z => z.Config.Name == s);
                                if (t != null) t.InjectKey(scan, ext, up);
                            }));
                            break;
                        }

                    case "text":
                        {
                            if (!Can(c, Perm.FreeCmd, s)) { await Reply(c, id, false, "You may not type text."); break; }
                            string text = Wire.Str(m, "text");
                            bool enter = Wire.Bool(m, "enter");
                            RemoteAudit.Add(c.User, c.Ip, "types " + text.Length + " characters in '" + s + "'");
                            string err = null;
                            try
                            {
                                var task = (Task<string>)main.Invoke(new Func<Task<string>>(() =>
                                {
                                    var t = main.Tiles.FirstOrDefault(z => z.Config.Name == s);
                                    return t == null ? Task.FromResult("session not found") : t.TypeText(text, enter);
                                }));
                                err = await task;
                            }
                            catch (Exception ex) { err = ex.Message; }
                            await Reply(c, id, err == null, err ?? "typed");
                            break;
                        }

                    case "act": await Act(c, m, id, s); break;

                    case "log":
                        {
                            if (!Can(c, Perm.Log, null)) { await Reply(c, id, false, "You may not see the log."); break; }
                            var lines = LogService.ReadAll().OrderByDescending(e => e.Time).Take(120)
                                .Select(e => e.Time.ToString("dd-MM HH:mm:ss") + "  " + e.Session + "  " + e.Event + "  " + e.Detail).Cast<object>().ToList();
                            await Send(c, Wire.Msg("log", "id", id, "lines", lines));
                            break;
                        }

                    case "ping": await Send(c, Wire.Msg("pong", "id", id)); break;
                }
            }
            catch (Exception ex) { await Reply(c, id, false, ex.Message); }
        }

        async Task Act(RemoteClientInfo c, Dictionary<string, object> m, int id, string s)
        {
            string a = Wire.Str(m, "a");
            SessionTile tile = null;
            try { tile = (SessionTile)main.Invoke(new Func<SessionTile>(() => main.Tiles.FirstOrDefault(z => z.Config.Name == s))); } catch { }
            if (tile == null) { await Reply(c, id, false, "Session not found."); return; }
            RemoteAudit.Add(c.User, c.Ip, a + " '" + s + "'");
            switch (a)
            {
                case "connect":
                case "disconnect":
                case "reconnect":
                    if (!Can(c, Perm.Connect, s)) { await Reply(c, id, false, "You may not connect or disconnect."); return; }
                    main.Invoke(new Action(() => { if (a == "connect") tile.Connect(); else if (a == "disconnect") tile.Disconnect(); else tile.Reconnect(); }));
                    await Reply(c, id, true, "done");
                    return;

                case "wol":
                    if (!Can(c, Perm.Power, s)) { await Reply(c, id, false, "You may not turn on PCs."); return; }
                    {
                        string err = null;
                        main.Invoke(new Action(() => { err = tile.WakeSilent(); }));
                        await Reply(c, id, err == null, err ?? "Wake-on-LAN sent");
                    }
                    return;

                case "restart":
                case "shutdown":
                    if (!Can(c, Perm.Power, s)) { await Reply(c, id, false, "You may not restart or shut down PCs."); return; }
                    {
                        string err = await tile.PowerSilentAsync(a == "restart");
                        await Reply(c, id, err == null, err ?? "command sent");
                    }
                    return;

                case "run":
                    {
                        string cid = Wire.Str(m, "cmd");
                        var cmd = Cfg.Commands.ToList().FirstOrDefault(x => x.Id == cid);
                        if (cmd == null) { await Reply(c, id, false, "Saved command not found."); return; }
                        if (!Can(c, cmd.Mode == 2 ? Perm.FreeCmd : Perm.RunSaved, s)) { await Reply(c, id, false, "You may not run this command."); return; }
                        string res;
                        try
                        {
                            var task = (Task<string>)main.Invoke(new Func<Task<string>>(() => main.RunSavedCommand(tile, cmd)));
                            res = await task;
                        }
                        catch (Exception ex) { res = ex.Message; }
                        await Reply(c, id, res.StartsWith("started") || res.StartsWith("typed"), res);
                        return;
                    }

                case "exec":
                    {
                        if (!Can(c, Perm.FreeCmd, s)) { await Reply(c, id, false, "You may not run any command."); return; }
                        string text = Wire.Str(m, "text");
                        RemoteAudit.Add(c.User, c.Ip, "runs a command on '" + s + "': " + (text.Length > 120 ? text.Substring(0, 120) + "…" : text));
                        var r = await RemoteCommand.RunOnSession(tile.Config, text, Wire.Bool(m, "visible"));
                        await Reply(c, id, r.Error == null, r.Error ?? "started" + (r.Pid > 0 ? " (process " + r.Pid + ")" : ""));
                        return;
                    }
            }
            await Reply(c, id, false, "Unknown action.");
        }
    }
}
