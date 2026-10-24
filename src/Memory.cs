// A tray app should weigh little while it sits in the tray: when the window is hidden (and a little after the start in the tray)
// the garbage is collected and the pages the window used are handed back to Windows. Nothing is destroyed — showing the window
// again just faults the pages back in.
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Glowstick
{
    internal static class Memory
    {
        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

        static Timer timer;

        // Soon (the window may still be closing), once: collect, trim
        public static void TrimSoon(int seconds = 15)
        {
            lock (typeof(Memory))
            {
                if (timer == null) timer = new Timer(_ => Trim(), null, Timeout.Infinite, Timeout.Infinite);
                timer.Change(seconds * 1000, Timeout.Infinite);
            }
        }

        static void Trim()
        {
            try
            {
                if (UiApp.Main != null && UiApp.Main.Dispatcher.Invoke(new Func<bool>(() => UiApp.Main.IsVisible), System.Windows.Threading.DispatcherPriority.Background, new CancellationTokenSource(2000).Token, TimeSpan.FromSeconds(2))) return;   // shown again meanwhile
                GC.Collect(2, GCCollectionMode.Forced, true);
                SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
            }
            catch { }
        }
    }
}
