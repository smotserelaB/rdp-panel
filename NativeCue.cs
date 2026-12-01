using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RdpPanel
{
    static class NativeCue
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        // grey hint text in an empty text box
        public static void Set(TextBox tb, string text)
        {
            try { SendMessage(tb.Handle, 0x1501, (IntPtr)1, text); } catch { }
        }
    }
}
