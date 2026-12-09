// Claude PC Control - live overlay shown while Claude controls the PC (computer use).
// One source, two builds (see build.ps1):
//   ClaudePcControl.exe  (winexe)  the overlay: orange vignette on the monitor Claude is using,
//                                  outline on the window it is acting in, cursor halo, status pill
//                                  with Stop, tray icon, hotkey Ctrl+Alt+Backspace.
//   pcctl.exe            (console) hook + CLI: pcctl hook pre|post|stop|prompt, on, off, pause,
//                                  resume, status, quit.
// State lives in %USERPROFILE%\.claude\pc-control\ (outside AppData, so the MSIX-contained
// Claude shell and the overlay started by explorer.exe see the same files).
// C# 5 only (built with the .NET Framework 4 csc.exe that ships with Windows).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using WF = System.Windows.Forms;
using SD = System.Drawing;

namespace ClaudePcControl
{
    static class Paths
    {
        public static readonly string Dir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "pc-control");
        public static string State { get { return System.IO.Path.Combine(Dir, "state.txt"); } }
        public static string Paused { get { return System.IO.Path.Combine(Dir, "paused"); } }
        public static string Quit { get { return System.IO.Path.Combine(Dir, "quit"); } }
        public static string Config { get { return System.IO.Path.Combine(Dir, "config.txt"); } }
        public static string Launching { get { return System.IO.Path.Combine(Dir, "launching"); } }
        public static string Ghost { get { return System.IO.Path.Combine(Dir, "ghost.txt"); } }
        public static string Log { get { return System.IO.Path.Combine(Dir, "overlay.log"); } }
        public static string Run { get { return System.IO.Path.Combine(Dir, "run.txt"); } }
        public static string ExeDir { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        public static string OverlayExe { get { return System.IO.Path.Combine(ExeDir, "ClaudePcControl.exe"); } }
        public const string MutexName = "Local\\ClaudePcControlOverlay";
    }

    static class KV
    {
        public static Dictionary<string, string> Read(string path)
        {
            var d = new Dictionary<string, string>();
            try
            {
                if (!File.Exists(path)) return d;
                foreach (var line in File.ReadAllLines(path))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
            }
            catch { }
            return d;
        }

        public static void Write(string path, Dictionary<string, string> d)
        {
            var sb = new StringBuilder();
            foreach (var kv in d) sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\n');
            sb.Append("end=1\n");
            // Per-process temp name: the hook, the overlay and ghostmcp may write at the same moment.
            string tmp = path + "." + Process.GetCurrentProcess().Id + ".tmp";
            File.WriteAllText(tmp, sb.ToString());
            for (int i = 0; ; i++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                    return;
                }
                catch (IOException) { if (i >= 4) { try { File.Delete(tmp); } catch { } throw; } Thread.Sleep(15); }
                catch (UnauthorizedAccessException) { if (i >= 4) { try { File.Delete(tmp); } catch { } throw; } Thread.Sleep(15); }
            }
        }

        public static string Get(Dictionary<string, string> d, string k, string def)
        {
            string v;
            return d.TryGetValue(k, out v) ? v : def;
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            try { Directory.CreateDirectory(Paths.Dir); } catch { }
            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "overlay";
            try
            {
                switch (mode)
                {
                    case "hook": return Hook.Run(args.Length > 1 ? args[1].ToLowerInvariant() : "");
                    case "on":
                        Hook.SetActive(args.Length > 1 ? args[1] : "manual_test", "manual");
                        Hook.EnsureOverlay();
                        Console.WriteLine("overlay on");
                        return 0;
                    case "off": Hook.SetInactive(); Console.WriteLine("overlay off"); return 0;
                    case "pause": Gate.Pause("user"); Console.WriteLine("paused"); return 0;
                    case "resume": Gate.CheckIn(); Console.WriteLine("resumed"); return 0;
                    case "quit": File.WriteAllText(Paths.Quit, "1"); Console.WriteLine("quit requested"); return 0;
                    case "status": return Status();
                    case "overlay": return RunOverlay();
                    default:
                        Console.WriteLine("usage: pcctl hook pre|post|stop|prompt | on [label] | off | pause | resume | status | quit");
                        return 1;
                }
            }
            catch (Exception ex)
            {
                // Fail closed: if the pre-action check itself breaks, the action is blocked.
                // The other hook events (post, stop, prompt) only update the overlay, so they let Claude go on.
                bool pre = mode == "hook" && args.Length > 1 && args[1].ToLowerInvariant() == "pre";
                try
                {
                    Console.Error.WriteLine(pre
                        ? "Claude PC Control blocked this action because its safety check failed (" + ex.Message + "). " +
                          "Do not retry computer-use actions this turn; tell the user the check failed and ask them to run 'pcctl status'."
                        : "pc-control: " + ex.Message);
                }
                catch { }
                if (mode == "hook") return pre ? 2 : 0;
                return 1;
            }
        }

