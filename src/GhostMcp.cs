// ghostmcp.exe - MCP server (stdio, JSON-RPC) for Claude's ghost cursor.
// Clicks, types and scrolls by posting window messages (or UI Automation) straight to the
// window under the ghost point, so the user's real mouse and keyboard focus are not touched.
// Position lives in %USERPROFILE%\.claude\pc-control\ghost.txt; the overlay draws it.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using WF = System.Windows.Forms;

namespace ClaudePcControl
{
    class GhostError : Exception { public GhostError(string m) : base(m) { } }

    static class GhostMcp
    {
        const string Version = "1.1.0";
        const int MaxSide = 1280;
        static readonly JavaScriptSerializer J = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        static StreamWriter stdout;

        [DllImport("user32.dll", SetLastError = true)] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Native.POINT p);

        // Same tiers as the computer-use tool: browsers are read-only (use Claude in Chrome),
        // terminals and IDEs are click-only, Claude's own windows and credential prompts are off limits.
        static readonly HashSet<string> Browsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "iexplore", "arc", "librewolf", "waterfox" };
        static readonly HashSet<string> ClickOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "WindowsTerminal", "OpenConsole", "conhost", "cmd", "powershell", "pwsh", "powershell_ise", "mintty", "bash",
          "Code", "devenv", "idea64", "pycharm64", "rider64", "webstorm64", "clion64", "sublime_text", "notepad++", "t3code", "T3 Code (Beta)" };
        static readonly HashSet<string> Blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "claude", "ClaudePcControl", "consent", "CredentialUIBroker", "LockApp", "LogonUI", "Taskmgr", "regedit", "mmc" };

        public static int Main(string[] args)
        {
            var utf8 = new UTF8Encoding(false);
            stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
            var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
            try { Directory.CreateDirectory(Paths.Dir); } catch { }
            string line;
            while ((line = stdin.ReadLine()) != null)
            {
                if (line.Trim().Length == 0) continue;
                Dictionary<string, object> msg;
                try { msg = J.Deserialize<Dictionary<string, object>>(line); }
                catch { Send(Err(null, -32700, "parse error")); continue; }
                try { Handle(msg); }
                catch (Exception ex) { if (msg.ContainsKey("id")) Send(Err(msg["id"], -32603, ex.Message)); }
            }
            return 0;
        }

        static void Send(object o) { stdout.WriteLine(J.Serialize(o)); }
        static Dictionary<string, object> Ok(object id, object result)
        { return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "result", result } }; }
        static Dictionary<string, object> Err(object id, int code, string m)
        {
            return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id },
                { "error", new Dictionary<string, object> { { "code", code }, { "message", m } } } };
        }

        static void Handle(Dictionary<string, object> msg)
        {
            string method = msg.ContainsKey("method") ? (string)msg["method"] : "";
            if (!msg.ContainsKey("id")) return; // notification
            object id = msg["id"];
            var prm = msg.ContainsKey("params") ? msg["params"] as Dictionary<string, object> : null;
            switch (method)
            {
                case "initialize":
                    string pv = prm != null && prm.ContainsKey("protocolVersion") ? (string)prm["protocolVersion"] : "2025-06-18";
                    Send(Ok(id, new Dictionary<string, object> {
                        { "protocolVersion", pv },
                        { "capabilities", new Dictionary<string, object> { { "tools", new Dictionary<string, object>() } } },
                        { "serverInfo", new Dictionary<string, object> { { "name", "ghost-cursor" }, { "version", Version } } },
                        { "instructions", "Claude's ghost cursor: works on a monitor without moving the user's real mouse or keyboard focus. Start with screenshot, give coordinates in that screenshot's frame, and check every action with a new screenshot." }
                    }));
                    return;
                case "ping": Send(Ok(id, new Dictionary<string, object>())); return;
                case "tools/list": Send(Ok(id, new Dictionary<string, object> { { "tools", ToolList() } })); return;
                case "tools/call":
                    {
                        string name = (string)prm["name"];
                        var a = prm.ContainsKey("arguments") && prm["arguments"] != null
                            ? (Dictionary<string, object>)prm["arguments"] : new Dictionary<string, object>();
                        object content; bool isError = false;
                        try { content = Call(name, a); }
                        catch (GhostError ge) { content = new object[] { Text(ge.Message) }; isError = true; }
                        catch (Exception ex) { content = new object[] { Text("ghost-cursor failed: " + ex.Message) }; isError = true; }
                        Send(Ok(id, new Dictionary<string, object> { { "content", content }, { "isError", isError } }));
                        return;
                    }
                default: Send(Err(id, -32601, "method not found: " + method)); return;
            }
        }

        // ------------------------------------------------------------------ tool schema
        static Dictionary<string, object> Prop(string type, string desc)
        { return new Dictionary<string, object> { { "type", type }, { "description", desc } }; }
        static Dictionary<string, object> Tool(string name, string desc, Dictionary<string, object> props, params string[] req)
        {
            return new Dictionary<string, object> { { "name", name }, { "description", desc },
                { "inputSchema", new Dictionary<string, object> { { "type", "object" }, { "properties", props }, { "required", req } } } };
        }

        static object[] ToolList()
        {
            var xy = new Func<Dictionary<string, object>>(() => new Dictionary<string, object> {
                { "x", Prop("number", "x in the frame of the latest ghost screenshot of the ghost monitor") },
                { "y", Prop("number", "y in the frame of the latest ghost screenshot of the ghost monitor") } });
            var click = xy();
            click["button"] = new Dictionary<string, object> { { "type", "string" }, { "enum", new[] { "left", "right", "middle" } }, { "description", "default left" } };
            click["clicks"] = Prop("integer", "1 (default) or 2 for double-click");
            click["method"] = new Dictionary<string, object> { { "type", "string" }, { "enum", new[] { "auto", "message", "uia" } },
                { "description", "auto (default): UI Automation for Electron/WPF/UWP windows, window messages otherwise" } };
            var type = new Dictionary<string, object> {
                { "text", Prop("string", "text to type; \\n becomes Enter") },
                { "x", Prop("number", "optional: move the ghost here first (no click)") }, { "y", Prop("number", "optional") },
                { "replace", Prop("boolean", "set the whole field value through UI Automation instead of typing") } };
            var key = new Dictionary<string, object> {
                { "key", Prop("string", "one key: enter, tab, escape, backspace, delete, space, up, down, left, right, home, end, pageup, pagedown, f1-f12. No modifier combos.") },
                { "repeat", Prop("integer", "default 1") } };
            var scroll = xy();
            scroll["direction"] = new Dictionary<string, object> { { "type", "string" }, { "enum", new[] { "up", "down", "left", "right" } } };
            scroll["amount"] = Prop("integer", "wheel ticks, default 3");
            var shot = new Dictionary<string, object> { { "monitor", Prop("integer", "monitor index from monitors; sets the ghost monitor. Default: current ghost monitor") } };
            return new object[] {
                Tool("monitors", "List monitors: index, size, which one the user's real cursor is on, and which one the ghost cursor uses.", new Dictionary<string, object>()),
                Tool("screenshot", "Screenshot of the ghost monitor (or the given one, which then becomes the ghost monitor). The ghost cursor is drawn as an orange arrow. All other ghost tools take x,y in this screenshot's frame.", shot),
                Tool("click", "Click at x,y on the ghost monitor without moving the user's mouse. Posts the click to the window under the point (or presses the control through UI Automation). Moves the ghost cursor there. Check the result with screenshot: some apps (games, DirectX, some browsers) ignore posted clicks.", click, "x", "y"),
                Tool("move", "Move the ghost cursor to x,y and send a hover (mouse move) to the window there.", xy(), "x", "y"),
                Tool("type", "Type text into the window under the ghost cursor (click the text box first). Does not change the user's keyboard focus. Refused in password fields, terminals, IDEs and browsers.", type, "text"),
                Tool("key", "Press one key in the window under the ghost cursor. No Ctrl/Alt/Win combos: those need real focus, so ask the user before switching to computer use.", key, "key"),
                Tool("scroll", "Scroll the window under x,y with the mouse wheel, without moving the user's mouse.", scroll, "x", "y", "direction")
            };
        }

        static Dictionary<string, object> Text(string t)
        { return new Dictionary<string, object> { { "type", "text" }, { "text", t } }; }

        // ------------------------------------------------------------------ dispatch
        static object Call(string name, Dictionary<string, object> a)
        {
            // Every tool except monitors goes through the shared gate here, inside the server,
            // so Stop and the time limit apply to any agent that launches ghostmcp, hooks or not.
            if (name != "monitors")
            {
                string block = Gate.Check();
                if (block != null) throw new GhostError(block);
                ShowOverlay(name);
            }
            switch (name)
            {
                case "monitors": return new object[] { Text(Monitors()) };
                case "screenshot": return Screenshot(a);
                case "click": return new object[] { Text(Click(a)) };
                case "move": return new object[] { Text(Move(a)) };
                case "type": return new object[] { Text(TypeText(a)) };
                case "key": return new object[] { Text(Key(a)) };
                case "scroll": return new object[] { Text(Scroll(a)) };
                default: throw new GhostError("unknown tool " + name);
            }
        }

        /// Shows the overlay (vignette, ghost arrow, Stop button) for this action. Claude Code's hook
        /// already did this just before the call; other agents have no hook, so the server does it.
        /// No overlay exe means no Stop button: refuse instead of acting unseen.
        static void ShowOverlay(string name)
        {
            if (!File.Exists(Paths.OverlayExe))
                throw new GhostError("Refused: the Claude PC Control overlay (" + Paths.OverlayExe + ") is missing, so the user would have no Stop button. Reinstall claude-pc-control.");
            string tool = "mcp__ghost-cursor__" + name;
            var s = KV.Read(Paths.State);
            long ts; long.TryParse(KV.Get(s, "ts", "0"), out ts);
            bool fresh = KV.Get(s, "active", "0") == "1" && KV.Get(s, "tool", "") == tool &&
                         KV.Get(s, "phase", "") == "start" && TimeSpan.FromTicks(DateTime.UtcNow.Ticks - ts).TotalSeconds < 3;
            if (!fresh) Hook.SetActive(tool, "ghostmcp");
            Hook.EnsureOverlay();
        }

        static double Num(Dictionary<string, object> a, string k, double def)
        { return a.ContainsKey(k) && a[k] != null ? Convert.ToDouble(a[k]) : def; }
        static string Str(Dictionary<string, object> a, string k, string def)
        { return a.ContainsKey(k) && a[k] != null ? Convert.ToString(a[k]) : def; }

        // ------------------------------------------------------------------ monitors + ghost state
        static WF.Screen[] Screens { get { return WF.Screen.AllScreens; } }

        static int UserMonitor()
        {
            Native.POINT c; GetCursorPos(out c);
            var s = Screens;
            for (int i = 0; i < s.Length; i++) if (s[i].Bounds.Contains(c.X, c.Y)) return i;
            return 0;
        }

        static int GhostMonitor()
        {
            var g = KV.Read(Paths.Ghost);
            var s = Screens;
            string dev = KV.Get(g, "device", "");
            for (int i = 0; i < s.Length; i++) if (s[i].DeviceName == dev) return i;
            // default: a monitor the user's cursor is not on, secondary first
            int user = UserMonitor();
            for (int i = 0; i < s.Length; i++) if (i != user && !s[i].Primary) return i;
            for (int i = 0; i < s.Length; i++) if (i != user) return i;
            return 0;
        }

        static double Scale(Rectangle b) { return Math.Min(1.0, (double)MaxSide / Math.Max(b.Width, b.Height)); }

        static void SaveGhost(int mon, int sx, int sy, string action)
        {
            var g = new Dictionary<string, string>();
            g["device"] = Screens[mon].DeviceName;
            g["x"] = sx.ToString(); g["y"] = sy.ToString();
            g["action"] = action;
            g["ts"] = DateTime.UtcNow.Ticks.ToString();
            KV.Write(Paths.Ghost, g);
        }

        static bool GhostPos(out int sx, out int sy)
        {
            var g = KV.Read(Paths.Ghost);
            sx = 0; sy = 0;
            return int.TryParse(KV.Get(g, "x", ""), out sx) & int.TryParse(KV.Get(g, "y", ""), out sy) && g.ContainsKey("x");
        }

        static void ToScreen(Dictionary<string, object> a, out int mon, out int sx, out int sy)
        {
            mon = GhostMonitor();
            var b = Screens[mon].Bounds;
            double s = Scale(b);
            double fx = Num(a, "x", -1), fy = Num(a, "y", -1);
            int fw = (int)Math.Round(b.Width * s), fh = (int)Math.Round(b.Height * s);
            if (fx < 0 || fy < 0 || fx >= fw || fy >= fh)
                throw new GhostError("x,y (" + fx + "," + fy + ") is outside the ghost monitor frame " + fw + "x" + fh + ". Take a screenshot first.");
            sx = b.X + (int)Math.Round(fx / s);
            sy = b.Y + (int)Math.Round(fy / s);
        }

        static string Monitors()
        {
            var s = Screens; int user = UserMonitor(), ghost = GhostMonitor();
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                var b = s[i].Bounds; double sc = Scale(b);
                sb.Append(i).Append(": ").Append(s[i].DeviceName).Append("  ").Append(b.Width).Append('x').Append(b.Height)
                  .Append(b.Height > b.Width ? " portrait" : "").Append(s[i].Primary ? "  primary" : "")
                  .Append("  frame ").Append((int)Math.Round(b.Width * sc)).Append('x').Append((int)Math.Round(b.Height * sc))
                  .Append(i == user ? "  <- user's real cursor" : "").Append(i == ghost ? "  <- ghost cursor" : "").Append('\n');
            }
            if (user == ghost) sb.Append("Note: the ghost monitor is the one the user is using; prefer another monitor (screenshot monitor=N) unless asked.\n");
            return sb.ToString();
        }

        // ------------------------------------------------------------------ screenshot
        static object Screenshot(Dictionary<string, object> a)
        {
            var s = Screens;
            int mon = a.ContainsKey("monitor") && a["monitor"] != null ? Convert.ToInt32(a["monitor"]) : GhostMonitor();
            if (mon < 0 || mon >= s.Length) throw new GhostError("no monitor " + mon + "; see monitors");
            var b = s[mon].Bounds;
            int gx, gy;
            bool have = GhostPos(out gx, out gy) && KV.Get(KV.Read(Paths.Ghost), "device", "") == s[mon].DeviceName;
            if (!have) { gx = b.X + b.Width / 2; gy = b.Y + b.Height / 2; }
            SaveGhost(mon, gx, gy, "screenshot");

            double sc = Scale(b);
            int fw = (int)Math.Round(b.Width * sc), fh = (int)Math.Round(b.Height * sc);
            string b64;
            var allow = AllowedApps();
            int hidden = 0;
            using (var full = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(full)) g.CopyFromScreen(b.X, b.Y, 0, 0, b.Size);
                if (allow != null) hidden = MaskDisallowed(full, b, allow);
                using (var small = new Bitmap(fw, fh, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(small))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(full, 0, 0, fw, fh);
                        DrawGhost(g, (float)((gx - b.X) * sc), (float)((gy - b.Y) * sc));
                    }
                    var enc = ImageCodecInfo.GetImageEncoders().First(e => e.MimeType == "image/jpeg");
                    var ep = new EncoderParameters(1);
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
                    using (var ms = new MemoryStream()) { small.Save(ms, enc, ep); b64 = Convert.ToBase64String(ms.ToArray()); }
                }
            }
            int user = UserMonitor();
            string info = "Ghost monitor " + mon + " (" + s[mon].DeviceName + ", " + b.Width + "x" + b.Height + "). Frame " + fw + "x" + fh +
                          ": give x,y in this frame. Ghost cursor (orange arrow) at " + (int)((gx - b.X) * sc) + "," + (int)((gy - b.Y) * sc) + "." +
                          (user == mon ? " The user's real cursor is on this monitor too: they may be working here." : " The user's real cursor is on monitor " + user + ".") +
                          (allow != null ? " Only allowed apps are shown (allow_apps: " + string.Join(", ", allow) + "); " + hidden + " other window(s) and anything outside allowed windows are hatched out." : "");
            return new object[] { Text(info), new Dictionary<string, object> { { "type", "image" }, { "data", b64 }, { "mimeType", "image/jpeg" } } };
        }

        static void DrawGhost(Graphics g, float x, float y)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var pts = new[] { new PointF(0, 0), new PointF(0, 17), new PointF(4.5f, 12.8f), new PointF(7.6f, 19.6f),
                              new PointF(10.4f, 18.4f), new PointF(7.4f, 11.8f), new PointF(13, 11.6f) };
            for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(x + pts[i].X * 1.3f, y + pts[i].Y * 1.3f);
            using (var br = new SolidBrush(Color.FromArgb(255, 0x7A, 0x1A))) g.FillPolygon(br, pts);
            using (var pen = new Pen(Color.FromArgb(0x1C, 0x19, 0x16), 1.4f)) g.DrawPolygon(pen, pts);
        }

        // ------------------------------------------------------------------ targeting + safety
        class Target { public IntPtr Top, Child; public string Proc, Title, Cls; }

        static Target Find(int sx, int sy, string action)
        {
            var t = new Target();
            t.Top = Win.TopWindowAt(sx, sy, Win.OwnPids());
            if (t.Top == IntPtr.Zero) throw new GhostError("No window at that point.");
            t.Child = Win.DeepestChild(t.Top, sx, sy);
            t.Proc = Win.ProcName(t.Top);
            t.Title = Win.Title(t.Top);
            t.Cls = Win.Class(t.Child);
            if (Blocked.Contains(t.Proc))
                throw new GhostError("Refused: the ghost cursor does not act in " + t.Proc + " (Claude's own window, system or credential prompts). Ask the user to do this step.");
            var allow = AllowedApps();
            if (allow != null && !allow.Contains(t.Proc))
                throw new GhostError("Refused: " + t.Proc + " is not in allow_apps (" + Paths.Config + "). The ghost cursor only acts in allowed apps. Ask the user to add it or to do this step.");
            if (Browsers.Contains(t.Proc) && action != "move")
                throw new GhostError("Refused: " + t.Proc + " is a browser. Use the Claude in Chrome tools for web pages; the ghost cursor treats browsers as read-only, like computer use.");
            if (ClickOnly.Contains(t.Proc) && (action == "type" || action == "key"))
                throw new GhostError("Refused: " + t.Proc + " is a terminal or code editor; typing there is blocked (click-only, like computer use). Use the shell tools instead.");
            return t;
        }

        /// allow_apps in config.txt: comma-separated process names (spotify, notepad, explorer...).
        /// null = not set, every app is allowed (the tier rules above still apply).
        static HashSet<string> AllowedApps()
        {
            string v = KV.Get(KV.Read(Paths.Config), "allow_apps", "").Trim();
            if (v.Length == 0) return null;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in v.Split(','))
            {
                string p = part.Trim();
                if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) p = p.Substring(0, p.Length - 4);
                if (p.Length > 0) set.Add(p);
            }
            return set;
        }

        /// Paints over every part of the monitor that is not an allowed app's visible window
        /// (other apps, and the desktop and taskbar unless explorer is allowed). Returns how many
        /// windows were hidden. Overlay windows are skipped: they are excluded from capture anyway.
        static int MaskDisallowed(Bitmap full, Rectangle b, HashSet<string> allow)
        {
            int hidden = 0;
            var covered = new Region(); covered.MakeEmpty();
            var shown = new Region(); shown.MakeEmpty();
            foreach (var w in Win.VisibleWindows(Win.OwnPids()))
            {
                var r = Rectangle.FromLTRB(w.Value.Left, w.Value.Top, w.Value.Right, w.Value.Bottom);
                if (!r.IntersectsWith(b)) continue;
                if (allow.Contains(Win.ProcName(w.Key)))
                {
                    var vis = new Region(r);
                    vis.Exclude(covered);
                    shown.Union(vis);
                    vis.Dispose();
                }
                else hidden++;
                covered.Union(r);
            }
            var mask = new Region(b);
            mask.Exclude(shown);
            mask.Translate(-b.X, -b.Y);
            using (var g = Graphics.FromImage(full))
            using (var br = new HatchBrush(HatchStyle.WideUpwardDiagonal, Color.FromArgb(0x2A, 0x26, 0x22), Color.FromArgb(0x1C, 0x19, 0x16)))
                g.FillRegion(br, mask);
            mask.Dispose(); covered.Dispose(); shown.Dispose();
            return hidden;
        }

        static string Describe(Target t)
        { return t.Proc + " window \"" + Trunc(t.Title, 60) + "\" (control class " + t.Cls + ")"; }
        static string Trunc(string s, int n) { return s.Length > n ? s.Substring(0, n) + "..." : s; }

        static IntPtr MakeLParam(int lo, int hi) { return (IntPtr)(((short)hi << 16) | ((short)lo & 0xFFFF)); }

        static void Post(IntPtr h, uint m, IntPtr w, IntPtr l)
        {
            if (!PostMessage(h, m, w, l))
            {
                int e = Marshal.GetLastWin32Error();
                if (e == 5) throw new GhostError("Blocked by Windows: that window runs as administrator, so a normal process cannot send it input. Ask the user to do this step.");
                throw new GhostError("PostMessage failed, error " + e);
            }
        }

        static bool NeedsUia(string cls)
        {
            return cls.StartsWith("Chrome_", StringComparison.Ordinal) || cls.StartsWith("HwndWrapper", StringComparison.Ordinal) ||
                   cls.StartsWith("Windows.UI.", StringComparison.Ordinal) || cls == "ApplicationFrameWindow" ||
                   cls.StartsWith("Qt", StringComparison.Ordinal) || cls.StartsWith("Mozilla", StringComparison.Ordinal);
        }

        // ------------------------------------------------------------------ actions
        static string Click(Dictionary<string, object> a)
        {
            int mon, sx, sy; ToScreen(a, out mon, out sx, out sy);
            var t = Find(sx, sy, "click");
            string button = Str(a, "button", "left").ToLowerInvariant();
            int clicks = (int)Num(a, "clicks", 1);
            string method = Str(a, "method", "auto").ToLowerInvariant();
            SaveGhost(mon, sx, sy, "click");

            string how = null;
            bool tryUia = button == "left" && clicks == 1 && (method == "uia" || (method == "auto" && NeedsUia(t.Cls)));
            if (tryUia) how = UiaPress(sx, sy);
            if (how == null)
            {
                if (method == "uia") throw new GhostError("UI Automation found nothing to press at that point in " + Describe(t) + ". Try method=message.");
                MessageClick(t.Child, sx, sy, button, clicks);
                how = "window messages (" + button + (clicks == 2 ? " double" : "") + " click)";
            }
            return "Ghost " + (clicks == 2 ? "double-" : "") + "clicked in " + Describe(t) + " via " + how +
                   ". The user's mouse did not move. Take a screenshot to check it worked.";
        }

        static void MessageClick(IntPtr h, int sx, int sy, string button, int clicks)
        {
            var p = new Native.POINT { X = sx, Y = sy };
            Win.ScreenToClient(h, ref p);
            IntPtr lp = MakeLParam(p.X, p.Y);
            uint down = 0x201, up = 0x202, dbl = 0x203; int mk = 1;
            if (button == "right") { down = 0x204; up = 0x205; dbl = 0x206; mk = 2; }
            else if (button == "middle") { down = 0x207; up = 0x208; dbl = 0x209; mk = 0x10; }
            Post(h, 0x200, IntPtr.Zero, lp);
            Post(h, down, (IntPtr)mk, lp);
            Post(h, up, IntPtr.Zero, lp);
            if (clicks >= 2) { Post(h, dbl, (IntPtr)mk, lp); Post(h, up, IntPtr.Zero, lp); }
            Thread.Sleep(60);
        }

        /// Press the control under the point through UI Automation. Returns null when nothing pressable.
        static string UiaPress(int sx, int sy)
        {
            string result = null, pending = null;
            var th = new Thread(() =>
            {
                try
                {
                    var el = AutomationElement.FromPoint(new System.Windows.Point(sx, sy));
                    var own = Win.OwnPids();
                    for (int depth = 0; el != null && depth < 4; depth++)
                    {
                        if (own.Contains(el.Current.ProcessId)) return;
                        string label = el.Current.ControlType.ProgrammaticName.Replace("ControlType.", "") + " \"" + Trunc(el.Current.Name, 40) + "\"";
                        object pat;
                        if (el.TryGetCurrentPattern(InvokePattern.Pattern, out pat)) { pending = "UI Automation Invoke on " + label; ((InvokePattern)pat).Invoke(); result = pending; return; }
                        if (el.TryGetCurrentPattern(TogglePattern.Pattern, out pat)) { pending = "UI Automation Toggle on " + label; ((TogglePattern)pat).Toggle(); result = pending; return; }
                        if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pat)) { pending = "UI Automation Select on " + label; ((SelectionItemPattern)pat).Select(); result = pending; return; }
                        if (el.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out pat))
                        {
                            var ec = (ExpandCollapsePattern)pat;
                            if (ec.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) { pending = "UI Automation Expand on " + label; ec.Expand(); }
                            else { pending = "UI Automation Collapse on " + label; ec.Collapse(); }
                            result = pending;
                            return;
                        }
                        el = TreeWalker.ControlViewWalker.GetParent(el);
                    }
                }
                catch { }
            });
            th.SetApartmentState(ApartmentState.MTA);
            th.IsBackground = true;
            th.Start();
            // Invoke can block while a dialog it opened is up: do not hang the tool on it.
            if (!th.Join(3000) && pending != null) return pending + " (still running: a dialog may have opened)";
            return result;
        }

        static string Move(Dictionary<string, object> a)
        {
            int mon, sx, sy; ToScreen(a, out mon, out sx, out sy);
            SaveGhost(mon, sx, sy, "move");
            var top = Win.TopWindowAt(sx, sy, Win.OwnPids());
            if (top == IntPtr.Zero) return "Ghost cursor moved (no window there).";
            var t = Find(sx, sy, "move");
            if (!Browsers.Contains(t.Proc))
            {
                var p = new Native.POINT { X = sx, Y = sy };
                Win.ScreenToClient(t.Child, ref p);
                Post(t.Child, 0x200, IntPtr.Zero, MakeLParam(p.X, p.Y));
            }
            return "Ghost cursor moved over " + Describe(t) + ".";
        }

        static Target AtGhost(Dictionary<string, object> a, string action, out int mon, out int sx, out int sy)
        {
            if (a.ContainsKey("x") && a.ContainsKey("y")) { ToScreen(a, out mon, out sx, out sy); SaveGhost(mon, sx, sy, action); }
            else
            {
                mon = GhostMonitor();
                if (!GhostPos(out sx, out sy)) throw new GhostError("The ghost cursor has no position yet: click the text box first.");
                SaveGhost(mon, sx, sy, action);
            }
            return Find(sx, sy, action);
        }

        static string TypeText(Dictionary<string, object> a)
        {
            string text = Str(a, "text", "");
            int mon, sx, sy;
            var t = AtGhost(a, "type", out mon, out sx, out sy);
            AutomationElement el = null;
            try { el = AutomationElement.FromPoint(new System.Windows.Point(sx, sy)); } catch { }
            try
            {
                if (el != null && el.Current.IsPassword)
                    throw new GhostError("Refused: that is a password field. Ask the user to type it.");
            }
            catch (GhostError) { throw; }
            catch { }

            if (a.ContainsKey("replace") && Convert.ToBoolean(a["replace"]))
            {
                object pat;
                if (el == null || !el.TryGetCurrentPattern(ValuePattern.Pattern, out pat))
                    throw new GhostError("UI Automation has no settable value at the ghost cursor in " + Describe(t) + ". Type without replace.");
                var vp = (ValuePattern)pat;
                if (vp.Current.IsReadOnly) throw new GhostError("That field is read-only.");
                vp.SetValue(text);
                return "Set the field value (" + text.Length + " chars) in " + Describe(t) + " through UI Automation.";
            }

            foreach (char ch in text.Replace("\r\n", "\n"))
            {
                char c = ch == '\n' ? '\r' : ch;
                Post(t.Child, 0x102, (IntPtr)c, (IntPtr)1); // WM_CHAR
            }
            Thread.Sleep(40);
            return "Typed " + text.Length + " chars into " + Describe(t) + " via WM_CHAR. The user's keyboard focus did not change. Take a screenshot to check it landed.";
        }

        static readonly Dictionary<string, uint> Vk = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
        {
            { "enter", 0x0D }, { "return", 0x0D }, { "tab", 0x09 }, { "escape", 0x1B }, { "esc", 0x1B }, { "backspace", 0x08 },
            { "delete", 0x2E }, { "del", 0x2E }, { "space", 0x20 }, { "up", 0x26 }, { "down", 0x28 }, { "left", 0x25 }, { "right", 0x27 },
            { "home", 0x24 }, { "end", 0x23 }, { "pageup", 0x21 }, { "pagedown", 0x22 }
        };

        static string Key(Dictionary<string, object> a)
        {
            string k = Str(a, "key", "").Trim();
            if (k.Contains("+")) throw new GhostError("Key combos (" + k + ") need real keyboard focus, which the ghost cursor does not take. Ask the user before switching to computer use.");
            uint vk;
            if (!Vk.TryGetValue(k, out vk))
            {
                int f;
                if (k.Length > 1 && (k[0] == 'f' || k[0] == 'F') && int.TryParse(k.Substring(1), out f) && f >= 1 && f <= 12) vk = (uint)(0x6F + f);
                else throw new GhostError("Unknown key " + k);
            }
            int repeat = Math.Max(1, Math.Min(100, (int)Num(a, "repeat", 1)));
            int mon, sx, sy;
            var t = AtGhost(a, "key", out mon, out sx, out sy);
            uint scan = MapVirtualKey(vk, 0);
            IntPtr dl = new IntPtr((long)(1 | (scan << 16)));
            IntPtr ul = new IntPtr(unchecked((int)(1 | (scan << 16) | (1u << 30) | (1u << 31))));
            int ch = vk == 0x0D ? 13 : vk == 0x09 ? 9 : vk == 0x08 ? 8 : vk == 0x1B ? 27 : vk == 0x20 ? 32 : 0;
            for (int i = 0; i < repeat; i++)
            {
                Post(t.Child, 0x100, new IntPtr((long)vk), dl);
                if (ch != 0) Post(t.Child, 0x102, (IntPtr)ch, dl);
                Post(t.Child, 0x101, new IntPtr((long)vk), ul);
            }
            Thread.Sleep(40);
            return "Pressed " + k + (repeat > 1 ? " x" + repeat : "") + " in " + Describe(t) + ".";
        }

        static string Scroll(Dictionary<string, object> a)
        {
            int mon, sx, sy; ToScreen(a, out mon, out sx, out sy);
            var t = Find(sx, sy, "scroll");
            SaveGhost(mon, sx, sy, "scroll");
            string dir = Str(a, "direction", "down").ToLowerInvariant();
            int amount = Math.Max(1, Math.Min(50, (int)Num(a, "amount", 3)));
            bool horiz = dir == "left" || dir == "right";
            int delta = 120 * ((dir == "up" || dir == "right") ? 1 : -1);
            for (int i = 0; i < amount; i++)
            {
                Post(t.Child, horiz ? 0x20Eu : 0x20Au, (IntPtr)(delta << 16), MakeLParam(sx, sy));
                Thread.Sleep(15);
            }
            return "Scrolled " + dir + " x" + amount + " in " + Describe(t) + ".";
        }
    }
}
