using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RdpPanel
{
    class RemoteSessionInfo
    {
        public string Name = "";
        public string Host = "";
        public bool Online;
        public string Status = "";
        public double Cpu = -1, Ram = -1, Fps = -1;
        public int Width, Height;
        public bool Pinned, Muted;
    }

    // a connection from this panel to another panel (the other side is a RemoteServer)
    class RemoteClient
    {
        TcpClient tcp;
        SslStream ssl;
        readonly SemaphoreSlim writeLock = new SemaphoreSlim(1, 1);
        readonly Dictionary<int, TaskCompletionSource<Dictionary<string, object>>> pending = new Dictionary<int, TaskCompletionSource<Dictionary<string, object>>>();
        int nextId = 1;

        public volatile bool Connected;
        public string Role = "", ServerName = "", ServerVersion = "", UserName = "";
        public int Perms;
        public List<RemoteSessionInfo> Sessions = new List<RemoteSessionInfo>();

        public event Action SessionsChanged;
        public event Action<string, byte[], bool> Picture;   // session, jpeg, is it a small picture
        public event Action<string> Closed;

        public bool Can(int perm) { return (Perms & perm) != 0; }

        // looks at the certificate of the other panel (to ask you if you trust it)
        public static async Task<string> ProbeAsync(string host, int port, Action<string> found)
        {
            try
            {
                using (var t = new TcpClient())
                {
                    var connect = t.ConnectAsync(host, port);
                    if (await Task.WhenAny(connect, Task.Delay(8000)) != connect) return "There was no answer (time out). Is the address and the port right, and is the port open?";
                    await connect;
                    string thumb = "";
                    using (var s = new SslStream(t.GetStream(), false, (snd, cert, chain, errors) => { thumb = RemoteCrypto.Thumb(cert); return true; }))
                        await s.AuthenticateAsClientAsync(host);
                    found(thumb);
                    return null;
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        // returns null if you are logged in, otherwise the reason
        public async Task<string> ConnectAsync(string host, int port, string user, string pass, string pin)
        {
            try
            {
                tcp = new TcpClient { NoDelay = true };
                var connect = tcp.ConnectAsync(host, port);
                if (await Task.WhenAny(connect, Task.Delay(8000)) != connect) { tcp.Close(); return "There was no answer (time out). Is the address and the port right, and is the port open?"; }
                await connect;
                ssl = new SslStream(tcp.GetStream(), false, (snd, cert, chain, errors) =>
                    !string.IsNullOrEmpty(pin) && string.Equals(RemoteCrypto.Thumb(cert), pin, StringComparison.OrdinalIgnoreCase));
                try { await ssl.AuthenticateAsClientAsync(host, null, SslProtocols.Tls12, false); }
                catch (AuthenticationException) { tcp.Close(); return "The certificate of the other panel is not the one you trusted. It was changed, or someone is in between. Remove the trust and check the fingerprint."; }

                await Wire.WriteAsync(ssl, 0, Wire.ToJson(Wire.Msg("login", "user", user, "pass", pass, "client", Environment.MachineName)));
                var rt = Wire.ReadAsync(ssl);
                if (await Task.WhenAny(rt, Task.Delay(15000)) != rt) { tcp.Close(); return "The other panel did not answer the login."; }
                var f = rt.Result;
                var res = f != null && f.Type == 0 ? Wire.FromJson(f.Payload) : null;
                if (res == null || Wire.Str(res, "t") != "loginres") { tcp.Close(); return "The other panel gave an answer that this version does not understand."; }
                if (!Wire.Bool(res, "ok")) { tcp.Close(); return Wire.Str(res, "msg"); }
                Role = Wire.Str(res, "role");
                Perms = Wire.Int(res, "perms");
                ServerName = Wire.Str(res, "server");
                ServerVersion = Wire.Str(res, "version");
                UserName = user;
                Connected = true;
                var ignore = Task.Run(() => ReadLoop());
                return null;
            }
            catch (Exception ex)
            {
                try { tcp.Close(); } catch { }
                return ex.Message;
            }
        }

        async Task ReadLoop()
        {
            string reason = "The connection was closed.";
            try
            {
                while (Connected)
                {
                    var f = await Wire.ReadAsync(ssl);
                    if (f == null) break;
                    if (f.Type == 1 || f.Type == 2)
                    {
                        if (f.Payload.Length < 2) continue;
                        int n = f.Payload[0];
                        if (f.Payload.Length < 1 + n) continue;
                        string name = Encoding.UTF8.GetString(f.Payload, 1, n);
                        var jpg = new byte[f.Payload.Length - 1 - n];
                        Buffer.BlockCopy(f.Payload, 1 + n, jpg, 0, jpg.Length);
                        if (Picture != null) Picture(name, jpg, f.Type == 2);
                        continue;
                    }
                    var m = Wire.FromJson(f.Payload);
                    if (m == null) continue;
                    string t = Wire.Str(m, "t");
                    if (t == "list") { ParseList(m); if (SessionsChanged != null) SessionsChanged(); }
                    else if (t == "res" || t == "log" || t == "pong")
                    {
                        int id = Wire.Int(m, "id");
                        TaskCompletionSource<Dictionary<string, object>> tcs = null;
                        lock (pending) { if (pending.TryGetValue(id, out tcs)) pending.Remove(id); }
                        if (tcs != null) tcs.TrySetResult(m);
                    }
                    else if (t == "kick") { reason = Wire.Str(m, "msg"); break; }
                }
            }
            catch (Exception ex) { reason = ex.Message; }
            Connected = false;
            lock (pending) { foreach (var p in pending.Values) p.TrySetCanceled(); pending.Clear(); }
            try { tcp.Close(); } catch { }
            if (Closed != null) Closed(reason);
        }

        void ParseList(Dictionary<string, object> m)
        {
            var l = new List<RemoteSessionInfo>();
            object arr;
            if (m.TryGetValue("sessions", out arr) && arr is object[])
                foreach (var o in (object[])arr)
                {
                    var d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    l.Add(new RemoteSessionInfo
                    {
                        Name = Wire.Str(d, "name"), Host = Wire.Str(d, "host"), Online = Wire.Bool(d, "online"), Status = Wire.Str(d, "status"),
                        Cpu = Wire.Dbl(d, "cpu", -1), Ram = Wire.Dbl(d, "ram", -1), Fps = Wire.Dbl(d, "fps", -1),
                        Width = Wire.Int(d, "w"), Height = Wire.Int(d, "h"), Pinned = Wire.Bool(d, "pinned"), Muted = Wire.Bool(d, "muted")
                    });
                }
            Sessions = l;
        }

        async Task SendAsync(Dictionary<string, object> msg)
        {
            if (!Connected) return;
            await writeLock.WaitAsync();
            try { await Wire.WriteAsync(ssl, 0, Wire.ToJson(msg)); }
            catch { Connected = false; try { tcp.Close(); } catch { } }
            finally { writeLock.Release(); }
        }

        // send without waiting for an answer (mouse, keys, thumbnails)
        public void Post(Dictionary<string, object> msg)
        {
            var ignore = SendAsync(msg);
        }

        public async Task<Dictionary<string, object>> RequestAsync(Dictionary<string, object> msg, int timeoutMs = 20000)
        {
            int id = Interlocked.Increment(ref nextId);
            msg["id"] = id;
            var tcs = new TaskCompletionSource<Dictionary<string, object>>();
            lock (pending) pending[id] = tcs;
            await SendAsync(msg);
            if (await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)) != tcs.Task)
            {
                lock (pending) pending.Remove(id);
                return null;
            }
            try { return tcs.Task.Result; } catch { return null; }
        }

        // an action: returns null if it worked, otherwise the reason
        public async Task<string> ActAsync(string session, string action, string cmdId = null, string text = null, bool visible = false)
        {
            var m = Wire.Msg("act", "s", session, "a", action);
            if (cmdId != null) m["cmd"] = cmdId;
            if (text != null) m["text"] = text;
            if (visible) m["visible"] = true;
            var r = await RequestAsync(m);
            if (r == null) return "No answer from the other panel.";
            return Wire.Bool(r, "ok") ? null : Wire.Str(r, "msg");
        }

        public async Task<string> TypeAsync(string session, string text, bool enter)
        {
            var r = await RequestAsync(Wire.Msg("text", "s", session, "text", text, "enter", enter));
            if (r == null) return "No answer from the other panel.";
            return Wire.Bool(r, "ok") ? null : Wire.Str(r, "msg");
        }

        public void RefreshList() { Post(Wire.Msg("list")); }
        public void RequestThumb(string session) { Post(Wire.Msg("thumb", "s", session)); }

        public async Task<string> WatchAsync(string session, int fps, int width, int quality)
        {
            var r = await RequestAsync(Wire.Msg("watch", "s", session, "fps", fps, "w", width, "q", quality));
            if (r == null) return "No answer from the other panel.";
            return Wire.Bool(r, "ok") ? null : Wire.Str(r, "msg");
        }

        public void Unwatch() { Post(Wire.Msg("unwatch")); }

        public async Task<List<string>> LogAsync()
        {
            var r = await RequestAsync(Wire.Msg("log"));
            var l = new List<string>();
            object arr;
            if (r != null && r.TryGetValue("lines", out arr) && arr is object[])
                foreach (var o in (object[])arr) l.Add(Convert.ToString(o));
            return l;
        }

        public void Close()
        {
            Connected = false;
            try { tcp.Close(); } catch { }
        }
    }
}
