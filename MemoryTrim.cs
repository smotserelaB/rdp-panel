using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RdpPanel
{
    // gives memory back to Windows (the panel keeps working; Windows only takes back what is not in use)
    static class MemoryTrim
    {
        [DllImport("psapi.dll")]
        static extern int EmptyWorkingSet(IntPtr hProcess);

        public static long WorkingSetMb
        {
            get
            {
                try { using (var p = Process.GetCurrentProcess()) return p.WorkingSet64 / (1024 * 1024); }
                catch { return 0; }
            }
        }

        public static void Trim()
        {
            try
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                using (var p = Process.GetCurrentProcess()) EmptyWorkingSet(p.Handle);
            }
            catch { }
        }
    }
}