        static int Status()
        {
            var s = KV.Read(Paths.State);
            Mutex m;
            bool running = Mutex.TryOpenExisting(Paths.MutexName, out m);
            if (m != null) m.Dispose();
            Console.WriteLine("overlay running: " + (running ? "yes" : "no"));
            Console.WriteLine("active: " + KV.Get(s, "active", "0") + "  tool: " + KV.Get(s, "tool", "-") +
                              "  at: " + KV.Get(s, "time", "-"));
            Console.WriteLine("paused: " + (File.Exists(Paths.Paused) ? "yes (" + Gate.PauseReason() + ")" : "no"));
            var cfg = KV.Read(Paths.Config);
            Console.WriteLine("max run: " + Gate.MaxRunSec(cfg) + " s  allow_apps: " + KV.Get(cfg, "allow_apps", "(all)"));
            Console.WriteLine("state dir: " + Paths.Dir);
            return 0;
        }

        static int RunOverlay()
        {
            bool created;
            using (var mutex = new Mutex(true, Paths.MutexName, out created))
            {
                if (!created) return 0; // already running
                try { if (File.Exists(Paths.Launching)) File.Delete(Paths.Launching); } catch { }
                try { if (File.Exists(Paths.Quit)) File.Delete(Paths.Quit); } catch { }
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                app.DispatcherUnhandledException += (s, e) =>
                {
                    try { File.AppendAllText(Paths.Log, DateTime.Now.ToString("o") + " " + e.Exception + "\n"); } catch { }
                    e.Handled = true;
                };
                var overlay = new Overlay(app);
                app.Startup += (s, e) => overlay.Start();
                app.Run();
                GC.KeepAlive(mutex);
            }
            return 0;
        }
    }

    // ---------------------------------------------------------------- safety gate
    // One check shared by the Claude hook (pcctl hook pre) and ghostmcp.exe itself, so Stop and the
    // run time limit hold for any agent that drives ghostmcp, with or without Claude Code's hooks.
    // Fails closed: any error while checking blocks the action.
    static class Gate
    {
        public const int DefaultMaxRun = 600;

        public static int MaxRunSec(Dictionary<string, string> cfg)
        {
            int t;
            return int.TryParse(KV.Get(cfg, "max_run", DefaultMaxRun.ToString()), out t) && t >= 0 ? t : DefaultMaxRun;
        }

        static int IdleSec(Dictionary<string, string> cfg)
        {
            int t;
            return int.TryParse(KV.Get(cfg, "timeout", "120"), out t) && t >= 10 ? t : 120;
        }

        public static string PauseReason()
        {
            try
            {
                string text = File.ReadAllText(Paths.Paused);
                var m = Regex.Match(text, "reason=(\\w+)");
                return m.Success ? m.Groups[1].Value : "user";
            }
            catch { return "user"; }
        }

        public static void Pause(string reason)
        {
            Directory.CreateDirectory(Paths.Dir);
            File.WriteAllText(Paths.Paused, "reason=" + reason + "\ntime=" + DateTime.Now.ToString("o") + "\n");
        }

        /// The user is present (new message, Resume): unlock and restart the run clock.
        public static void CheckIn()
        {
            if (File.Exists(Paths.Paused)) File.Delete(Paths.Paused);
            try { File.Delete(Paths.Run); } catch { }
        }

        static string Blocked(string reason)
        {
            if (reason == "time")
                return "Claude PC Control blocked this action: control has run for longer than the time limit (max_run in " +
                       Paths.Config + ") without the user checking in. Do not retry any computer-use or ghost-cursor action this turn; " +
                       "tell the user what you were doing and ask them to send a new message or click Resume to continue.";
            return Hook.PausedMessage;
        }

        /// null = allowed. Otherwise the message to return to the agent; the action must not run.
        public static string Check()
        {
            try
            {
                Directory.CreateDirectory(Paths.Dir);
                if (File.Exists(Paths.Paused)) return Blocked(PauseReason());

                var cfg = KV.Read(Paths.Config);
                int maxRun = MaxRunSec(cfg), idle = IdleSec(cfg);
                long now = DateTime.UtcNow.Ticks;
                var r = KV.Read(Paths.Run);
                long start, last;
                long.TryParse(KV.Get(r, "start", "0"), out start);
                long.TryParse(KV.Get(r, "last", "0"), out last);
                // A gap longer than the idle timeout ends a run; the next action starts a new one.
                if (start <= 0 || last <= 0 || TimeSpan.FromTicks(now - last).TotalSeconds > idle) start = now;
                if (maxRun > 0 && TimeSpan.FromTicks(now - start).TotalSeconds > maxRun)
                {
                    Pause("time");
                    return Blocked("time");
                }
                r["start"] = start.ToString();
                r["last"] = now.ToString();
                r.Remove("end");
                KV.Write(Paths.Run, r);
                // Re-check after the write: Stop pressed during the check still wins.
                if (File.Exists(Paths.Paused)) return Blocked(PauseReason());
                return null;
            }
            catch (Exception ex)
            {
                return "Claude PC Control blocked this action because its safety check failed (" + ex.Message + "). " +
                       "Do not retry computer-use or ghost-cursor actions this turn; tell the user and ask them to run 'pcctl status'.";
            }
        }
    }

    // ---------------------------------------------------------------- hook + CLI
    static class Hook
    {
        public const string PausedMessage =
            "The user took back control of the PC with the Claude PC Control overlay (Stop button or Ctrl+Alt+Backspace). " +
            "This computer-use or ghost-cursor action was blocked. Do not retry any computer-use or ghost-cursor action this turn; " +
            "tell the user what you were about to do and ask how to continue. Control unlocks when the user sends a new message or clicks Resume.";

        public static int Run(string evt)
        {
            string input = "";
            try { if (Console.IsInputRedirected) input = Console.In.ReadToEnd(); } catch { }
            string tool = Match(input, "\"tool_name\"\\s*:\\s*\"([^\"]+)\"");
            string session = Match(input, "\"session_id\"\\s*:\\s*\"([^\"]+)\"");

            switch (evt)
            {
                case "pre":
                    {
                        string block = Gate.Check();
                        if (block != null)
                        {
                            Console.Error.WriteLine(block);
                            return 2; // blocks the tool call; stderr goes back to Claude
                        }
                        SetActive(tool, session);
                        EnsureOverlay();
                        return 0;
                    }
                case "post":
                    {
                        var s = KV.Read(Paths.State);
                        if (KV.Get(s, "active", "0") == "1")
                        {
                            s["phase"] = "done";
                            s["ts"] = DateTime.UtcNow.Ticks.ToString();
                            KV.Write(Paths.State, s);
                        }
                        return 0;
                    }
                case "stop":
                    SetInactive();
                    return 0;
                case "prompt":
                    // The user is back at the keyboard: a new message unlocks a paused session
                    // and restarts the run time limit.
                    Gate.CheckIn();
                    return 0;
                default:
                    return 0;
            }
        }

        static string Match(string s, string pattern)
        {
            var m = Regex.Match(s ?? "", pattern);
            return m.Success ? m.Groups[1].Value : "";
        }

        public static void SetActive(string tool, string session)
        {
            var s = KV.Read(Paths.State);
            string now = DateTime.UtcNow.Ticks.ToString();
            if (KV.Get(s, "active", "0") != "1") s["since"] = now;
            s.Remove("end");
            s["active"] = "1";
            s["tool"] = tool ?? "";
            s["session"] = session ?? "";
            s["phase"] = "start";
            s["ts"] = now;
            s["seq"] = (long.Parse(KV.Get(s, "seq", "0")) + 1).ToString();
            s["time"] = DateTime.Now.ToString("HH:mm:ss");
            KV.Write(Paths.State, s);
        }

        public static void SetInactive()
        {
            var s = KV.Read(Paths.State);
            if (KV.Get(s, "active", "0") != "1") return; // cheap no-op on every Stop
            s.Remove("end");
            s["active"] = "0";
            s["ts"] = DateTime.UtcNow.Ticks.ToString();
            KV.Write(Paths.State, s);
        }

        public static void EnsureOverlay()
        {
            Mutex m;
            if (Mutex.TryOpenExisting(Paths.MutexName, out m)) { m.Dispose(); return; }
            // Avoid a burst of launches while the first one is still starting.
            try
            {
                if (File.Exists(Paths.Launching) &&
                    (DateTime.UtcNow - File.GetLastWriteTimeUtc(Paths.Launching)).TotalSeconds < 8) return;
                File.WriteAllText(Paths.Launching, "1");
            }
            catch { }
            if (!File.Exists(Paths.OverlayExe)) return;
            // explorer.exe starts it outside the Claude app's MSIX container, detached from the hook.
            var psi = new ProcessStartInfo("explorer.exe", "\"" + Paths.OverlayExe + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            Process.Start(psi);
        }
    }

    // ---------------------------------------------------------------- Win32
    static class Native
    {
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;
        public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
        public const int WM_HOTKEY = 0x312;
        public const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_NOREPEAT = 0x4000;
        public const uint VK_BACK = 0x08;

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
    }

    // ---------------------------------------------------------------- overlay
    class Overlay
    {
        static readonly Color Orange = Color.FromRgb(0xFF, 0x7A, 0x1A);
        static readonly Color Ink = Color.FromRgb(0x1C, 0x19, 0x16);

        readonly Application app;
        Window vig, outline, halo, pill;
        IntPtr vigH, outlineH, haloH, pillH;
        Grid vigFade, vigPulse;
        Ellipse ripple;
        Border outlineBox;
        TextBlock outlineTag, pillTitle, pillDetail, pillBtnText, pillHint;
        Ellipse pillDot;
        Border pillBtn;
        WF.NotifyIcon tray;
        WF.MenuItem trayPause;
        DispatcherTimer poll, track;

        bool shown, paused, excludeCapture = true;
        long lastSeq = -1;
        string tool = "";
        DateTime lastActionUtc = DateTime.MinValue;
        int timeoutSec = 120;
        SD.Rectangle monitor = SD.Rectangle.Empty;
        IntPtr lastFg = IntPtr.Zero;
        string lastFgName = "";
        bool lastFgSkip = true;

        // ghost cursor (ghost-cursor MCP): drawn at its own position, never the real mouse
        bool ghostMode;
        int ghostX, ghostY;
        double curGX = double.NaN, curGY = double.NaN;
        UIElement ghostArrow, haloRing;
        IntPtr ghostTop = IntPtr.Zero;
        readonly HashSet<int> ownPids = new HashSet<int> { Process.GetCurrentProcess().Id };

        static readonly HashSet<string> WatchTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "screenshot", "zoom", "cursor_position", "list_granted_applications", "request_access",
            "wait", "read_clipboard", "switch_display", "monitors", "move"
        };

        public Overlay(Application app) { this.app = app; }

        public void Start()
        {
            var cfg = KV.Read(Paths.Config);
            excludeCapture = KV.Get(cfg, "capture", "0") != "1";
            int t;
            if (int.TryParse(KV.Get(cfg, "timeout", "120"), out t) && t >= 10) timeoutSec = t;

            BuildVignette();
            BuildOutline();
            BuildHalo();
            BuildPill();
            BuildTray();

            poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
            poll.Tick += (s, e) => Poll();
            poll.Start();
            track = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            track.Tick += (s, e) => Track();
            Poll();
        }

        // ---- window helpers
        static Window MakeWindow(bool clickThrough)
        {
            var w = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                ResizeMode = ResizeMode.NoResize,
                Focusable = false,
                Left = -10000, Top = -10000
            };
            w.SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(w).Handle;
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_LAYERED;
                if (clickThrough) ex |= Native.WS_EX_TRANSPARENT;
                Native.SetWindowLong(h, Native.GWL_EXSTYLE, ex);
            };
            return w;
        }

        IntPtr Init(Window w)
        {
            var h = new WindowInteropHelper(w).EnsureHandle();
            if (excludeCapture) Native.SetWindowDisplayAffinity(h, Native.WDA_EXCLUDEFROMCAPTURE);
            return h;
        }

        static Color A(Color c, byte a) { return Color.FromArgb(a, c.R, c.G, c.B); }

        static Rectangle Edge(VerticalAlignment va, HorizontalAlignment ha, Point start, Point end, double size)
        {
            var g = new LinearGradientBrush { StartPoint = start, EndPoint = end };
            g.GradientStops.Add(new GradientStop(A(Orange, 165), 0.0));
            g.GradientStops.Add(new GradientStop(A(Orange, 70), 0.30));
            g.GradientStops.Add(new GradientStop(A(Orange, 18), 0.65));
            g.GradientStops.Add(new GradientStop(A(Orange, 0), 1.0));
            var r = new Rectangle { Fill = g, VerticalAlignment = va, HorizontalAlignment = ha, IsHitTestVisible = false };
            if (va == VerticalAlignment.Stretch) r.Width = size; else r.Height = size;
            return r;
        }

        // ---- the orange vignette over the whole monitor Claude is using
        void BuildVignette()
        {
            vig = MakeWindow(true);
            vigFade = new Grid { Opacity = 0 };
            vigPulse = new Grid();
            const double S = 140;
            vigPulse.Children.Add(Edge(VerticalAlignment.Top, HorizontalAlignment.Stretch, new Point(0, 0), new Point(0, 1), S));
            vigPulse.Children.Add(Edge(VerticalAlignment.Bottom, HorizontalAlignment.Stretch, new Point(0, 1), new Point(0, 0), S));
            vigPulse.Children.Add(Edge(VerticalAlignment.Stretch, HorizontalAlignment.Left, new Point(0, 0), new Point(1, 0), S));
            vigPulse.Children.Add(Edge(VerticalAlignment.Stretch, HorizontalAlignment.Right, new Point(1, 0), new Point(0, 0), S));
            vigPulse.Children.Add(new Border { BorderBrush = new SolidColorBrush(A(Orange, 235)), BorderThickness = new Thickness(4) });
            vigFade.Children.Add(vigPulse);
            vig.Content = vigFade;
            vigH = Init(vig);

            // slow breathing so it reads as "live", not as an alarm
            var breathe = new DoubleAnimation(1.0, 0.62, TimeSpan.FromSeconds(1.6))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            vigPulse.BeginAnimation(UIElement.OpacityProperty, breathe);
        }

        // ---- outline + tag on the window Claude is acting in
        void BuildOutline()
        {
            outline = MakeWindow(true);
            var root = new Grid { Opacity = 0 };
            outlineBox = new Border
            {
                BorderBrush = new SolidColorBrush(Orange),
                BorderThickness = new Thickness(3),
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(6),
                Effect = new DropShadowEffect { Color = Orange, BlurRadius = 16, ShadowDepth = 0, Opacity = 0.9 }
            };
            root.Children.Add(outlineBox);
            outlineTag = new TextBlock
            {
                Foreground = new SolidColorBrush(Ink), FontSize = 11, FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI")
            };
            var tag = new Border
            {
                Background = new SolidColorBrush(Orange), CornerRadius = new CornerRadius(0, 0, 6, 6),
                Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(22, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Child = outlineTag
            };
            root.Children.Add(tag);
            outline.Content = root;
            outlineH = Init(outline);
        }

        // ---- halo around the mouse cursor, ripple on each click/type
        void BuildHalo()
        {
            halo = MakeWindow(true);
            halo.Width = 150; halo.Height = 150;
            var root = new Grid { Opacity = 0 };
            haloRing = new Ellipse
            {
                Width = 40, Height = 40, Stroke = new SolidColorBrush(Orange), StrokeThickness = 2.5,
                Fill = new SolidColorBrush(A(Orange, 38)),
                Effect = new DropShadowEffect { Color = Orange, BlurRadius = 10, ShadowDepth = 0, Opacity = 0.8 }
            };
            root.Children.Add(haloRing);
            // ghost cursor: orange arrow whose tip sits at the window centre, plus a "Claude" tag
            var arrow = new Canvas { Width = 150, Height = 150, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M0,0 L0,17 L4.5,12.8 L7.6,19.6 L10.4,18.4 L7.4,11.8 L13,11.6 Z"),
                Fill = new SolidColorBrush(Orange), Stroke = new SolidColorBrush(Ink), StrokeThickness = 1.1,
                RenderTransform = new ScaleTransform(1.5, 1.5),
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 6, ShadowDepth = 1.5, Opacity = 0.55 }
            };
            Canvas.SetLeft(path, 75); Canvas.SetTop(path, 75);
            arrow.Children.Add(path);
            var tag = new Border
            {
                Background = new SolidColorBrush(Orange), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2),
                Child = new TextBlock { Text = "Claude", Foreground = new SolidColorBrush(Ink), FontSize = 11, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Segoe UI") }
            };
            Canvas.SetLeft(tag, 98); Canvas.SetTop(tag, 104);
            arrow.Children.Add(tag);
            root.Children.Add(arrow);
            ghostArrow = arrow;
            ripple = new Ellipse
            {
                Width = 40, Height = 40, Stroke = new SolidColorBrush(Orange), StrokeThickness = 3,
                Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1)
            };
            root.Children.Add(ripple);
            halo.Content = root;
            haloH = Init(halo);
        }

        // ---- status pill: what Claude is doing + Stop (clickable, never steals focus)
        void BuildPill()
        {
            pill = MakeWindow(false);
            pill.SizeToContent = SizeToContent.WidthAndHeight;
            var font = new FontFamily("Segoe UI");

            pillDot = new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Orange), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            pillDot.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromSeconds(0.8))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });

            pillTitle = new TextBlock { Text = "Claude is controlling your PC", Foreground = Brushes.White, FontFamily = font, FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            pillDetail = new TextBlock { Text = "", Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xBF, 0xB4)), FontFamily = font, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 14, 0), MinWidth = 130 };

            pillBtnText = new TextBlock { Text = "Stop", Foreground = new SolidColorBrush(Ink), FontFamily = font, FontSize = 13, FontWeight = FontWeights.Bold };
            pillHint = new TextBlock { Text = "Ctrl+Alt+Bksp", Foreground = new SolidColorBrush(A(Ink, 170)), FontFamily = font, FontSize = 10.5, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            btnRow.Children.Add(pillBtnText);
            btnRow.Children.Add(pillHint);
            pillBtn = new Border
            {
                Background = new SolidColorBrush(Orange), CornerRadius = new CornerRadius(14),
                Padding = new Thickness(14, 0, 14, 0), MinHeight = 32, Cursor = Cursors.Hand, Child = btnRow
            };
            pillBtn.MouseEnter += (s, e) => pillBtn.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x95, 0x47));
            pillBtn.MouseLeave += (s, e) => pillBtn.Background = new SolidColorBrush(paused ? Color.FromRgb(0xE8, 0xE2, 0xDA) : Orange);
            pillBtn.MouseLeftButtonUp += (s, e) => TogglePause();

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(pillDot);
            row.Children.Add(pillTitle);
            row.Children.Add(pillDetail);
            row.Children.Add(pillBtn);

            var card = new Border
            {
                Background = new SolidColorBrush(A(Ink, 240)),
                BorderBrush = new SolidColorBrush(A(Orange, 200)), BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(20), Padding = new Thickness(16, 6, 6, 6), Margin = new Thickness(14),
                Child = row, Opacity = 0,
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 }
            };
            pill.Content = card;
            pillH = Init(pill);

            var src = HwndSource.FromHwnd(pillH);
            src.AddHook(WndProc);
            Native.RegisterHotKey(pillH, 1, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Native.VK_BACK);
            app.Exit += (s, e) => Native.UnregisterHotKey(pillH, 1);
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY && wParam.ToInt32() == 1)
            {
                SetPaused(true);
                handled = true;
            }
            return IntPtr.Zero;
        }

        void BuildTray()
        {
            var bmp = new SD.Bitmap(32, 32);
            using (var g = SD.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(SD.Color.Transparent);
                using (var b = new SD.SolidBrush(SD.Color.FromArgb(255, 0x7A, 0x1A))) g.FillEllipse(b, 3, 3, 26, 26);
                using (var p = new SD.Pen(SD.Color.FromArgb(0x1C, 0x19, 0x16), 3)) g.DrawEllipse(p, 10, 10, 12, 12);
            }
            IntPtr hIcon = bmp.GetHicon();
            tray = new WF.NotifyIcon { Icon = SD.Icon.FromHandle(hIcon), Text = "Claude PC Control (idle)", Visible = true };
            var menu = new WF.ContextMenu();
            trayPause = new WF.MenuItem("Stop Claude's PC control (Ctrl+Alt+Backspace)", (s, e) => TogglePause());
            menu.MenuItems.Add(trayPause);
            menu.MenuItems.Add(new WF.MenuItem("Show test overlay (5 s)", (s, e) => TestFlash()));
            menu.MenuItems.Add(new WF.MenuItem("-"));
            menu.MenuItems.Add(new WF.MenuItem("Quit overlay", (s, e) => Shutdown()));
            tray.ContextMenu = menu;
            app.Exit += (s, e) => { tray.Visible = false; tray.Dispose(); Native.DestroyIcon(hIcon); };
        }

        void TestFlash()
        {
            Hook.SetActive("manual_test", "tray");
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            t.Tick += (s, e) => { t.Stop(); Hook.SetInactive(); };
            t.Start();
        }

        void Shutdown()
        {
            poll.Stop(); track.Stop();
            app.Shutdown();
        }

        void TogglePause() { SetPaused(!paused); }

        void SetPaused(bool p)
        {
            try
            {
                if (p) Gate.Pause("user");
                else Gate.CheckIn();
            }
            catch { }
            Poll();
        }

        // ---- state polling
        void Poll()
        {
            if (File.Exists(Paths.Quit)) { try { File.Delete(Paths.Quit); } catch { } Shutdown(); return; }

            var s = KV.Read(Paths.State);
            if (KV.Get(s, "end", "0") != "1" && s.Count > 0) return; // partial write, try next tick
            bool active = KV.Get(s, "active", "0") == "1";
            long ts; long.TryParse(KV.Get(s, "ts", "0"), out ts);
            long seq; long.TryParse(KV.Get(s, "seq", "0"), out seq);
            var last = ts > 0 ? new DateTime(ts, DateTimeKind.Utc) : DateTime.MinValue;
            if (active && (DateTime.UtcNow - last).TotalSeconds > timeoutSec) active = false; // failsafe

            bool p = File.Exists(Paths.Paused);
            if (p != paused) { paused = p; ApplyPausedLook(); }

            string rawTool = KV.Get(s, "tool", "");
            tool = ShortTool(rawTool);
            bool gm = active && rawTool.IndexOf("ghost-cursor", StringComparison.OrdinalIgnoreCase) >= 0;
            if (gm)
            {
                var g = KV.Read(Paths.Ghost);
                int gx, gy;
                if (int.TryParse(KV.Get(g, "x", ""), out gx) && int.TryParse(KV.Get(g, "y", ""), out gy)) { ghostX = gx; ghostY = gy; }
                else gm = false;
            }
            if (gm != ghostMode)
            {
                ghostMode = gm;
                ghostArrow.Visibility = gm ? Visibility.Visible : Visibility.Collapsed;
                haloRing.Visibility = gm ? Visibility.Collapsed : Visibility.Visible;
                curGX = double.NaN;
                lastFg = IntPtr.Zero;
            }
            if (ghostMode)
            {
                var top = Win.TopWindowAt(ghostX, ghostY, ownPids);
                if (top != IntPtr.Zero) ghostTop = top;
            }
            if (seq != lastSeq)
            {
                bool first = lastSeq < 0;
                lastSeq = seq;
                if (!first && active)
                {
                    lastActionUtc = last;
                    if (!WatchTools.Contains(tool)) Ripple();
                }
            }
            if (active && lastActionUtc == DateTime.MinValue) lastActionUtc = last;

            bool want = active;
            if (want && !shown) ShowAll();
            else if (!want && shown) HideAll();

            if (shown) UpdatePillText(active);
            tray.Text = paused ? "Claude PC Control (stopped)" : active ? "Claude PC Control (LIVE)" : "Claude PC Control (idle)";
        }

        static string ShortTool(string t)
        {
            if (string.IsNullOrEmpty(t)) return "";
            int i = t.LastIndexOf("__", StringComparison.Ordinal);
            if (i >= 0) t = t.Substring(i + 2);
            if (t.StartsWith("computer_", StringComparison.Ordinal)) t = t.Substring(9); // remote-devices naming
            return t;
        }

        void UpdatePillText(bool active)
        {
            if (paused)
            {
                pillTitle.Text = "You have control";
                pillDetail.Text = "Claude's PC actions are blocked";
                return;
            }
            bool watching = WatchTools.Contains(tool);
            pillTitle.Text = ghostMode ? "Claude's ghost cursor is working here"
                : watching ? "Claude is watching your screen" : "Claude is controlling your PC";
            double age = (DateTime.UtcNow - lastActionUtc).TotalSeconds;
            string when = age < 2 ? "now" : ((int)age) + "s ago";
            pillDetail.Text = (tool.Length > 0 ? tool.Replace('_', ' ') : "starting") + "  -  " + when;
        }

        void ApplyPausedLook()
        {
            var grey = Color.FromRgb(0xE8, 0xE2, 0xDA);
            pillBtnText.Text = paused ? "Resume" : "Stop";
            pillHint.Visibility = paused ? Visibility.Collapsed : Visibility.Visible;
            pillBtn.Background = new SolidColorBrush(paused ? grey : Orange);
            pillDot.Fill = new SolidColorBrush(paused ? Color.FromRgb(0x8A, 0x84, 0x7E) : Orange);
            trayPause.Text = paused ? "Resume Claude's PC control" : "Stop Claude's PC control (Ctrl+Alt+Backspace)";
            // control handed back: drop the vignette, halo and outline, keep the pill
            double to = paused ? 0 : 1;
            Fade(vigFade, to, 200);
            Fade((UIElement)halo.Content, to, 200);
            Fade((UIElement)outline.Content, paused ? 0 : (lastFgSkip ? 0 : 1), 200);
            UpdatePillText(true);
        }

        // ---- show / hide with ease-out fades
        static void Fade(UIElement el, double to, int ms)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
            { EasingFunction = new CubicEase { EasingMode = to > 0 ? EasingMode.EaseOut : EasingMode.EaseIn } };
            el.BeginAnimation(UIElement.OpacityProperty, a);
        }

        void ShowAll()
        {
            shown = true;
            monitor = SD.Rectangle.Empty;
            lastFg = IntPtr.Zero;
            foreach (var w in new[] { vig, outline, halo, pill }) w.Show();
            Track();
            if (!paused)
            {
                Fade(vigFade, 1, 260);
                Fade((UIElement)halo.Content, 1, 260);
            }
            var card = (Border)pill.Content;
            card.RenderTransform = new TranslateTransform(0, -12);
            card.RenderTransform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(-12, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } });
            Fade(card, 1, 260);
            track.Start();
        }

        void HideAll()
        {
            shown = false;
            Fade(vigFade, 0, 300);
            Fade((UIElement)halo.Content, 0, 200);
            Fade((UIElement)outline.Content, 0, 200);
            Fade((UIElement)pill.Content, 0, 220);
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(340) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (shown) return;
                track.Stop();
                foreach (var w in new[] { vig, outline, halo, pill }) w.Hide();
            };
            t.Start();
        }

        void Ripple()
        {
            if (paused) return;
            var st = (ScaleTransform)ripple.RenderTransform;
            var dur = TimeSpan.FromMilliseconds(520);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.6, 2.1, dur) { EasingFunction = ease });
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.6, 2.1, dur) { EasingFunction = ease });
            ripple.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, dur) { EasingFunction = ease });
        }

        // ---- per-frame placement (physical pixels; the process is per-monitor DPI aware)
        void Place(IntPtr h, int x, int y, int w, int hgt)
        {
            uint f = Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
            if (w <= 0) f |= Native.SWP_NOSIZE;
            Native.SetWindowPos(h, Native.HWND_TOPMOST, x, y, Math.Max(w, 0), Math.Max(hgt, 0), f);
        }

        void Track()
        {
            Native.POINT c;
            if (ghostMode)
            {
                // glide toward the ghost target (ease-out), snap when close
                if (double.IsNaN(curGX)) { curGX = ghostX; curGY = ghostY; }
                curGX += (ghostX - curGX) * 0.22; curGY += (ghostY - curGY) * 0.22;
                if (Math.Abs(ghostX - curGX) < 0.6 && Math.Abs(ghostY - curGY) < 0.6) { curGX = ghostX; curGY = ghostY; }
                c.X = (int)Math.Round(curGX); c.Y = (int)Math.Round(curGY);
            }
            else Native.GetCursorPos(out c);
            var screen = WF.Screen.FromPoint(new SD.Point(c.X, c.Y));
            var b = screen.Bounds;
            if (b != monitor)
            {
                monitor = b;
                Place(vigH, b.X, b.Y, b.Width, b.Height);
            }
            else Place(vigH, b.X, b.Y, 0, 0); // keep it on top

            Native.RECT hr;
            Native.GetWindowRect(haloH, out hr);
            int hw = hr.Right - hr.Left, hh = hr.Bottom - hr.Top;
            Place(haloH, c.X - hw / 2, c.Y - hh / 2, 0, 0);

            Native.RECT pr;
            Native.GetWindowRect(pillH, out pr);
            int pw = pr.Right - pr.Left;
            Place(pillH, b.X + (b.Width - pw) / 2, b.Y + 6, 0, 0);

            TrackForeground();
        }

        void TrackForeground()
        {
            IntPtr fg = ghostMode ? ghostTop : Native.GetForegroundWindow();
            if (fg != lastFg)
            {
                lastFg = fg;
                lastFgSkip = SkipWindow(fg, out lastFgName);
                outlineTag.Text = "Claude  -  " + lastFgName;
                if (!paused) Fade((UIElement)outline.Content, lastFgSkip ? 0 : 1, 180);
            }
            if (lastFgSkip) return;
            if (Native.IsIconic(fg)) { Fade((UIElement)outline.Content, 0, 120); lastFg = IntPtr.Zero; return; }
            Native.RECT r;
            if (Native.DwmGetWindowAttribute(fg, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out r, Marshal.SizeOf(typeof(Native.RECT))) != 0)
                Native.GetWindowRect(fg, out r);
            // pad so the glow sits just outside the window edge
            int pad = 6;
            Place(outlineH, r.Left - pad, r.Top - pad, (r.Right - r.Left) + pad * 2, (r.Bottom - r.Top) + pad * 2);
        }

        bool SkipWindow(IntPtr h, out string name)
        {
            name = "";
            if (h == IntPtr.Zero || h == vigH || h == outlineH || h == haloH || h == pillH) return true;
            var cls = new StringBuilder(256);
            Native.GetClassName(h, cls, cls.Capacity);
            string c = cls.ToString();
            if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd") return true;
            try
            {
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                using (var p = Process.GetProcessById((int)pid))
                {
                    name = p.ProcessName;
                    // Claude's own window is where you watch from, not what it controls.
                    if (name.Equals("claude", StringComparison.OrdinalIgnoreCase)) return true;
                    if (pid == (uint)Process.GetCurrentProcess().Id) return true;
                }
            }
            catch { }
            return false;
        }
    }
}
