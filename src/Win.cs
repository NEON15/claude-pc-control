// Shared Win32 helpers: find the window under a screen point without using the real mouse.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudePcControl
{
    static class Win
    {
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.RECT r);
        [DllImport("user32.dll")] static extern IntPtr ChildWindowFromPointEx(IntPtr h, Native.POINT p, uint flags);
        [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref Native.POINT p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);

        /// Pids whose windows are never targets: this process and the overlay.
        public static HashSet<int> OwnPids()
        {
            var s = new HashSet<int>();
            s.Add(Process.GetCurrentProcess().Id);
            foreach (var p in Process.GetProcessesByName("ClaudePcControl")) { s.Add(p.Id); p.Dispose(); }
            return s;
        }

        /// Topmost visible, non-click-through top-level window containing the point (z-order).
        public static IntPtr TopWindowAt(int x, int y, HashSet<int> exclude)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                if ((GetWindowLong(h, -20) & 0x20) != 0) return true; // WS_EX_TRANSPARENT overlays
                int cloaked;
                if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                Native.RECT r;
                if (!GetWindowRect(h, out r)) return true;
                if (x < r.Left || x >= r.Right || y < r.Top || y >= r.Bottom) return true;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (exclude != null && exclude.Contains((int)pid)) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Native.RECT v, int size);

        /// Visible top-level windows, topmost first, with their on-screen bounds (DWM frame, no
        /// invisible resize borders). Same filters as TopWindowAt: minimized, cloaked and
        /// click-through windows are skipped, as are the excluded pids.
        public static List<KeyValuePair<IntPtr, Native.RECT>> VisibleWindows(HashSet<int> exclude)
        {
            var list = new List<KeyValuePair<IntPtr, Native.RECT>>();
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                if ((GetWindowLong(h, -20) & 0x20) != 0) return true;
                int cloaked;
                if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (exclude != null && exclude.Contains((int)pid)) return true;
                Native.RECT r;
                if (DwmGetWindowAttribute(h, 9, out r, Marshal.SizeOf(typeof(Native.RECT))) != 0 && !GetWindowRect(h, out r)) return true;
                if (r.Right <= r.Left || r.Bottom <= r.Top) return true;
                list.Add(new KeyValuePair<IntPtr, Native.RECT>(h, r));
                return true;
            }, IntPtr.Zero);
            return list;
        }

        /// Deepest visible, enabled child window of h under the screen point.
        public static IntPtr DeepestChild(IntPtr h, int x, int y)
        {
            for (int i = 0; i < 32 && h != IntPtr.Zero; i++)
            {
                var p = new Native.POINT { X = x, Y = y };
                ScreenToClient(h, ref p);
                IntPtr c = ChildWindowFromPointEx(h, p, 1 | 2 | 4); // skip invisible, disabled, transparent
                if (c == IntPtr.Zero || c == h) break;
                h = c;
            }
            return h;
        }

        public static IntPtr Root(IntPtr h) { return GetAncestor(h, 2); }

        public static string Title(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string Class(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string ProcName(IntPtr h)
        {
            try
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                using (var p = Process.GetProcessById((int)pid)) return p.ProcessName;
            }
            catch { return ""; }
        }
    }
}
