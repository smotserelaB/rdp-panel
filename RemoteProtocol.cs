using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace RdpPanel
{
    // what a user may do on a panel (a role is a combination of these)
    static class Perm
    {
        public const int View = 1;        // see the sessions and their status
        public const int Screens = 2;     // see the screens
        public const int Control = 4;     // mouse and keyboard in a session
        public const int Connect = 8;     // connect, disconnect, reconnect
        public const int Power = 16;      // restart, shut down, Wake-on-LAN
        public const int RunSaved = 32;   // run saved commands
        public const int FreeCmd = 64;    // run any command
        public const int Edit = 128;      // add, change and remove sessions
        public const int Log = 256;       // see the log
        public const int Admin = 512;     // users, roles and the server settings
        public const int All = 1023;

        public static readonly KeyValuePair<int, string>[] List =
        {
            new KeyValuePair<int, string>(View, "See the sessions and their status"),
            new KeyValuePair<int, string>(Screens, "See the screens (live pictures)"),
            new KeyValuePair<int, string>(Control, "Use the mouse and the keyboard in a session"),
            new KeyValuePair<int, string>(Connect, "Connect, disconnect and reconnect sessions"),
            new KeyValuePair<int, string>(Power, "Restart, shut down and turn on PCs"),
            new KeyValuePair<int, string>(RunSaved, "Run saved commands"),
            new KeyValuePair<int, string>(FreeCmd, "Run any command and type text"),
            new KeyValuePair<int, string>(Edit, "Add, change and remove sessions"),
            new KeyValuePair<int, string>(Log, "See the log"),
            new KeyValuePair<int, string>(Admin, "Manage users, roles and the server")
        };

        public static string Summary(int perms)
        {
            if (perms == All) return "everything";
            var l = List.Where(p => (perms & p.Key) != 0).Select(p => p.Value.Split(' ')[0] == "See" ? p.Value.Replace("See the ", "see ") : p.Value).ToList();
            return l.Count == 0 ? "nothing" : string.Join(", ", l);
        }
    }

    // a role: a name, the permissions and optionally the sessions it applies to (empty = all)
    public class RemoteRole
    {
        public string Name = "";
        public int Perms;
        public List<string> Sessions = new List<string>();
    }

    public class RemoteUser
    {
        public string Name = "";
        public string Salt = "";
        public string Hash = "";
        public string Role = "Viewer";
        public bool Enabled = true;
    }

    // another panel that this panel connects to
    public class RemotePanelConn
    {
        public string Id = "";
        public string Name = "";
        public string Host = "";
        public int Port = 5588;
        public string User = "";
        public string PasswordEnc = "";
        public string Thumb = "";   // the fingerprint of its certificate that you trusted

        [ScriptIgnore]
        public string Password
        {
            get { return Secret.Unprotect(PasswordEnc); }
            set { PasswordEnc = Secret.Protect(value); }
        }
    }

    // passwords, the certificate and the fingerprint
    static class RemoteCrypto
    {
        public static string NewSalt()
        {
            var b = new byte[16];
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
            return Convert.ToBase64String(b);
        }

        public static string HashPassword(string password, string salt)
        {
            using (var d = new Rfc2898DeriveBytes(password, Convert.FromBase64String(salt), 120000, HashAlgorithmName.SHA256))
                return Convert.ToBase64String(d.GetBytes(32));
        }

        public static bool Verify(RemoteUser u, string password)
        {
            if (u == null || string.IsNullOrEmpty(u.Salt) || string.IsNullOrEmpty(u.Hash)) return false;
            var a = Convert.FromBase64String(u.Hash);
            var b = Convert.FromBase64String(HashPassword(password ?? "", u.Salt));
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        public static string Thumb(X509Certificate cert)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-", ":");
        }

        // the certificate of this panel: made once, kept encrypted in the config
        public static X509Certificate2 LoadOrCreateCert(AppConfig cfg, bool recreate = false)
        {
            const string pw = "rdppanel-cert";
            if (!recreate && !string.IsNullOrEmpty(cfg.RemoteCertEnc))
            {
                try
                {
                    var pfx = Convert.FromBase64String(Secret.Unprotect(cfg.RemoteCertEnc));
                    return new X509Certificate2(pfx, pw, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
                }
                catch { }
            }
            using (var rsa = RSA.Create(2048))
            {
                var req = new CertificateRequest("CN=RDP Panel " + Environment.MachineName, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
                req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
                using (var self = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(15)))
                {
                    var pfx = self.Export(X509ContentType.Pfx, pw);
                    cfg.RemoteCertEnc = Secret.Protect(Convert.ToBase64String(pfx));
                    cfg.Save();
                    return new X509Certificate2(pfx, pw, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
                }
            }
        }
    }

    // a message on the line: type 0 = JSON, 1 = a picture of a session, 2 = a small picture (thumbnail)
    class WireFrame
    {
        public byte Type;
        public byte[] Payload;
    }

    static class Wire
    {
        const int MaxSize = 24 * 1024 * 1024;

        public static async Task WriteAsync(Stream s, byte type, byte[] payload)
        {
            int len = payload.Length + 1;
            var head = new byte[5];
            head[0] = (byte)(len >> 24); head[1] = (byte)(len >> 16); head[2] = (byte)(len >> 8); head[3] = (byte)len;
            head[4] = type;
            await s.WriteAsync(head, 0, 5);
            if (payload.Length > 0) await s.WriteAsync(payload, 0, payload.Length);
            await s.FlushAsync();
        }

        static async Task<bool> ReadExactAsync(Stream s, byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = await s.ReadAsync(buf, got, count - got);
                if (n <= 0) return false;
                got += n;
            }
            return true;
        }

        public static async Task<WireFrame> ReadAsync(Stream s)
        {
            var head = new byte[5];
            if (!await ReadExactAsync(s, head, 5)) return null;
            int len = (head[0] << 24) | (head[1] << 16) | (head[2] << 8) | head[3];
            if (len < 1 || len > MaxSize) return null;
            var payload = new byte[len - 1];
            if (payload.Length > 0 && !await ReadExactAsync(s, payload, payload.Length)) return null;
            return new WireFrame { Type = head[4], Payload = payload };
        }

        static JavaScriptSerializer Ser() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        public static byte[] ToJson(Dictionary<string, object> d) { return Encoding.UTF8.GetBytes(Ser().Serialize(d)); }

        public static Dictionary<string, object> FromJson(byte[] b)
        {
            try { return Ser().DeserializeObject(Encoding.UTF8.GetString(b)) as Dictionary<string, object>; }
            catch { return null; }
        }

        public static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : "";
        }

        public static int Int(Dictionary<string, object> d, string k, int def = 0)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || v == null) return def;
            try { return Convert.ToInt32(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)); } catch { return def; }
        }

        public static double Dbl(Dictionary<string, object> d, string k, double def = 0)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || v == null) return def;
            try { return Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); } catch { return def; }
        }

        public static bool Bool(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) && v is bool && (bool)v;
        }

        public static Dictionary<string, object> Msg(string type, params object[] kv)
        {
            var d = new Dictionary<string, object> { { "t", type } };
            for (int i = 0; i + 1 < kv.Length; i += 2) d[Convert.ToString(kv[i])] = kv[i + 1];
            return d;
        }
    }
}
