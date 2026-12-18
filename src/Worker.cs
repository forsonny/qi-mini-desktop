using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Forms;

class QiWorker {
    const int MaxScreenshotPngBytes = 900000;
    static readonly string[] BlockedFragments = {
        "1password", "bitwarden", "dashlane", "lastpass", "nordpass", "proton pass",
        "credentialui", "credential dialog", "windows security", "logonui", "consent",
        "qi mini desktop setup", "qi mini desktop | physical control",
        "qi mini desktop - sign in locally", "qi mini desktop - child desktop", "qi mini desktop - pip",
        "keepass", "password manager"
    };
    static readonly string[] PreferOps = {
        "click", "invoke", "select", "toggle", "scroll", "set", "move", "drag", "photoshopSelect"
    };
    static readonly Regex SafeAppName = new Regex(@"^[a-zA-Z0-9_. -]+$", RegexOptions.Compiled);
    static readonly Regex WindowTokenRe = new Regex(@"^\d+-\d+-\d+-(\d+)$", RegexOptions.Compiled);
    static readonly Regex RuntimeIdRe = new Regex(@"^-?\d+(_-?\d+)+$", RegexOptions.Compiled);
    static readonly Regex ExePathRe = new Regex(@"^[A-Za-z]:\\.+\.exe$", RegexOptions.Compiled);
    static readonly Regex ChannelRe = new Regex(@"^QiMini-[a-f0-9]{32}$", RegexOptions.Compiled);
    static readonly HashSet<string> BlockedExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "rundll32", "regsvr32"
    };
    static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

    readonly int childId;
    readonly int parentSession;
    readonly string channel;
    readonly int session;
    readonly string focusDir;
    readonly Mutex mutex;
    readonly EventWaitHandle paused;
    readonly JavaScriptSerializer json;

    readonly Dictionary<string, IntPtr> handleCache = new Dictionary<string, IntPtr>();
    readonly Dictionary<string, int> timings = new Dictionary<string, int>();
    readonly Dictionary<string, long> lastActionTicks = new Dictionary<string, long>();
    string captureToken;
    AutomationElement captureRoot;
    string activeMode = "background";
    QiPhysicalGuard physicalGuard;

    sealed class WorkItem {
        public string Line;
        public ManualResetEventSlim Done = new ManualResetEventSlim(false);
        public string Reply;
    }

    sealed class WinInfo {
        public string Window;
        public string App;
        public string HostedApp;
        public string Title;
        public bool Focused;
        public string[] PreferChildFor;
        public Dictionary<string, object> ToMap() {
            var d = new Dictionary<string, object> {
                { "window", Window },
                { "app", App },
                { "title", Title },
                { "focused", Focused }
            };
            if (!string.IsNullOrEmpty(HostedApp)) d["hostedApp"] = HostedApp;
            if (PreferChildFor != null && PreferChildFor.Length > 0) d["preferChildFor"] = PreferChildFor;
            return d;
        }
    }

    public QiWorker(int childId, int parentSession, string channel) {
        this.childId = childId;
        this.parentSession = parentSession;
        this.channel = channel ?? "";
        session = Process.GetCurrentProcess().SessionId;
        if (childId > 0 && (session != childId || session == parentSession || !ChannelRe.IsMatch(this.channel)))
            throw new Exception("Wrong child session");
        focusDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"QiMiniDesktop\focus-v1");
        mutex = new Mutex(false, @"Local\QiMiniDesktop-Input");
        if (childId > 0) paused = EventWaitHandle.OpenExisting(@"Global\" + this.channel + "-pause");
        json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024, RecursionLimit = 64 };
    }

    static IntPtr GetForegroundRoot(IntPtr fg) {
        if (fg == IntPtr.Zero) return IntPtr.Zero;
        IntPtr top = QiFocus.GetAncestor(fg, 2);
        return top == IntPtr.Zero ? fg : top;
    }

    static IntPtr GetForegroundRoot() { return GetForegroundRoot(QiNative.GetForegroundWindow()); }

    void AssertRunning() {
        if (paused != null && paused.WaitOne(0)) throw new Exception("Paused");
        if (physicalGuard != null && physicalGuard.Tripped)
            throw new Exception("Physical takeover (" + physicalGuard.Reason + "). Inspect before continuing.");
        if ((childId > 0 || activeMode == "physical") && QiNative.GetAsyncKeyState(27) < 0)
            throw new Exception("Paused or Escape pressed");
    }

    static void AssertAllowedName(string value, string label) {
        if (string.IsNullOrEmpty(value)) return;
        string low = value.ToLowerInvariant();
        for (int i = 0; i < BlockedFragments.Length; i++) {
            if (low.Contains(BlockedFragments[i])) throw new Exception("Protected window");
        }
    }

    WinInfo ReadWindow(long number, IntPtr fgRoot) {
        IntPtr handle = new IntPtr(number);
        int owner = QiNative.Owner(handle);
        int procSession;
        string procName;
        long startTicks;
        if (!QiNative.TryGetProcessMeta(owner, out procSession, out procName, out startTicks))
            throw new Exception("Wrong session");
        if (procName.Equals("QiMini", StringComparison.OrdinalIgnoreCase) ||
            procName.Equals("ChildSwitch", StringComparison.OrdinalIgnoreCase) ||
            procName.Equals("QiWorker", StringComparison.OrdinalIgnoreCase) ||
            procSession != session || owner <= 4)
            throw new Exception("Wrong session");
        string title = QiNative.Title(handle);
        if (string.IsNullOrEmpty(title)) throw new Exception("Missing window");
        AssertAllowedName(procName, procName);
        AssertAllowedName(title, title);
        string app = procName;
        if (app.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) {
            IntPtr core = QiFocus.FindWindowEx(handle, IntPtr.Zero, "Windows.UI.Core.CoreWindow", IntPtr.Zero);
            if (core != IntPtr.Zero) {
                int hSid; string hName; long hTicks;
                if (QiNative.TryGetProcessMeta(QiNative.Owner(core), out hSid, out hName, out hTicks)) {
                    if (hSid != session) throw new Exception("Wrong session");
                    AssertAllowedName(hName, hName);
                    app = hName;
                }
            }
        }
        var info = new WinInfo {
            Window = session + "-" + owner + "-" + startTicks + "-" + number,
            App = procName,
            HostedApp = !app.Equals(procName, StringComparison.OrdinalIgnoreCase) ? app : null,
            Title = title,
            Focused = fgRoot == handle
        };
        if (childId == 0 && !app.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && SafeAppName.IsMatch(app)) {
            if (Directory.Exists(focusDir)) {
                var risk = new List<string>();
                for (int i = 0; i < PreferOps.Length; i++) {
                    if (File.Exists(Path.Combine(focusDir, app + "." + PreferOps[i]))) risk.Add(PreferOps[i]);
                }
                if (risk.Count > 0) info.PreferChildFor = risk.ToArray();
            }
        }
        return info;
    }

    static string Str(IDictionary<string, object> d, string k) {
        object v;
        return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : null;
    }

    static bool Bool(IDictionary<string, object> d, string k) {
        object v;
        return d != null && d.TryGetValue(k, out v) && v != null && Convert.ToBoolean(v);
    }

    static int? IntOpt(IDictionary<string, object> d, string k) {
        object v;
        if (d == null || !d.TryGetValue(k, out v) || v == null) return null;
        return Convert.ToInt32(v);
    }

    static int[] IntArr(IDictionary<string, object> d, string k) {
        object v;
        if (d == null || !d.TryGetValue(k, out v) || v == null) return null;
        var arr = v as object[];
        if (arr != null) {
            var res = new int[arr.Length];
            for (int i = 0; i < arr.Length; i++) res[i] = Convert.ToInt32(arr[i]);
            return res;
        }
        var list = v as IList;
        if (list != null) {
            var res = new int[list.Count];
            for (int i = 0; i < list.Count; i++) res[i] = Convert.ToInt32(list[i]);
            return res;
        }
        return null;
    }

    static string[] StrArr(IDictionary<string, object> d, string k) {
        object v;
        if (d == null || !d.TryGetValue(k, out v) || v == null) return null;
        var list = v as IList;
        if (list == null) return null;
        var res = new string[list.Count];
        for (int i = 0; i < list.Count; i++) res[i] = list[i] != null ? Convert.ToString(list[i]) : null;
        return res;
    }

    static Dictionary<string, object> BoundsMap(Rectangle r) {
        return new Dictionary<string, object> {
            { "x", r.X }, { "y", r.Y }, { "width", r.Width }, { "height", r.Height }
        };
    }

    static Rectangle GetBounds(IntPtr h, AutomationElement root) {
        Rectangle r;
        if (QiNative.GetWindowBounds(h, out r)) return r;
        if (root != null) {
            var br = root.Current.BoundingRectangle;
            if (!br.IsEmpty && br.Width > 0 && br.Height > 0)
                return new Rectangle((int)Math.Round(br.X), (int)Math.Round(br.Y), (int)Math.Round(br.Width), (int)Math.Round(br.Height));
        }
        throw new Exception("Window bounds unavailable");
    }

    static void FormatWinRtOcr(Bitmap bmp, int offsetX, int offsetY, Dictionary<string, object> response) {
        string raw = QiFocus.RunOcr(bmp);
        if (raw == null) return;
        var lines = new SortedDictionary<int, List<string>>();
        var words = new List<Dictionary<string, object>>();
        foreach (string entry in raw.Split('\n')) {
            if (string.IsNullOrEmpty(entry)) continue;
            string[] parts = entry.Split(new char[] { '\t' }, 3);
            if (parts.Length != 3) continue;
            int li = int.Parse(parts[0]);
            string[] ns = parts[1].Split(',');
            int rx = int.Parse(ns[0]), ry = int.Parse(ns[1]), rw = int.Parse(ns[2]), rh = int.Parse(ns[3]);
            string txt = parts[2];
            List<string> lineWords;
            if (!lines.TryGetValue(li, out lineWords)) { lineWords = new List<string>(); lines[li] = lineWords; }
            lineWords.Add(txt);
            words.Add(new Dictionary<string, object> {
                { "text", txt },
                { "rect", new int[] { rx + offsetX, ry + offsetY, rw, rh } }
            });
        }
        var sb = new StringBuilder();
        bool first = true;
        foreach (var kv in lines) {
            if (!first) sb.Append('\n');
            first = false;
            sb.Append(string.Join(" ", kv.Value.ToArray()));
        }
        string joined = sb.ToString().Trim();
        if (joined.Length > 5000) joined = joined.Substring(0, 5000);
        response["ocr"] = joined;
        response["ocrWords"] = words.ToArray();
        response["ocrBackend"] = "winrt";
    }

    object CaptureWindow(IntPtr handle, Rectangle bounds, Dictionary<string, object> req, Dictionary<string, object> response, long ticks) {
        Bitmap bmp = null;
        Rectangle area = Rectangle.Empty;
        int[] crops = IntArr(req, "crops");
        int[] crop = IntArr(req, "crop");
        int[] regions = crops ?? crop;
        bool annotate = Bool(req, "annotate");
        bool ocr = Bool(req, "ocr");
        string backend = Str(req, "backend");
        bool isJpeg = Str(req, "format") == "jpeg";
        int quality = IntOpt(req, "quality") ?? 82;
        string winToken = Str(req, "window");

        if (!annotate && backend != "window") {
            long lastAct;
            bool recentlyActed = lastActionTicks.TryGetValue(winToken, out lastAct) &&
                ((ticks - lastAct) * 1000L / Stopwatch.Frequency) < 60;
            int gpuFlags = (isJpeg ? 2 : 0) | (recentlyActed ? 0 : 4);
            if (regions != null) {
                bmp = QiFocus.TryGpuEx(handle, winToken, bounds, regions, ticks, gpuFlags, 1000000, 4000000, out area);
            } else {
                bmp = QiFocus.TryGpuEx(handle, winToken, bounds, new int[] { 0, 0, bounds.Width, bounds.Height }, ticks, gpuFlags | 8, 8500000, 8500000, out area);
            }
        }
        if (bmp != null) {
            response["captureBackend"] = "gpu";
        } else {
            area = Rectangle.Empty;
            response["captureBackend"] = "window";
            bmp = QiNative.Capture(handle, bounds.Width, bounds.Height);
        }
        try {
            if (ocr && crops == null) {
                if (crop != null) {
                    if (crop.Length != 4 || crop[0] < 0 || crop[1] < 0 || crop[2] <= 0 || crop[3] <= 0 || crop[0] + crop[2] > bounds.Width || crop[1] + crop[3] > bounds.Height)
                        throw new Exception("Invalid crop");
                    if ((string)response["captureBackend"] == "gpu") {
                        FormatWinRtOcr(bmp, crop[0], crop[1], response);
                    } else {
                        using (var cut = bmp.Clone(new Rectangle(crop[0], crop[1], crop[2], crop[3]), bmp.PixelFormat))
                            FormatWinRtOcr(cut, crop[0], crop[1], response);
                    }
                } else {
                    FormatWinRtOcr(bmp, 0, 0, response);
                }
            }
            if (annotate) {
                var tree = response["tree"] as Dictionary<string, object>;
                var controls = tree != null ? tree["controls"] as object[] : null;
                if (controls != null) {
                    using (var g = Graphics.FromImage(bmp)) {
                        int idx = 0;
                        foreach (Dictionary<string, object> c in controls) {
                            idx++;
                            object ro;
                            if (!c.TryGetValue("rect", out ro) || ro == null) continue;
                            var r = (int[])ro;
                            g.DrawRectangle(Pens.OrangeRed, r[0], r[1], r[2], r[3]);
                            g.FillRectangle(Brushes.Black, r[0], r[1], 30, 16);
                            g.DrawString(idx.ToString(), SystemFonts.DefaultFont, Brushes.Yellow, (float)r[0], (float)r[1]);
                        }
                    }
                }
            }
            if (crops != null) {
                if (crops.Length > 32 || crops.Length % 4 != 0) throw new Exception("Expected 1-8 rectangles");
                string[] prev = StrArr(req, "previous");
                bool changed = Bool(req, "changed");
                long total = 0;
                var items = new List<Dictionary<string, object>>();
                for (int i = 0; i < crops.Length; i += 4) {
                    var rect = new Rectangle(crops[i] - area.X, crops[i + 1] - area.Y, crops[i + 2], crops[i + 3]);
                    total += (long)rect.Width * rect.Height;
                    if (rect.X < 0 || rect.Y < 0 || rect.Width < 1 || rect.Height < 1 ||
                        rect.X > bmp.Width - rect.Width || rect.Y > bmp.Height - rect.Height || total > 1000000)
                        throw new Exception("Invalid crops or more than one million pixels");
                    var item = new Dictionary<string, object> {
                        { "width", rect.Width }, { "height", rect.Height }, { "scale", 1 }
                    };
                    if (isJpeg) item["mimeType"] = "image/jpeg";
                    bool unchanged = false;
                    if (changed) {
                        string digest = QiFocus.Fingerprint(bmp, rect);
                        item["digest"] = digest;
                        unchanged = prev != null && (i / 4) < prev.Length && string.Equals(prev[i / 4], digest, StringComparison.Ordinal);
                        item["unchanged"] = unchanged;
                    }
                    if (!unchanged) {
                        using (var cut = bmp.Clone(rect, bmp.PixelFormat)) {
                            string b64 = isJpeg ? QiFocus.EncodeJpeg(cut, quality, MaxScreenshotPngBytes) : QiFocus.Encode(cut, MaxScreenshotPngBytes);
                            if (b64 == null) throw new Exception("Region too large for capture. Request a smaller region.");
                            item["base64"] = b64;
                        }
                    }
                    items.Add(item);
                }
                return items.ToArray();
            }
            if (crop != null) {
                int[] v = (string)response["captureBackend"] == "gpu" ? new int[] { 0, 0, bmp.Width, bmp.Height } : crop;
                if (v.Length != 4 || v[0] < 0 || v[1] < 0 || v[2] <= 0 || v[3] <= 0 || v[0] + v[2] > bmp.Width || v[1] + v[3] > bmp.Height)
                    throw new Exception("Invalid crop");
                if ((string)response["captureBackend"] == "window") {
                    var cut = bmp.Clone(new Rectangle(v[0], v[1], v[2], v[3]), bmp.PixelFormat);
                    bmp.Dispose();
                    bmp = cut;
                }
                if (isJpeg) return QiFocus.EncodeBounded(bmp, true, quality, MaxScreenshotPngBytes);
                if ((long)bmp.Width * bmp.Height * 4 <= MaxScreenshotPngBytes) {
                    string enc = QiFocus.Encode(bmp, MaxScreenshotPngBytes);
                    if (enc != null) return new Dictionary<string, object> { { "width", bmp.Width }, { "height", bmp.Height }, { "scale", 1 }, { "base64", enc } };
                }
            }
            return QiFocus.EncodeBounded(bmp, isJpeg, quality, MaxScreenshotPngBytes);
        } finally {
            bmp.Dispose();
        }
    }

    static System.Drawing.Point GetScreenPoint(int[] xy, Rectangle bounds, IntPtr h, bool isVirtual) {
        if (xy == null || xy.Length != 2 || xy[0] < 0 || xy[1] < 0 || xy[0] >= bounds.Width || xy[1] >= bounds.Height)
            throw new Exception("Point outside target");
        var pt = new System.Drawing.Point(bounds.X + xy[0], bounds.Y + xy[1]);
        if (!isVirtual && !QiNative.Hit(h, pt.X, pt.Y)) throw new Exception("Point is obscured");
        return pt;
    }

    static void ResolveVirtualPoint(int[] xy, Rectangle bounds, IntPtr h, out IntPtr dest, out int cx, out int cy) {
        var pt = GetScreenPoint(xy, bounds, h, true);
        dest = h;
        int owner = QiNative.Owner(h);
        for (int level = 0; level < 32; level++) {
            var client = new System.Drawing.Point(pt.X, pt.Y);
            if (!QiFocus.ScreenToClient(dest, ref client)) throw new Exception("Missing client area");
            IntPtr next = QiFocus.ChildWindowFromPointEx(dest, client, 1);
            if (next == IntPtr.Zero || !QiFocus.IsWindowEnabled(next) || QiNative.Owner(next) != owner)
                throw new Exception("Expected an enabled client area in the same process");
            if (next == dest) {
                if (client.X < 0 || client.Y < 0 || client.X > 32767 || client.Y > 32767)
                    throw new Exception("Invalid client coordinates");
                var el = AutomationElement.FromHandle(dest);
                if (el == null || QiUia.IsSensitive(el) || QiNative.Pattern(h, dest) == "Protected")
                    throw new Exception("Protected target");
                cx = client.X; cy = client.Y;
                return;
            }
            dest = next;
        }
        throw new Exception("Window nesting limit");
    }

    void SendVirtualPointer(Dictionary<string, object> req, Rectangle bounds, IntPtr h, AutomationElement root, IntPtr before) {
        string op = Str(req, "op");
        if ((op != "move" && op != "click" && op != "drag") || QiNative.IsIconic(h) || !QiFocus.IsWindowVisible(h))
            throw new Exception("Expected a visible, restored virtual pointer target");
        if (QiUia.IsSensitive(root) || QiUia.HasPassword(h, root)) throw new Exception("Protected window");
        IntPtr dest; int sx, sy;
        ResolveVirtualPoint(IntArr(req, "at"), bounds, h, out dest, out sx, out sy);
        int ex = sx, ey = sy;
        if (op == "drag") {
            IntPtr dest2;
            ResolveVirtualPoint(IntArr(req, "to"), bounds, h, out dest2, out ex, out ey);
            if (dest2 != dest) throw new Exception("Drag must stay in one control");
        }
        int owner = QiNative.Owner(h);
        Rectangle cur = GetBounds(h, root);
        if (cur != bounds) throw new Exception("Window moved");
        if (ReadWindow(h.ToInt64(), GetForegroundRoot()).Window != Str(req, "window")) throw new Exception("Target changed");
        IntPtr packed = new IntPtr((sy << 16) | (sx & 0xffff));
        bool down = false;
        try {
            int steps = op == "drag" ? 20 : 0;
            for (int i = 0; i <= steps; i++) {
                AssertRunning();
                if (GetForegroundRoot() != before || QiNative.GetAsyncKeyState(1) < 0)
                    throw new Exception("Foreground or mouse button changed. Check the result.");
                if (i > 0) {
                    int x = sx + (ex - sx) * i / steps;
                    int y = sy + (ey - sy) * i / steps;
                    packed = new IntPtr((y << 16) | (x & 0xffff));
                }
                if (QiFocus.GetAncestor(dest, 2) != h || QiNative.Owner(dest) != owner) throw new Exception("Virtual target changed");
                if (!QiFocus.PostMessage(dest, 512, new IntPtr(down ? 1 : 0), packed)) throw new Exception("Virtual move failed");
                if (i == 0 && op != "move") {
                    Thread.Sleep(24);
                    AssertRunning();
                    IntPtr checkDest; int rx, ry;
                    ResolveVirtualPoint(IntArr(req, "at"), bounds, h, out checkDest, out rx, out ry);
                    if (GetForegroundRoot() != before || QiNative.GetAsyncKeyState(1) < 0 || checkDest != dest)
                        throw new Exception("Target or input changed before press");
                    down = QiFocus.PostMessage(dest, 513, new IntPtr(1), packed);
                    if (!down) throw new Exception("Virtual press failed");
                }
                if (down) Thread.Sleep(steps > 0 ? 4 : 28);
            }
        } finally {
            if (down && (QiNative.Owner(dest) != owner || QiFocus.GetAncestor(dest, 2) != h || !QiFocus.PostMessage(dest, 514, IntPtr.Zero, packed)))
                throw new Exception("Virtual release unconfirmed. Stop and inspect.");
        }
    }

    bool SetPhotoshopSelection(Dictionary<string, object> req, WinInfo w, IntPtr h, IntPtr before) {
        string docPath = Str(req, "document");
        int[] rect = IntArr(req, "rect");
        if (w.App != "Photoshop" || rect == null || rect.Length != 4 || string.IsNullOrEmpty(docPath) || !Regex.IsMatch(docPath, @"^[A-Za-z]:\\"))
            throw new Exception("Expected a Photoshop window, absolute document path and rectangle");
        var psProcs = new List<Process>();
        foreach (var p in Process.GetProcessesByName("Photoshop")) {
            try { if (p.SessionId == session) psProcs.Add(p); else p.Dispose(); } catch { p.Dispose(); }
        }
        try {
            if (psProcs.Count != 1 || psProcs[0].MainWindowHandle != h) throw new Exception("Ambiguous Photoshop instance");
        } finally { foreach (var p in psProcs) p.Dispose(); }
        dynamic app = Marshal.GetActiveObject("Photoshop.Application");
        string identity = (string)app.DoJavaScript("app.activeDocument.id + '|' + app.activeDocument.fullName.fsName;");
        string[] parts = identity.Split('|');
        if (parts.Length != 2 || parts[1] != docPath || !w.Title.StartsWith(Path.GetFileName(parts[1]) + " @ "))
            throw new Exception("Photoshop document mismatch");
        int docId = int.Parse(parts[0]);
        int x = rect[0], y = rect[1], width = rect[2], height = rect[3];
        if (x < 0 || y < 0 || width < 1 || height < 1 || x + width > 300000 || y + height > 300000)
            throw new Exception("Invalid selection rectangle");
        int right = x + width, bottom = y + height;
        AssertRunning();
        if (ReadWindow(h.ToInt64(), GetForegroundRoot()).Window != Str(req, "window") || GetForegroundRoot() != before)
            throw new Exception("Foreground or target changed");
        string js = "(function(){" +
            "var d=app.activeDocument;" +
            "if(d.id!==" + docId + " || " + right + ">d.width.as('px') || " + bottom + ">d.height.as('px'))return 'invalid';" +
            "var key=charIDToTypeID, command=new ActionDescriptor(), ref=new ActionReference(), box=new ActionDescriptor();" +
            "ref.putProperty(key('Chnl'),key('fsel'));" +
            "command.putReference(key('null'),ref);" +
            "box.putUnitDouble(key('Top '),key('#Pxl')," + y + ");" +
            "box.putUnitDouble(key('Left'),key('#Pxl')," + x + ");" +
            "box.putUnitDouble(key('Btom'),key('#Pxl')," + bottom + ");" +
            "box.putUnitDouble(key('Rght'),key('#Pxl')," + right + ");" +
            "command.putObject(key('T   '),key('Rctn'),box);" +
            "executeAction(key('setd'),command,DialogModes.NO);" +
            "var b=d.selection.bounds;" +
            "return [b[0].as('px'),b[1].as('px'),b[2].as('px'),b[3].as('px')].join(',');" +
            "})();";
        string result = (string)app.DoJavaScript(js);
        if (result == "invalid") throw new Exception("Document changed or rectangle outside canvas");
        return result == (x + "," + y + "," + right + "," + bottom);
    }

    SelectionItemPattern SelectExplorerItem(AutomationElement element, IntPtr window, IntPtr before) {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        var views = new List<dynamic>();
        foreach (dynamic v in shell.Windows()) {
            try { if ((long)v.HWND == window.ToInt64()) views.Add(v); } catch {}
        }
        if (views.Count != 1) throw new Exception("Explorer view is ambiguous");
        dynamic doc = views[0].Document;
        dynamic folder = doc.Folder;
        string name = element.Current.Name;
        if (!(bool)folder.Self.IsFileSystem || string.IsNullOrEmpty(name) || name.IndexOfAny(new char[] { '\\', '/', ':' }) >= 0 || name == "." || name == "..")
            throw new Exception("Expected a file in a folder");
        var list = TreeWalker.ControlViewWalker.GetParent(element);
        var same = list.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.NameProperty, name));
        if (same.Count != 1) throw new Exception("Explorer item is ambiguous");
        dynamic item = folder.ParseName(name);
        if (item == null || (string)item.Name != name || (string)doc.Folder.Self.Path != (string)folder.Self.Path || element.Current.Name != name)
            throw new Exception("Explorer item changed or unavailable");
        var selection = (SelectionItemPattern)element.GetCurrentPattern(SelectionItemPattern.Pattern);
        AssertRunning();
        if (GetForegroundRoot() != before) throw new Exception("Foreground changed. Stop and check.");
        doc.SelectItem(item, 5);
        return selection;
    }

    static void ConfirmPhysical(WinInfo w, string op) {
        string prompt = "Allow one " + op + " action on " + w.App + " (" + w.Title + ")? This can move the mouse or change focus.";
        var choice = System.Windows.Forms.MessageBox.Show(prompt, "Qi Mini Desktop | Physical control", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (choice != DialogResult.Yes) throw new Exception("Physical control declined");
    }

    static bool InvokePrimary(AutomationElement el) {
        object p;
        if (el.TryGetCurrentPattern(InvokePattern.Pattern, out p)) { ((InvokePattern)p).Invoke(); return true; }
        if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out p)) { ((SelectionItemPattern)p).Select(); return true; }
        if (el.TryGetCurrentPattern(TogglePattern.Pattern, out p)) { ((TogglePattern)p).Toggle(); return true; }
        return false;
    }

    static bool InvokeNamed(AutomationElement el, string action) {
        object p;
        switch ((action ?? "").Trim().ToLowerInvariant()) {
            case "invoke":
                if (el.TryGetCurrentPattern(InvokePattern.Pattern, out p)) { ((InvokePattern)p).Invoke(); return true; }
                return false;
            case "select":
                if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out p)) { ((SelectionItemPattern)p).Select(); return true; }
                return false;
            case "toggle":
                if (el.TryGetCurrentPattern(TogglePattern.Pattern, out p)) { ((TogglePattern)p).Toggle(); return true; }
                return false;
            default: return false;
        }
    }

    static bool SetElementValue(AutomationElement el, string value) {
        try {
            object p;
            if (el.TryGetCurrentPattern(ValuePattern.Pattern, out p)) {
                var vp = (ValuePattern)p;
                if (!vp.Current.IsReadOnly) { vp.SetValue(value); return true; }
            }
        } catch {}
        return false;
    }

    static string ConvertSendKeysText(string text) {
        var sb = new StringBuilder(text.Length + 8);
        foreach (char c in text) {
            if (c == '\r') continue;
            if (c == '\n') { sb.Append("{ENTER}"); continue; }
            if ("+^%~(){}[]".IndexOf(c) >= 0) sb.Append('{').Append(c).Append('}');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    static string ConvertSendKeysKey(string key) {
        switch ((key ?? "").ToLowerInvariant()) {
            case "return": case "enter": return "{ENTER}";
            case "tab": return "{TAB}";
            case "escape": case "esc": return "{ESC}";
            case "backspace": return "{BACKSPACE}";
            case "delete": return "{DELETE}";
            case "space": return " ";
            case "left": return "{LEFT}";
            case "up": return "{UP}";
            case "right": return "{RIGHT}";
            case "down": return "{DOWN}";
            case "home": return "{HOME}";
            case "end": return "{END}";
            case "pageup": case "page_up": return "{PGUP}";
            case "pagedown": case "page_down": return "{PGDN}";
            case "insert": return "{INSERT}";
            default:
                if (key != null && key.Length == 1) return ConvertSendKeysText(key);
                throw new Exception("Unsupported key: " + key);
        }
    }

    static string ConvertSendKeysMod(string mod) {
        switch ((mod ?? "").ToLowerInvariant()) {
            case "ctrl": case "control": case "cmdorctrl": case "commandorcontrol": return "^";
            case "shift": return "+";
            case "alt": case "option": return "%";
            default: throw new Exception("Unsupported modifier: " + mod);
        }
    }

    static byte[] ParseModifierVks(string modifiers) {
        if (string.IsNullOrWhiteSpace(modifiers)) return new byte[0];
        var parts = modifiers.Split('+');
        var vks = new byte[parts.Length];
        for (int i = 0; i < parts.Length; i++) {
            string m = parts[i].Trim().ToLowerInvariant();
            if (m == "ctrl" || m == "control" || m == "cmdorctrl" || m == "commandorcontrol") vks[i] = 0x11;
            else if (m == "shift") vks[i] = 0x10;
            else if (m == "alt" || m == "option") vks[i] = 0x12;
            else if (m == "meta" || m == "super" || m == "win" || m == "cmd" || m == "command") vks[i] = 0x5B;
            else throw new Exception("Unsupported modifier: " + parts[i]);
        }
        return vks;
    }

    static void SendMouseClick(IntPtr h, int sx, int sy, string button, int count, string modifiers) {
        QiFocus.SetForegroundWindow(h);
        QiFocus.SetCursorPos(sx, sy);
        string btn = string.IsNullOrWhiteSpace(button) ? "left" : button.ToLowerInvariant();
        uint down, up;
        if (btn == "left") { down = 0x0002; up = 0x0004; }
        else if (btn == "right") { down = 0x0008; up = 0x0010; }
        else if (btn == "middle") { down = 0x0020; up = 0x0040; }
        else throw new Exception("Unsupported mouse button: " + button);
        var mods = ParseModifierVks(modifiers);
        int clicks = count > 0 ? count : 1;
        for (int i = 0; i < clicks; i++) {
            if (mods.Length == 0) {
                QiFocus.mouse_event(down, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(35);
                QiFocus.mouse_event(up, 0, 0, 0, UIntPtr.Zero);
            } else {
                QiFocus.SendModifiedClick(mods, down, up);
                if (i + 1 < clicks) Thread.Sleep(35);
            }
        }
    }

    static void SendText(IntPtr h, string text) {
        if (string.IsNullOrEmpty(text)) throw new Exception("text is required");
        QiFocus.SetForegroundWindow(h);
        bool nonAscii = false;
        for (int i = 0; i < text.Length; i++) if (text[i] > 0x7F) { nonAscii = true; break; }
        if (nonAscii) {
            for (int i = 0; i < text.Length; i++) {
                QiFocus.PostMessage(h, 0x0102, new IntPtr(text[i]), IntPtr.Zero);
                Thread.Sleep(8);
            }
            return;
        }
        SendKeys.SendWait(ConvertSendKeysText(text));
    }

    static void SendHotkey(IntPtr h, string spec) {
        if (string.IsNullOrWhiteSpace(spec)) throw new Exception("key is required");
        var rawParts = spec.Split('+');
        var parts = new List<string>();
        foreach (var p in rawParts) { var t = p.Trim(); if (t.Length > 0) parts.Add(t); }
        if (parts.Count == 0) throw new Exception("Unsupported key: " + spec);
        string prefix = "";
        for (int i = 0; i < parts.Count - 1; i++) prefix += ConvertSendKeysMod(parts[i]);
        QiFocus.SetForegroundWindow(h);
        SendKeys.SendWait(prefix + ConvertSendKeysKey(parts[parts.Count - 1]));
    }

    static void RunSta(Action action) {
        Exception err = null;
        var t = new Thread(() => { try { action(); } catch (Exception ex) { err = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (err != null) throw err;
    }

    static void SendPaste(IntPtr h, string text) {
        if (string.IsNullOrEmpty(text)) throw new Exception("text is required");
        RunSta(() => {
            IDataObject prev = null;
            try { prev = System.Windows.Forms.Clipboard.GetDataObject(); } catch {}
            try {
                System.Windows.Forms.Clipboard.SetText(text);
                SendHotkey(h, "Ctrl+v");
                Thread.Sleep(20);
            } finally {
                try {
                    if (prev != null) System.Windows.Forms.Clipboard.SetDataObject(prev, true);
                    else System.Windows.Forms.Clipboard.Clear();
                } catch {}
            }
        });
    }

    static bool WaitFocused(IntPtr h, int timeoutMs) {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs) {
            if (GetForegroundRoot() == h) return true;
            Thread.Sleep(15);
        }
        return GetForegroundRoot() == h;
    }

    Dictionary<string, object> InvokeQi(Dictionary<string, object> req) {
        long ticks = Stopwatch.GetTimestamp();
        string mode = Str(req, "mode") ?? "background";
        activeMode = mode;
        if ((mode != "child" && mode != "background" && mode != "virtual" && mode != "physical") ||
            ((mode == "child") != (childId > 0)))
            throw new Exception("Session mode mismatch");

        string op = Str(req, "op");
        if (op == "status") {
            return new Dictionary<string, object> {
                { "session", session },
                { "mode", mode },
                { "paused", paused != null && paused.WaitOne(0) },
                { "childBatch", childId > 0 },
                { "multiCrop", true },
                { "jpeg", true },
                { "winrtOcr", true },
                { "overlay", true },
                { "tile", true },
                { "physicalTakeover", true },
                { "workerEngine", "native" },
                { "version", "0.10.1" }
            };
        }
        AssertRunning();
        if (op == "regions") op = "capture";

        if (op == "windows") {
            string find = Str(req, "find");
            bool hasFind = !string.IsNullOrEmpty(find);
            IntPtr fg = GetForegroundRoot();
            var list = new List<Dictionary<string, object>>();
            foreach (long n in QiNative.Windows()) {
                try {
                    var w = ReadWindow(n, fg);
                    if (!hasFind || (w.App + " " + w.Title).IndexOf(find, StringComparison.OrdinalIgnoreCase) >= 0)
                        list.Add(w.ToMap());
                } catch {}
            }
            return new Dictionary<string, object> { { "session", session }, { "windows", list.ToArray() } };
        }

        if (op == "launch") {
            if (childId == 0) throw new Exception("Launch is child-only");
            string exe = Str(req, "exe") ?? "";
            if (!ExePathRe.IsMatch(exe) || !File.Exists(exe)) throw new Exception("Expected absolute local executable");
            if (BlockedExes.Contains(Path.GetFileNameWithoutExtension(exe))) throw new Exception("Choose a desktop application");
            var p = Process.Start(new ProcessStartInfo(exe) { WindowStyle = ProcessWindowStyle.Normal });
            return new Dictionary<string, object> {
                { "started", p.Id }, { "session", session }, { "verify", "Check windows in this child before interacting" }
            };
        }

        if (op == "overlay") {
            if (mode != "background" && mode != "child") throw new Exception("Use background or child mode for overlay");
            if (Bool(req, "clear")) {
                QiOverlay.Clear();
                return new Dictionary<string, object> { { "cleared", true }, { "mode", mode }, { "session", session } };
            }
            int ox = 0, oy = 0;
            AutomationElement ovRoot = null;
            Rectangle ovBounds = Rectangle.Empty;
            string ovWin = Str(req, "window");
            if (!string.IsNullOrEmpty(ovWin)) {
                var m = WindowTokenRe.Match(ovWin);
                if (!m.Success) throw new Exception("Use the window token from windows");
                IntPtr oh = new IntPtr(long.Parse(m.Groups[1].Value));
                var ow = ReadWindow(oh.ToInt64(), GetForegroundRoot());
                if (ow.Window != ovWin) throw new Exception("Stale window");
                if (QiNative.IsIconic(oh)) throw new Exception("Restore the target first");
                ovRoot = AutomationElement.FromHandle(oh);
                if (QiUia.HasPassword(oh, ovRoot)) throw new Exception("Protected window");
                ovBounds = GetBounds(oh, ovRoot);
                ox = ovBounds.X; oy = ovBounds.Y;
            }
            var list = new List<QiOverlayItem>();
            object rawItems;
            if (req.TryGetValue("items", out rawItems) && rawItems is IList) {
                foreach (var obj in (IList)rawItems) {
                    var spec = obj as Dictionary<string, object>;
                    if (spec == null) throw new Exception("Invalid overlay item");
                    int rx, ry, rw, rh;
                    int[] r = IntArr(spec, "rect");
                    string sid = Str(spec, "id");
                    string sfind = Str(spec, "find");
                    if (r != null && r.Length == 4) {
                        rx = r[0] + ox; ry = r[1] + oy; rw = r[2]; rh = r[3];
                    } else if (ovRoot != null && (!string.IsNullOrEmpty(sid) || !string.IsNullOrEmpty(sfind))) {
                        AutomationElement ovEl = null;
                        if (!string.IsNullOrEmpty(sid)) {
                            ovEl = QiUia.FindByRuntimeId(ovRoot, ParseRuntimeId(sid));
                        } else {
                            var found = ovRoot.FindAll(TreeScope.Descendants, new OrCondition(
                                new PropertyCondition(AutomationElement.NameProperty, sfind, PropertyConditionFlags.IgnoreCase),
                                new PropertyCondition(AutomationElement.AutomationIdProperty, sfind, PropertyConditionFlags.IgnoreCase)));
                            if (found.Count >= 1) ovEl = found[0];
                            if (ovEl == null) {
                                var all = ovRoot.FindAll(TreeScope.Descendants, Automation.ControlViewCondition);
                                for (int k = 0; k < all.Count && k < 1500; k++) {
                                    try {
                                        var cand = all[k];
                                        string cn = cand.Current.Name ?? "";
                                        string ca = cand.Current.AutomationId ?? "";
                                        if (cn.IndexOf(sfind, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            ca.IndexOf(sfind, StringComparison.OrdinalIgnoreCase) >= 0) {
                                            ovEl = cand; break;
                                        }
                                    } catch {}
                                }
                            }
                        }
                        if (ovEl == null || QiUia.IsSensitive(ovEl)) throw new Exception("Overlay target control not found or protected");
                        int[] ef = QiUia.ElementRect(ovEl, ovBounds);
                        if (ef == null) throw new Exception("Overlay target has no bounds");
                        rx = ef[0] + ox; ry = ef[1] + oy; rw = ef[2]; rh = ef[3];
                    } else throw new Exception("Overlay item requires rect or window with id/find");
                    if (rw < 1 || rh < 1) throw new Exception("Invalid overlay rectangle");
                    string lbl = Str(spec, "label") ?? "";
                    if (lbl.Length > 120) lbl = lbl.Substring(0, 120);
                    list.Add(new QiOverlayItem {
                        X = rx, Y = ry, Width = rw, Height = rh,
                        Label = lbl,
                        ColorName = Str(spec, "color") ?? "orange",
                        Style = Str(spec, "style") ?? "box"
                    });
                }
            }
            string note = Str(req, "note") ?? "";
            if (note.Length > 180) note = note.Substring(0, 180);
            if (list.Count == 0 && note.Length == 0) throw new Exception("Overlay requires items, note, or clear");
            int ttl = IntOpt(req, "ttlMs") ?? 5000;
            bool ok = QiOverlay.Show(list.ToArray(), note, ttl);
            return new Dictionary<string, object> {
                { "shown", ok }, { "count", list.Count }, { "ttlMs", ttl }, { "mode", mode }, { "session", session }
            };
        }

        if (op == "tile") {
            if (mode != "child" && mode != "background") throw new Exception("Use child or background mode for tile");
            string[] tokens = StrArr(req, "windows");
            if (tokens == null || tokens.Length < 2 || tokens.Length > 4) throw new Exception("Tile requires 2-4 windows");
            string layout = Str(req, "layout") ?? (tokens.Length >= 3 ? "grid" : "horizontal");
            var handles = new List<IntPtr>();
            IntPtr fg = GetForegroundRoot();
            foreach (string tok in tokens) {
                var tm = WindowTokenRe.Match(tok ?? "");
                if (!tm.Success) throw new Exception("Use window tokens from windows");
                IntPtr th = new IntPtr(long.Parse(tm.Groups[1].Value));
                var tw = ReadWindow(th.ToInt64(), fg);
                if (tw.Window != tok) throw new Exception("Stale window");
                handles.Add(th);
            }
            var work = Screen.PrimaryScreen.WorkingArea;
            var placed = new List<Dictionary<string, object>>();
            int n = handles.Count;
            for (int i = 0; i < n; i++) {
                IntPtr th = handles[i];
                if (QiNative.IsIconic(th)) ShowWindow(th, 9); // SW_RESTORE
                int x, y, width, height;
                if (layout == "vertical") {
                    width = work.Width;
                    height = work.Height / n;
                    x = work.Left;
                    y = work.Top + i * height;
                } else if (layout == "grid") {
                    int cols = 2;
                    int rows = (n + 1) / 2;
                    int col = i % cols, row = i / cols;
                    width = work.Width / cols;
                    height = work.Height / rows;
                    x = work.Left + col * width;
                    y = work.Top + row * height;
                } else {
                    width = work.Width / n;
                    height = work.Height;
                    x = work.Left + i * width;
                    y = work.Top;
                }
                if (!QiNative.SetWindowPos(th, IntPtr.Zero, x, y, width, height, 0x0014)) // SWP_NOZORDER | SWP_NOACTIVATE
                    throw new Exception("Tile resize failed");
                lastActionTicks[tokens[i]] = Stopwatch.GetTimestamp();
                placed.Add(new Dictionary<string, object> {
                    { "window", tokens[i] }, { "rect", new int[] { x, y, width, height } }
                });
            }
            return new Dictionary<string, object> {
                { "tiled", true }, { "layout", layout }, { "windows", placed.ToArray() }, { "mode", mode }, { "session", session }
            };
        }

        string windowTok = Str(req, "window") ?? "";
        var wm = WindowTokenRe.Match(windowTok);
        if (!wm.Success) throw new Exception("Use the window token from windows");
        IntPtr h = new IntPtr(long.Parse(wm.Groups[1].Value));
        WinInfo win = ReadWindow(h.ToInt64(), GetForegroundRoot());
        if (win.Window != windowTok) throw new Exception("Stale window");

        bool annotateReq = Bool(req, "annotate");
        bool reuse = captureToken == win.Window && captureRoot != null;
        AutomationElement root = reuse ? captureRoot : AutomationElement.FromHandle(h);
        if (!reuse) { captureToken = win.Window; captureRoot = root; }
        Rectangle bounds = Rectangle.Empty;
        if (mode != "background" || op == "inspect" || op == "capture") bounds = GetBounds(h, root);

        if (op == "inspect" || op == "capture") {
            var response = new Dictionary<string, object> {
                { "window", win.Window },
                { "title", win.Title },
                { "bounds", BoundsMap(bounds) },
                { "focused", win.Focused }
            };
            if (win.PreferChildFor != null && win.PreferChildFor.Length > 0) response["preferChildFor"] = win.PreferChildFor;
            if (op == "inspect" || annotateReq) {
                int lim = IntOpt(req, "limit") ?? 80;
                int dep = IntOpt(req, "depth") ?? 10;
                response["tree"] = QiUia.ReadControls(h, root, win.Window, bounds, lim, dep, Bool(req, "interactive"), Str(req, "find"), Bool(req, "values"), childId > 0, handleCache);
            }
            if (op == "capture") {
                if (QiNative.IsIconic(h)) throw new Exception("Restore the target first");
                try {
                    if (QiUia.HasPassword(h, root)) throw new Exception("Password field present");
                } catch {
                    captureToken = null; captureRoot = null;
                    QiFocus.StopGpu();
                    throw;
                }
                object captured = CaptureWindow(h, bounds, req, response, ticks);
                if (req.ContainsKey("crops") && req["crops"] != null) response["images"] = captured;
                else response["image"] = captured;
            }
            return response;
        }

        if (op != "click" && op != "invoke" && op != "select" && op != "toggle" && op != "set" && op != "scroll" &&
            op != "focus" && op != "move" && op != "drag" && op != "type" && op != "key" && op != "hotkey" &&
            op != "resize" && op != "paste" && op != "photoshopSelect")
            throw new Exception("Unsupported command");

        string reqId = Str(req, "id");
        string reqFind = Str(req, "find");
        string reqText = Str(req, "text");
        string reqExpect = Str(req, "expect");
        int[] reqWatch = IntArr(req, "watch");

        bool byName = mode == "background" && (op == "set" || op == "click") && string.IsNullOrEmpty(reqId) && !string.IsNullOrEmpty(reqFind);
        bool semantic = byName || op == "invoke" || op == "select" || op == "toggle" || op == "set" ||
            ((op == "click" || op == "scroll") && !string.IsNullOrEmpty(reqId));
        if (mode == "virtual" && (semantic || (op != "move" && op != "click" && op != "drag")))
            throw new Exception("Unsupported virtual action");
        if (op == "photoshopSelect" && mode != "background")
            throw new Exception("Photoshop selection requires background mode");
        if (!semantic && mode == "background" && op != "photoshopSelect")
            throw new Exception("Unsupported in background mode. No physical fallback.");
        if (op == "paste" && childId == 0) throw new Exception("Clipboard paste is child-only");
        if (mode == "physical") ConfirmPhysical(win, op);

        AssertRunning();
        if (ReadWindow(h.ToInt64(), GetForegroundRoot()).Window != windowTok) throw new Exception("Target changed");

        bool sync = false;
        SelectionItemPattern selection = null;
        IntPtr before = GetForegroundRoot();
        if ((mode == "background" || mode == "virtual") && before != h && win.PreferChildFor != null && Array.IndexOf(win.PreferChildFor, op) >= 0) {
            return new Dictionary<string, object> {
                { "error", "Action withheld to preserve focus. Use a separately authorized child window." },
                { "sent", false },
                { "recommendedMode", "child" }
            };
        }
        int previousOwner = QiNative.Owner(before);
        long inputTime = QiFocus.LastInput();
        bool visual = false;
        bool appVerified = false;
        bool childCheck = childId > 0 && (!string.IsNullOrEmpty(reqExpect) || reqWatch != null || op == "set");
        string timingKey = win.App + "." + op;
        int delay = 16;
        byte[] priorPixels = null;
        if (childId > 0) {
            int saved;
            if (timings.TryGetValue(timingKey, out saved)) delay = saved;
            if (reqWatch != null) {
                if (QiNative.IsIconic(h) || QiUia.HasPassword(h, root))
                    throw new Exception("Cannot watch a minimized or protected window");
                priorPixels = QiFocus.RegionFast(h, windowTok, bounds, reqWatch, ticks);
            }
        }

        AutomationElement el = null;
        string nativePattern = "";

        if (mode == "virtual") {
            SendVirtualPointer(req, bounds, h, root, before);
        } else if (op == "photoshopSelect") {
            appVerified = SetPhotoshopSelection(req, win, h, before);
        } else if (semantic) {
            if (byName) {
                var found = root.FindAll(TreeScope.Descendants, new OrCondition(
                    new PropertyCondition(AutomationElement.NameProperty, reqFind),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, reqFind)));
                if (found.Count != 1) throw new Exception("Expected exactly one matching control");
                el = found[0];
                if (el.Current.Name != reqFind && el.Current.AutomationId != reqFind) throw new Exception("Control changed");
            } else {
                if (string.IsNullOrEmpty(reqId) || !RuntimeIdRe.IsMatch(reqId)) throw new Exception("Missing control ID");
                string cacheKey = windowTok + ":" + reqId;
                IntPtr cachedHwnd;
                if (mode == "background" && handleCache.TryGetValue(cacheKey, out cachedHwnd)) {
                    try {
                        if (!string.IsNullOrEmpty(QiNative.Pattern(h, cachedHwnd))) {
                            var live = AutomationElement.FromHandle(cachedHwnd);
                            if (string.Join("_", live.GetRuntimeId()) == reqId) el = live;
                        }
                    } catch {}
                    if (el == null) handleCache.Remove(cacheKey);
                }
                if (el == null) el = QiUia.FindByRuntimeId(root, ParseRuntimeId(reqId));
            }
            if (el == null || !el.Current.IsEnabled || QiUia.IsSensitive(el))
                throw new Exception("Control missing, disabled or protected");
            AssertRunning();
            if (mode == "background" && before != GetForegroundRoot())
                throw new Exception("Foreground changed. Stop and check.");
            IntPtr ctrlHandle = new IntPtr(el.Current.NativeWindowHandle);
            nativePattern = QiNative.Pattern(h, ctrlHandle);
            if (nativePattern == "Protected") throw new Exception("Protected field");
            if (mode == "background" && win.App.Equals("explorer", StringComparison.OrdinalIgnoreCase) && op == "select" &&
                el.Current.ClassName == "UIItem" && TreeWalker.ControlViewWalker.GetParent(el).Current.ClassName == "UIItemsView") {
                selection = SelectExplorerItem(el, h, before);
                sync = true;
            } else if ((nativePattern == "Value" && op == "set") ||
                       ((nativePattern == "Invoke" || nativePattern == "Toggle") && (op == "click" || op.Equals(nativePattern, StringComparison.OrdinalIgnoreCase)))) {
                sync = mode == "background";
                QiNative.ControlAction(h, ctrlHandle, nativePattern, reqText);
            } else {
                if (op == "set") {
                    if (reqText == null || !SetElementValue(el, reqText)) throw new Exception("Cannot set value");
                } else if (op == "click") {
                    if (!InvokePrimary(el)) throw new Exception("No supported UI Automation action");
                } else if (op == "scroll") {
                    var sp = (ScrollPattern)el.GetCurrentPattern(ScrollPattern.Pattern);
                    string dir = Str(req, "direction");
                    if (dir != "up" && dir != "down") throw new Exception("Specify up or down");
                    sp.Scroll(ScrollAmount.NoAmount, dir == "up" ? ScrollAmount.LargeDecrement : ScrollAmount.LargeIncrement);
                } else {
                    if (!InvokeNamed(el, op)) throw new Exception("Unsupported pattern");
                }
            }
        } else {
            if (op == "resize") {
                int[] v = IntArr(req, "rect");
                if (v == null || v.Length != 4 || v[2] < 80 || v[3] < 60) throw new Exception("Expected x y width height");
                if (!QiNative.SetWindowPos(h, IntPtr.Zero, v[0], v[1], v[2], v[3], 20)) throw new Exception("Resize failed");
            } else {
                if (QiNative.IsIconic(h)) throw new Exception("Target minimized");
                if ((op == "focus" || op == "click") && QiNative.GetForegroundWindow() != h) QiFocus.SetForegroundWindow(h);
                if (op != "click" && op != "focus" && GetForegroundRoot() != h) throw new Exception("Focus target first");
                if (op == "key" || op == "type" || op == "hotkey" || op == "paste") {
                    var focused = AutomationElement.FocusedElement;
                    if (focused == null || focused.Current.ProcessId != QiNative.Owner(h) || QiUia.IsSensitive(focused))
                        throw new Exception("No safe text target");
                }
                System.Drawing.Point point = System.Drawing.Point.Empty;
                if (op == "click" || op == "move" || op == "scroll" || op == "drag")
                    point = GetScreenPoint(IntArr(req, "at"), bounds, h, false);

                physicalGuard = mode == "physical" ? new QiPhysicalGuard() : null;
                try {
                    AssertRunning();
                    if (op == "click") {
                        int count = IntOpt(req, "count") == 2 ? 2 : 1;
                        if (childId > 0 && !string.IsNullOrEmpty(reqExpect)) {
                            el = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
                            if (el == null || el.Current.ProcessId != QiNative.Owner(h) || QiUia.IsSensitive(el))
                                throw new Exception("No safe click target");
                        }
                        string btn = Str(req, "button");
                        string mods = Str(req, "modifiers");
                        if (childId > 0 && count == 1 && string.IsNullOrEmpty(mods) && (string.IsNullOrEmpty(btn) || btn == "left")) {
                            QiFocus.Pointer(h, new int[] { point.X, point.Y }, paused);
                        } else {
                            SendMouseClick(h, point.X, point.Y, btn, count, mods);
                        }
                    } else if (op == "focus") {
                        if (!WaitFocused(h, 400)) throw new Exception("Focus denied");
                    } else if (op == "move") {
                        QiFocus.SetCursorPos(point.X, point.Y);
                    } else if (op == "scroll") {
                        string dir = Str(req, "direction");
                        if (dir != "up" && dir != "down") throw new Exception("Specify up or down");
                        QiFocus.SetCursorPos(point.X, point.Y);
                        QiFocus.mouse_event(0x0800, 0, 0, unchecked((uint)(dir == "up" ? 120 : -120)), UIntPtr.Zero);
                    } else if (op == "drag") {
                        var end = GetScreenPoint(IntArr(req, "to"), bounds, h, false);
                        if (childId > 0) {
                            var path = new List<int> { point.X, point.Y };
                            int[] pts = IntArr(req, "points");
                            if (pts != null) {
                                for (int j = 0; j < pts.Length; j += 2) {
                                    var via = GetScreenPoint(new int[] { pts[j], pts[j + 1] }, bounds, h, false);
                                    path.Add(via.X); path.Add(via.Y);
                                }
                            }
                            path.Add(end.X); path.Add(end.Y);
                            QiFocus.Pointer(h, path.ToArray(), paused);
                        } else {
                            QiFocus.PhysicalDrag(h, point.X, point.Y, end.X, end.Y, () => physicalGuard != null && physicalGuard.Tripped);
                        }
                    } else if (op == "type") {
                        SendText(h, reqText);
                    } else if (op == "paste") {
                        SendPaste(h, reqText);
                    } else if (op == "key") {
                        string key = Str(req, "key");
                        if (string.IsNullOrEmpty(key)) throw new Exception("key is required");
                        QiFocus.SetForegroundWindow(h);
                        SendKeys.SendWait(ConvertSendKeysKey(key));
                    } else if (op == "hotkey") {
                        SendHotkey(h, Str(req, "key"));
                    }
                    AssertRunning();
                } finally {
                    if (physicalGuard != null) { physicalGuard.Dispose(); physicalGuard = null; }
                }
            }
        }

        lastActionTicks[windowTok] = Stopwatch.GetTimestamp();

        bool verified = appVerified;
        string observed = null;
        bool changed = false;
        var wait = Stopwatch.StartNew();
        bool ready = true;
        int polls = 0;
        if (childId > 0) {
            ready = QiFocus.Ready(h, delay);
        } else if (!sync && !(mode == "background" && (op == "set" || !string.IsNullOrEmpty(reqExpect)))) {
            Thread.Sleep(100);
        }

        while (true) {
            changed = changed || before != GetForegroundRoot();
            if (childId > 0 && reqWatch != null) {
                if (changed) break;
                visual = QiFocus.Different(priorPixels, QiFocus.RegionFast(h, windowTok, bounds, reqWatch, Stopwatch.GetTimestamp()));
                if (visual) break;
            } else if (selection != null) {
                verified = selection.Current.IsSelected;
            } else if (op == "set") {
                verified = (nativePattern == "Value" && el.Current.ControlType.ProgrammaticName == "ControlType.Pane")
                    ? (el.Current.Name == reqText)
                    : (QiUia.GetValueText(el) == reqText);
            } else if ((mode == "background" || (childId > 0 && !string.IsNullOrEmpty(reqExpect))) && op == "click" && el != null) {
                try {
                    if (nativePattern == "Value" || QiUia.IsSensitive(el)) break;
                    observed = el.Current.Name ?? "";
                    if (string.IsNullOrEmpty(reqExpect)) break;
                    verified = observed == reqExpect;
                } catch { observed = null; break; }
            } else break;

            if (verified || changed) break;
            if (childCheck) {
                if (wait.ElapsedMilliseconds >= 800) break;
                polls++;
                AssertRunning();
            } else if (mode != "background" || wait.ElapsedMilliseconds >= 100) break;
            Thread.Sleep(10);
        }
        changed = changed || before != GetForegroundRoot();

        var result = new Dictionary<string, object> {
            { "sent", op }, { "mode", mode }, { "focusChanged", changed }, { "verified", verified }
        };
        if (observed != null) result["observedName"] = observed.Length > 180 ? observed.Substring(0, 180) : observed;
        if (childId > 0) {
            if (reqWatch != null) {
                result["regionChanged"] = visual;
                if (!visual) result["warning"] = "No visible change confirmed. Stop and inspect.";
            }
            if (childCheck) {
                double sample = (!verified && !visual) ? 100.0 : (polls == 0 ? 8.0 : delay + 10.0 * polls);
                timings[timingKey] = (int)Math.Min(100.0, Math.Max(8.0, 0.65 * delay + 0.35 * sample));
            }
            if (!ready && !verified && !visual) result["warning"] = "Window response uncertain. Stop and inspect.";
            if (changed && op != "focus") result["warning"] = "Child foreground changed. Check windows before continuing.";
            if (result.ContainsKey("warning") || (!string.IsNullOrEmpty(reqExpect) && !verified) || (op == "set" && !verified)) {
                var rec = new Dictionary<string, object> { { "next", "windows" }, { "retry", false } };
                IntPtr act = GetForegroundRoot();
                if (act != IntPtr.Zero && QiNative.Owner(act) == QiNative.Owner(h)) {
                    try {
                        var live = ReadWindow(act.ToInt64(), act);
                        rec = new Dictionary<string, object> {
                            { "next", "inspect" }, { "window", live.Window }, { "title", live.Title }, { "retry", false }
                        };
                    } catch {}
                }
                result["recovery"] = rec;
            }
        }
        if ((mode == "background" || mode == "child") && op == "set" && !verified)
            result["warning"] = "Value not confirmed. Stop and check.";
        if (!string.IsNullOrEmpty(reqExpect) && !verified)
            result["warning"] = "Expected name not observed. Check the control before continuing.";
        if (selection != null) {
            result["method"] = "Explorer.SelectItem";
            if (!verified) result["warning"] = "Selection not confirmed. Stop and check.";
        }
        if (mode == "virtual") {
            result["method"] = "PostMessage";
            result["check"] = "Capture and verify before continuing. A queued message does not confirm an effect.";
        }
        if (op == "photoshopSelect") {
            result["method"] = "Photoshop.selection";
            if (!verified) result["warning"] = "Selection bounds differ. Stop and check.";
        }
        if ((mode == "background" || mode == "virtual") && changed) {
            result["warning"] = "Foreground changed. Stop and check.";
            if (before != IntPtr.Zero && before != h && GetForegroundRoot() == h) {
                string app = !string.IsNullOrEmpty(win.HostedApp) ? win.HostedApp : win.App;
                result["recommendedMode"] = "child";
                result["focusRestored"] = false;
                if (inputTime >= 0 && previousOwner > 4 && QiNative.Owner(before) == previousOwner &&
                    QiFocus.IsWindowVisible(before) && !QiNative.IsIconic(before) &&
                    GetForegroundRoot() == h && QiFocus.LastInput() == inputTime) {
                    QiFocus.SetForegroundWindow(before);
                    result["focusRestored"] = GetForegroundRoot() == before;
                }
                if (!app.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && SafeAppName.IsMatch(app)) {
                    try {
                        Directory.CreateDirectory(focusDir);
                        string[] actions = (op == "click" || op == "invoke") ? new string[] { "click", "invoke" } : new string[] { op };
                        foreach (string a in actions) File.Open(Path.Combine(focusDir, app + "." + a), FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read).Dispose();
                        result["remembered"] = true;
                    } catch { result["remembered"] = false; }
                }
            }
        }
        return result;
    }

    static int[] ParseRuntimeId(string rid) {
        string[] parts = rid.Split('_');
        var res = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++) res[i] = int.Parse(parts[i]);
        return res;
    }

    static bool IsReadOnly(Dictionary<string, object> req) {
        if (req.ContainsKey("steps")) return false;
        string op = Str(req, "op");
        return op == "status" || op == "windows" || op == "overlay";
    }

    string AnswerQi(string line) {
        bool held = false;
        try {
            var request = json.Deserialize<Dictionary<string, object>>(line);
            if (request == null) throw new Exception("Invalid request");
            bool needsMutex = !IsReadOnly(request);
            if (needsMutex) {
                int waitMs = childId > 0 ? 10000 : 2000;
                try { held = mutex.WaitOne(waitMs); }
                catch (AbandonedMutexException) { held = true; }
                if (!held) throw new Exception("Desktop busy");
            }
            object output;
            object rawSteps;
            if (request.TryGetValue("steps", out rawSteps) && rawSteps is IList) {
                var steps = (IList)rawSteps;
                if (steps.Count > 8) throw new Exception("Expected 1-8 steps");
                if (childId > 0) {
                    string firstWin = Str(steps[0] as Dictionary<string, object>, "window");
                    foreach (var obj in steps) {
                        var s = obj as Dictionary<string, object>;
                        if (Str(s, "mode") != "child" || Str(s, "op") == "launch" || Str(s, "window") != firstWin)
                            throw new Exception("Expected one child window");
                    }
                }
                var rows = new List<Dictionary<string, object>>();
                IntPtr fg = GetForegroundRoot();
                var digests = new Dictionary<string, string[]>();
                foreach (var obj in steps) {
                    var step = obj as Dictionary<string, object>;
                    string smode = Str(step, "mode");
                    if (childId == 0 && !string.IsNullOrEmpty(smode) && smode != "background")
                        throw new Exception("Background batch only");
                    if (GetForegroundRoot() != fg) {
                        rows.Add(new Dictionary<string, object> { { "error", "Foreground changed. Stop and check." } });
                        break;
                    }
                    string dkey = null;
                    if (step.ContainsKey("crops") && Bool(step, "changed")) {
                        dkey = Str(step, "window") + ":" + (Str(step, "backend") == "window") + ":" + (Str(step, "format") ?? "png") + ":" + string.Join(",", IntArr(step, "crops") ?? new int[0]);
                        string[] prevDig;
                        if (digests.TryGetValue(dkey, out prevDig)) step["previous"] = prevDig;
                    }
                    Dictionary<string, object> row;
                    try { row = InvokeQi(step); }
                    catch (Exception ex) { row = new Dictionary<string, object> { { "error", ex.Message } }; }
                    if (dkey != null && row.ContainsKey("images") && row["images"] is object[]) {
                        var imgs = (object[])row["images"];
                        var digs = new string[imgs.Length];
                        for (int i = 0; i < imgs.Length; i++) digs[i] = Str(imgs[i] as Dictionary<string, object>, "digest");
                        digests[dkey] = digs;
                    }
                    rows.Add(row);
                    if (row.ContainsKey("error") || row.ContainsKey("warning") || (childId > 0 && Bool(row, "focusChanged")))
                        break;
                }
                output = new Dictionary<string, object> { { "rows", rows.ToArray() } };
            } else {
                output = InvokeQi(request);
            }
            return json.Serialize(output);
        } catch (Exception ex) {
            return json.Serialize(new Dictionary<string, object> { { "error", ex.Message } });
        } finally {
            if (held) { try { mutex.ReleaseMutex(); } catch {} }
        }
    }

    void RunStdio() {
        Console.InputEncoding = Utf8NoBom;
        Console.OutputEncoding = Utf8NoBom;
        string line;
        while ((line = Console.ReadLine()) != null) {
            Console.WriteLine(AnswerQi(line));
            Console.Out.Flush();
        }
    }

    void RunPipeServer() {
        var queue = new BlockingCollection<WorkItem>();
        int listeners = 4;
        for (int i = 0; i < listeners; i++) {
            var t = new Thread(() => PipeListenerLoop(queue)) { IsBackground = true };
            t.Start();
        }
        foreach (var item in queue.GetConsumingEnumerable()) {
            try { item.Reply = AnswerQi(item.Line); }
            catch (Exception ex) { item.Reply = json.Serialize(new Dictionary<string, object> { { "error", ex.Message } }); }
            finally { item.Done.Set(); }
        }
    }

    void PipeListenerLoop(BlockingCollection<WorkItem> queue) {
        while (true) {
            using (var server = QiNative.Pipe(channel, 8)) {
                try {
                    server.WaitForConnection();
                    if (!QiNative.LocalClient(server, parentSession)) continue;
                    using (var reader = new StreamReader(server, Utf8NoBom, false, 4096, true)) {
                        string line;
                        while ((line = reader.ReadLine()) != null) {
                            var work = new WorkItem { Line = line };
                            queue.Add(work);
                            work.Done.Wait();
                            byte[] bytes = Utf8NoBom.GetBytes(work.Reply + "\n");
                            server.Write(bytes, 0, bytes.Length);
                            server.Flush();
                            server.WaitForPipeDrain();
                        }
                    }
                } catch {}
                finally {
                    try { if (server.IsConnected) server.Disconnect(); } catch {}
                }
            }
        }
    }

    [MTAThread]
    static int Main(string[] args) {
        try {
            QiNative.SetProcessDPIAware();
            int cid = args.Length >= 1 ? int.Parse(args[0]) : 0;
            int pid = args.Length >= 2 ? int.Parse(args[1]) : 0;
            string ch = args.Length >= 3 ? args[2] : "";
            var worker = new QiWorker(cid, pid, ch);
            if (cid == 0) worker.RunStdio();
            else worker.RunPipeServer();
            return 0;
        } catch (Exception ex) {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
