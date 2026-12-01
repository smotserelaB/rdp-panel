using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace RdpPanel
{
    // the logo of the panel: the icon of the windows, the tray and the picture in the top bar.
    // The files are in the folder assets (app.ico and logo.png) and are put into the exe; replace them to use your own logo.
    static class Branding
    {
        static Icon appIcon, trayIcon;
        static Image logo;
        static bool tried;

        public static Icon AppIcon { get { Load(); return appIcon; } }
        public static Icon TrayIcon { get { Load(); return trayIcon; } }
        public static Image Logo { get { Load(); return logo; } }

        static Stream Res(string name)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        }

        static void Load()
        {
            if (tried) return;
            tried = true;
            try { using (var s = Res("Brand.AppIcon.ico")) if (s != null) appIcon = new Icon(s); } catch { }
            try { using (var s = Res("Brand.AppIcon.ico")) if (s != null) trayIcon = new Icon(s, SystemInformation.SmallIconSize); } catch { }
            try
            {
                using (var s = Res("Brand.Logo.png"))
                    if (s != null)
                        using (var img = Image.FromStream(s)) logo = new Bitmap(img);
            }
            catch { }
        }
    }
}
