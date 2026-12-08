// Feasibility test: can a click land on a window on the secondary monitor WITHOUT moving the
// real mouse cursor? Only touches its own test window. Prints results to stdout.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static class GhostTest
{
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)]
    struct POINTER_INFO
    {
        public uint pointerType, pointerId, frameId, pointerFlags;
        public IntPtr sourceDevice, hwndTarget;
        public POINT ptPixelLocation, ptHimetricLocation, ptPixelLocationRaw, ptHimetricLocationRaw;
        public uint dwTime, historyCount; public int InputData; public uint dwKeyStates;
        public ulong PerformanceCount; public int ButtonChangeType;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct POINTER_TOUCH_INFO
    {
        public POINTER_INFO pointerInfo; public uint touchFlags, touchMask;
        public RECT rcContact, rcContactRaw; public uint orientation, pressure;
    }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool InitializeTouchInjection(uint max, uint mode);
    [DllImport("user32.dll", SetLastError = true)] static extern bool InjectTouchInput(uint n, [In] POINTER_TOUCH_INFO[] c);
    [DllImport("user32.dll")] static extern IntPtr PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    static int clicks; static string last = "";

    static bool Touch(int x, int y)
    {
        var c = new POINTER_TOUCH_INFO();
        c.pointerInfo.pointerType = 2; c.pointerInfo.pointerId = 0;
        c.pointerInfo.ptPixelLocation = new POINT { X = x, Y = y };
        c.touchMask = 7; c.orientation = 90; c.pressure = 32000;
        c.rcContact = new RECT { L = x - 2, T = y - 2, R = x + 2, B = y + 2 };
        c.pointerInfo.pointerFlags = 0x10000 | 0x2 | 0x4; // DOWN|INRANGE|INCONTACT
        if (!InjectTouchInput(1, new[] { c })) return false;
        Thread.Sleep(40);
        c.pointerInfo.pointerFlags = 0x40000; // UP
        return InjectTouchInput(1, new[] { c });
    }

    [STAThread]
    static void Main()
    {
        SetProcessDPIAware();
        Screen target = Screen.PrimaryScreen;
        foreach (var s in Screen.AllScreens) if (!s.Primary) target = s;
        var f = new Form { Text = "Claude ghost-cursor test", StartPosition = FormStartPosition.Manual,
                           Bounds = new Rectangle(target.Bounds.X + 200, target.Bounds.Y + 200, 420, 260), TopMost = true };
        var btn = new Button { Text = "target", Bounds = new Rectangle(110, 60, 200, 90) };
        btn.Click += (s, e) => { clicks++; };
        f.Controls.Add(btn);
        f.Shown += (s, e) =>
        {
            var t = new System.Windows.Forms.Timer { Interval = 600 };
            t.Tick += (s2, e2) =>
            {
                t.Stop();
                var p = btn.PointToScreen(new Point(btn.Width / 2, btn.Height / 2));
                POINT before, after;
                Console.WriteLine("monitors: " + Screen.AllScreens.Length + ", target " + target.DeviceName + " " + target.Bounds);

                // 1. PostMessage WM_LBUTTONDOWN/UP straight to the control's window
                GetCursorPos(out before); clicks = 0;
                IntPtr lp = (IntPtr)((btn.Height / 2 << 16) | (btn.Width / 2));
                PostMessage(btn.Handle, 0x201, (IntPtr)1, lp); PostMessage(btn.Handle, 0x202, IntPtr.Zero, lp);
                Application.DoEvents(); Thread.Sleep(150); Application.DoEvents();
                GetCursorPos(out after);
                Console.WriteLine("PostMessage click: clicks=" + clicks + " cursorMoved=" + (before.X != after.X || before.Y != after.Y));

                // 2. Touch injection at screen coordinates
                GetCursorPos(out before); clicks = 0;
                bool init = InitializeTouchInjection(1, 3);
                bool ok = init && Touch(p.X, p.Y);
                int err = Marshal.GetLastWin32Error();
                for (int i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(80); }
                GetCursorPos(out after);
                Console.WriteLine("Touch tap: init=" + init + " ok=" + ok + " err=" + err + " clicks=" + clicks +
                                  " cursorMoved=" + (before.X != after.X || before.Y != after.Y) +
                                  " before=" + before.X + "," + before.Y + " after=" + after.X + "," + after.Y);
                f.Close();
            };
            t.Start();
        };
        Application.Run(f);
    }
}
