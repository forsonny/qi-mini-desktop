using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;

public static class QiFocus {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibrary(string path);

    static QiFocus() {
        try {
            string dir = Path.GetDirectoryName(typeof(QiFocus).Assembly.Location);
            if (!string.IsNullOrEmpty(dir)) {
                string gpuPath = Path.Combine(dir, "QiGpu.dll");
                if (File.Exists(gpuPath)) LoadLibrary(gpuPath);
            }
        } catch {}
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Box {
        public int left, top, right, bottom;
        public Box(Rectangle r) { left = r.Left; top = r.Top; right = r.Right; bottom = r.Bottom; }
    }

    [DllImport("QiGpu.dll")] static extern int CaptureRegion(IntPtr h, Box bounds, Box crop, IntPtr pixels, long ticks);
    [DllImport("QiGpu.dll")] static extern int CaptureRegionEx(IntPtr h, Box bounds, Box crop, IntPtr pixels, long ticks, int flags);
    [DllImport("QiGpu.dll", CharSet = CharSet.Unicode)] static extern int OcrBgra(IntPtr pixels, int width, int height, StringBuilder outBuf, int outChars);
    [DllImport("QiGpu.dll")] static extern int UiaHasPassword(IntPtr h);
    [DllImport("QiGpu.dll")] static extern void CloseGpu();

    public static int NativeUiaHasPassword(IntPtr h) {
        try { return UiaHasPassword(h); }
        catch (DllNotFoundException) { return -1; }
        catch (EntryPointNotFoundException) { return -1; }
        catch (BadImageFormatException) { return -1; }
    }
    [DllImport("QiGpu.dll")] static extern int StartGpu(IntPtr h);

    static readonly object gate = new object();
    static readonly System.Threading.Timer idle = new System.Threading.Timer(ReleaseIdle, null, -1, -1);
    static long expires;
    static string active, starting, unavailable;
    static long retryAt;

    static void RefreshIdle() {
        expires = Stopwatch.GetTimestamp() + 45 * Stopwatch.Frequency;
        idle.Change(45100, -1);
    }

    static void ReleaseIdle(object unused) {
        lock (gate) {
            if (active != null && Stopwatch.GetTimestamp() >= expires) {
                CloseGpu();
                active = null;
            }
        }
    }

    public static void StopGpu() {
        lock (gate) {
            starting = null;
            if (active != null) { CloseGpu(); active = null; }
        }
    }

    static void WarmUp(IntPtr h, string token) {
        lock (gate) {
            try {
                if (starting != token) return;
                active = null;
                if (StartGpu(h) == 0) {
                    active = token;
                    RefreshIdle();
                }
            } catch (DllNotFoundException) {}
            catch (EntryPointNotFoundException) {}
            catch (BadImageFormatException) {}
            finally {
                if (active == null) {
                    unavailable = token;
                    retryAt = Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency;
                }
                starting = null;
            }
        }
    }

    public static Bitmap TryGpu(IntPtr h, string token, Rectangle bounds, int[] v, long ticks, out Rectangle area) {
        return TryGpuEx(h, token, bounds, v, ticks, 0, 1000000, 4000000, out area);
    }

    public static Bitmap TryGpuEx(IntPtr h, string token, Rectangle bounds, int[] v, long ticks, int flags, long maxTotal, long maxArea, out Rectangle area) {
        area = Rectangle.Empty;
        if (v == null || v.Length == 0 || v.Length % 4 != 0 || v.Length > 32) return null;
        long total = 0;
        for (int i = 0; i < v.Length; i += 4) {
            var r = new Rectangle(v[i], v[i + 1], v[i + 2], v[i + 3]);
            if (r.X < 0 || r.Y < 0 || r.Width <= 0 || r.Height <= 0 || r.X > bounds.Width - r.Width || r.Y > bounds.Height - r.Height) return null;
            total += (long)r.Width * r.Height;
            area = i == 0 ? r : Rectangle.Union(area, r);
        }
        if (total > maxTotal || (long)area.Width * area.Height > maxArea) return null;
        if (!Monitor.TryEnter(gate)) return null;
        try {
            if (active != token) {
                if (unavailable == token && ticks < retryAt) return null;
                if (starting == null) {
                    starting = token;
                    ThreadPool.QueueUserWorkItem(delegate { WarmUp(h, token); });
                }
                return null;
            }
            var bmp = new Bitmap(area.Width, area.Height);
            bool ok = false;
            try {
                var bits = bmp.LockBits(new Rectangle(0, 0, area.Width, area.Height), ImageLockMode.WriteOnly, bmp.PixelFormat);
                int result;
                try {
                    try { result = CaptureRegionEx(h, new Box(bounds), new Box(area), bits.Scan0, ticks, flags); }
                    catch (EntryPointNotFoundException) { result = CaptureRegion(h, new Box(bounds), new Box(area), bits.Scan0, ticks); }
                } finally { bmp.UnlockBits(bits); }
                RefreshIdle();
                if (result != 0 && result != -1 && result != -6) active = null;
                if (result != 0) return null;
                ok = true;
                return bmp;
            } catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
            catch (BadImageFormatException) { return null; }
            finally { if (!ok) bmp.Dispose(); }
        } finally { Monitor.Exit(gate); }
    }

    public static string RunOcr(Bitmap bmp) {
        if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0) return null;
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var bits = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try {
            int stride = bmp.Width * 4;
            var sb = new StringBuilder(65536);
            int len;
            if (bits.Stride == stride) {
                len = OcrBgra(bits.Scan0, bmp.Width, bmp.Height, sb, sb.Capacity);
            } else {
                byte[] buf = new byte[stride * bmp.Height];
                for (int y = 0; y < bmp.Height; y++) Marshal.Copy(IntPtr.Add(bits.Scan0, bits.Stride * y), buf, stride * y, stride);
                var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
                try { len = OcrBgra(handle.AddrOfPinnedObject(), bmp.Width, bmp.Height, sb, sb.Capacity); }
                finally { handle.Free(); }
            }
            return len >= 0 ? sb.ToString(0, len) : null;
        } catch (DllNotFoundException) { return null; }
        catch (EntryPointNotFoundException) { return null; }
        catch (BadImageFormatException) { return null; }
        finally { bmp.UnlockBits(bits); }
    }

    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flag);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    delegate bool VisitWindow(IntPtr child, IntPtr root);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr root, VisitWindow visit, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, IntPtr title);
    [DllImport("user32.dll")] public static extern IntPtr ChildWindowFromPointEx(IntPtr h, System.Drawing.Point p, uint flags);
    [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref System.Drawing.Point p);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out System.Drawing.Point p);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);

    public static bool HasProtectedField(IntPtr root) {
        bool found = false;
        EnumChildWindows(root, delegate(IntPtr child, IntPtr parent) {
            found = IsWindowVisible(child) && QiNative.Pattern(parent, child) == "Protected";
            return !found;
        }, root);
        return found;
    }

    public static bool Ready(IntPtr h, int delay) {
        if (delay > 0) Thread.Sleep(delay);
        IntPtr result;
        return SendMessageTimeout(h, 0, IntPtr.Zero, IntPtr.Zero, 2, 80, out result) != IntPtr.Zero;
    }

    static void CheckPoint(IntPtr h, int x, int y, EventWaitHandle pause) {
        if ((pause != null && pause.WaitOne(0)) || QiNative.GetAsyncKeyState(27) < 0 || GetAncestor(QiNative.GetForegroundWindow(), 2) != h || !QiNative.Hit(h, x, y))
            throw new InvalidOperationException("Pointer target changed or paused. Inspect the result.");
    }

    public static void Pointer(IntPtr h, int[] path, EventWaitHandle pause) {
        int x = path[0], y = path[1];
        CheckPoint(h, x, y, pause);
        if (QiNative.GetAsyncKeyState(1) < 0 || !SetCursorPos(x, y)) throw new InvalidOperationException("Pointer unavailable");
        CheckPoint(h, x, y, pause);
        System.Drawing.Point p;
        if (!GetCursorPos(out p) || p.X != x || p.Y != y) throw new InvalidOperationException("Pointer moved");
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        try {
            Thread.Sleep(12);
            for (int i = 2; i < path.Length; i += 2) {
                int dx = path[i] - x, dy = path[i + 1] - y;
                int steps = Math.Min(32, Math.Max(1, (Math.Max(Math.Abs(dx), Math.Abs(dy)) + 7) / 8));
                for (int j = 1; j <= steps; j++) {
                    int a = x + dx * j / steps, b = y + dy * j / steps;
                    CheckPoint(h, a, b, pause);
                    if (!SetCursorPos(a, b)) throw new InvalidOperationException("Drag interrupted");
                    Thread.Sleep(4);
                }
                x = path[i]; y = path[i + 1];
            }
        } finally { mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
    }

    public static void PhysicalDrag(IntPtr h, int sx, int sy, int ex, int ey, Func<bool> aborted) {
        if (aborted != null && aborted()) throw new InvalidOperationException("Physical drag interrupted by human takeover.");
        if (!SetCursorPos(sx, sy)) throw new InvalidOperationException("Pointer unavailable");
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        try {
            Thread.Sleep(12);
            int dx = ex - sx, dy = ey - sy;
            int steps = Math.Min(32, Math.Max(1, (Math.Max(Math.Abs(dx), Math.Abs(dy)) + 7) / 8));
            for (int j = 1; j <= steps; j++) {
                if ((aborted != null && aborted()) || QiNative.GetAsyncKeyState(27) < 0)
                    throw new InvalidOperationException("Physical drag interrupted by human takeover.");
                int a = sx + dx * j / steps, b = sy + dy * j / steps;
                if (!SetCursorPos(a, b)) throw new InvalidOperationException("Drag interrupted");
                Thread.Sleep(5);
            }
        } finally { mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
    }

    public static void SendModifiedClick(byte[] mods, uint down, uint up) {
        for (int i = 0; i < mods.Length; i++) keybd_event(mods[i], 0, 0, UIntPtr.Zero);
        try {
            Thread.Sleep(15);
            mouse_event(down, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(35);
            mouse_event(up, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(15);
        } finally {
            for (int i = mods.Length - 1; i >= 0; i--) keybd_event(mods[i], 0, 2, UIntPtr.Zero);
        }
    }

    public static byte[] Region(IntPtr h, int width, int height, int[] v) {
        if (v == null || v.Length != 4 || v[0] < 0 || v[1] < 0 || v[2] < 1 || v[3] < 1 || v[0] > width - v[2] || v[1] > height - v[3] || (long)v[2] * v[3] > 1000000)
            throw new ArgumentException("Invalid watch rectangle");
        using (var bmp = QiNative.Capture(h, width, height))
            return Pixels(bmp, new Rectangle(v[0], v[1], v[2], v[3]));
    }

    public static byte[] RegionFast(IntPtr h, string token, Rectangle bounds, int[] v, long ticks) {
        if (v == null || v.Length != 4 || v[0] < 0 || v[1] < 0 || v[2] < 1 || v[3] < 1 || v[0] > bounds.Width - v[2] || v[1] > bounds.Height - v[3] || (long)v[2] * v[3] > 1000000)
            throw new ArgumentException("Invalid watch rectangle");
        Rectangle area;
        using (var gpu = TryGpuEx(h, token, bounds, v, ticks, 0, 1000000, 1000000, out area)) {
            if (gpu != null) return Pixels(gpu, new Rectangle(0, 0, gpu.Width, gpu.Height));
        }
        return Region(h, bounds.Width, bounds.Height, v);
    }

    public static byte[] Pixels(Bitmap bmp, Rectangle rect) {
        var bits = bmp.LockBits(rect, ImageLockMode.ReadOnly, bmp.PixelFormat);
        try {
            int stride = rect.Width * 4;
            byte[] data = new byte[stride * rect.Height];
            for (int y = 0; y < rect.Height; y++) Marshal.Copy(IntPtr.Add(bits.Scan0, bits.Stride * y), data, stride * y, stride);
            return data;
        } finally { bmp.UnlockBits(bits); }
    }

    static readonly object encGate = new object();
    static readonly MemoryStream encStream = new MemoryStream();
    static ImageCodecInfo jpegCodec;
    static ImageCodecInfo GetJpegCodec() {
        if (jpegCodec != null) return jpegCodec;
        foreach (var c in ImageCodecInfo.GetImageEncoders())
            if (c.MimeType == "image/jpeg") { jpegCodec = c; break; }
        return jpegCodec;
    }

    public static string Encode(Bitmap bmp, int limit) {
        lock (encGate) {
            encStream.SetLength(0);
            try {
                bmp.Save(encStream, ImageFormat.Png);
                return encStream.Length > limit ? null : Convert.ToBase64String(encStream.GetBuffer(), 0, (int)encStream.Length);
            } finally {
                Array.Clear(encStream.GetBuffer(), 0, (int)encStream.Length);
                encStream.SetLength(0);
                if (encStream.Capacity > limit * 2) encStream.Capacity = 0;
            }
        }
    }

    public static string EncodeJpeg(Bitmap bmp, int quality, int limit) {
        var codec = GetJpegCodec();
        if (codec == null) return null;
        int q = Math.Min(100, Math.Max(1, quality));
        lock (encGate) {
            encStream.SetLength(0);
            try {
                using (var ep = new EncoderParameters(1)) {
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)q);
                    bmp.Save(encStream, codec, ep);
                }
                return encStream.Length > limit ? null : Convert.ToBase64String(encStream.GetBuffer(), 0, (int)encStream.Length);
            } finally {
                Array.Clear(encStream.GetBuffer(), 0, (int)encStream.Length);
                encStream.SetLength(0);
                if (encStream.Capacity > limit * 2) encStream.Capacity = 0;
            }
        }
    }

    public static Dictionary<string, object> EncodeBounded(Bitmap bmp, bool jpeg, int quality, int limit) {
        int ow = Math.Max(1, bmp.Width), oh = Math.Max(1, bmp.Height);
        string first = jpeg ? EncodeJpeg(bmp, quality, limit) : Encode(bmp, limit);
        if (first != null) {
            var res = new Dictionary<string, object> { { "width", ow }, { "height", oh }, { "scale", 1.0 }, { "base64", first } };
            if (jpeg) res["mimeType"] = "image/jpeg";
            return res;
        }
        double scale = Math.Min(1.0, 1280.0 / Math.Max(ow, oh));
        while (scale >= 0.25) {
            int w = Math.Max(1, (int)Math.Round(ow * scale));
            int h = Math.Max(1, (int)Math.Round(oh * scale));
            if (w == ow && h == oh) { scale *= 0.85; continue; }
            using (var resized = new Bitmap(w, h)) {
                using (var g = Graphics.FromImage(resized)) {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(bmp, 0, 0, w, h);
                }
                string enc = jpeg ? EncodeJpeg(resized, quality, limit) : Encode(resized, limit);
                if (enc != null) {
                    var res = new Dictionary<string, object> { { "width", w }, { "height", h }, { "scale", (double)w / ow }, { "base64", enc } };
                    if (jpeg) res["mimeType"] = "image/jpeg";
                    return res;
                }
            }
            scale *= 0.85;
        }
        throw new Exception("Capture too large");
    }

    public static string Fingerprint(Bitmap bmp, Rectangle rect) {
        using (var sha = SHA256.Create())
            return Convert.ToBase64String(sha.ComputeHash(Pixels(bmp, rect)));
    }

    public static bool Different(byte[] a, byte[] b) {
        if (a == null || b == null || a.Length != b.Length) return true;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return true;
        return false;
    }

    [StructLayout(LayoutKind.Sequential)] struct InputInfo { public uint size, time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref InputInfo info);
    public static long LastInput() {
        var info = new InputInfo { size = (uint)Marshal.SizeOf(typeof(InputInfo)) };
        return GetLastInputInfo(ref info) ? (long)info.time : -1;
    }
}

public static class QiUia {
    static readonly Regex PinWord = new Regex(@"(^|[^a-z0-9])pin([^a-z0-9]|$)", RegexOptions.Compiled);
    static readonly string[] SensitiveTerms = { "password", "passcode", "secret", "one-time code", "verification code" };

    static CacheRequest CreateInspectCache(bool includeValues) {
        var req = new CacheRequest {
            TreeScope = TreeScope.Element,
            AutomationElementMode = AutomationElementMode.Full,
            TreeFilter = Automation.ControlViewCondition
        };
        req.Add(AutomationElement.ControlTypeProperty);
        req.Add(AutomationElement.NameProperty);
        req.Add(AutomationElement.AutomationIdProperty);
        req.Add(AutomationElement.LocalizedControlTypeProperty);
        req.Add(AutomationElement.ClassNameProperty);
        req.Add(AutomationElement.IsPasswordProperty);
        req.Add(AutomationElement.IsEnabledProperty);
        req.Add(AutomationElement.NativeWindowHandleProperty);
        req.Add(AutomationElement.BoundingRectangleProperty);
        req.Add(AutomationElement.RuntimeIdProperty);
        req.Add(AutomationElement.IsInvokePatternAvailableProperty);
        req.Add(AutomationElement.IsValuePatternAvailableProperty);
        req.Add(AutomationElement.IsTogglePatternAvailableProperty);
        req.Add(AutomationElement.IsSelectionItemPatternAvailableProperty);
        req.Add(AutomationElement.IsScrollPatternAvailableProperty);
        req.Add(AutomationElement.IsExpandCollapsePatternAvailableProperty);
        req.Add(AutomationElement.IsRangeValuePatternAvailableProperty);
        if (includeValues) {
            req.Add(ValuePattern.Pattern);
            req.Add(ValuePattern.ValueProperty);
        }
        return req;
    }

    static bool IsSensitiveStrings(bool isPassword, string locType, string ctrlType, string name, string aid, string cls) {
        if (isPassword) return true;
        string hay = string.Concat(locType ?? "", " ", ctrlType ?? "", " ", name ?? "", " ", aid ?? "", " ", cls ?? "").ToLowerInvariant();
        for (int i = 0; i < SensitiveTerms.Length; i++)
            if (hay.Contains(SensitiveTerms[i])) return true;
        return PinWord.IsMatch(hay);
    }

    public static bool IsSensitive(AutomationElement el) {
        if (el == null) return false;
        try {
            var c = el.Current;
            string ct = c.ControlType != null ? c.ControlType.ProgrammaticName : "";
            return IsSensitiveStrings(c.IsPassword, c.LocalizedControlType, ct, c.Name, c.AutomationId, c.ClassName);
        } catch {
            return false;
        }
    }

    static readonly HashSet<string> LeafRoles = new HashSet<string>(StringComparer.Ordinal) {
        "Button", "CheckBox", "RadioButton", "Edit", "Text", "Image",
        "ScrollBar", "Separator", "Thumb", "Slider", "ProgressBar", "Hyperlink"
    };

    public static bool HasPassword(IntPtr hwnd, AutomationElement root) {
        if (QiFocus.HasProtectedField(hwnd)) return true;
        int fast = QiFocus.NativeUiaHasPassword(hwnd);
        if (fast >= 0) return fast == 1;
        if (root == null) return false;
        return root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsPasswordProperty, true)) != null;
    }

    public static Dictionary<string, object> ReadControls(IntPtr rootHwnd, AutomationElement root, string windowToken, Rectangle bounds, int limit, int depth, bool interactive, string find, bool includeValues, bool isChild, Dictionary<string, IntPtr> handleCache) {
        limit = limit > 0 ? Math.Min(500, limit) : 80;
        var cacheReq = CreateInspectCache(includeValues);
        var result = new List<Dictionary<string, object>>();
        var queue = new Queue<KeyValuePair<AutomationElement, int>>();
        AutomationElement cachedRoot;
        try { cachedRoot = root.GetUpdatedCache(cacheReq); }
        catch { cachedRoot = root; }
        queue.Enqueue(new KeyValuePair<AutomationElement, int>(cachedRoot, 0));
        int seen = 0;
        bool hasFind = !string.IsNullOrEmpty(find);

        while (queue.Count > 0 && seen < 1200 && result.Count < limit) {
            var pair = queue.Dequeue();
            var el = pair.Key;
            int level = pair.Value;
            seen++;
            try {
                var c = el.Cached;
                string ctProg = c.ControlType != null ? c.ControlType.ProgrammaticName : "";
                string name = c.Name ?? "";
                string aid = c.AutomationId ?? "";
                if (IsSensitiveStrings(c.IsPassword, c.LocalizedControlType, ctProg, name, aid, c.ClassName)) continue;

                int dot = ctProg.LastIndexOf('.');
                string role = dot >= 0 ? ctProg.Substring(dot + 1) : ctProg;
                IntPtr nh = new IntPtr(c.NativeWindowHandle);
                string native = QiNative.Pattern(rootHwnd, nh);
                if (native == "Protected") continue;

                string origName = name;
                if (native == "Value" && role == "Pane") { name = ""; role = "Edit"; }

                var actions = new List<string>(4);
                if ((bool)el.GetCachedPropertyValue(AutomationElement.IsInvokePatternAvailableProperty)) actions.Add("Invoke");
                if ((bool)el.GetCachedPropertyValue(AutomationElement.IsValuePatternAvailableProperty)) actions.Add("Value");
                if ((bool)el.GetCachedPropertyValue(AutomationElement.IsTogglePatternAvailableProperty)) actions.Add("Toggle");
                if ((bool)el.GetCachedPropertyValue(AutomationElement.IsSelectionItemPatternAvailableProperty)) actions.Add("SelectionItem");
                if ((bool)el.GetCachedPropertyValue(AutomationElement.IsScrollPatternAvailableProperty)) actions.Add("Scroll");
                if ((bool)el.GetCachedPropertyValue(AutomationElement.IsExpandCollapsePatternAvailableProperty)) actions.Add("ExpandCollapse");
                if ((bool)el.GetCachedPropertyValue(AutomationElement.IsRangeValuePatternAvailableProperty)) actions.Add("RangeValue");
                if (!string.IsNullOrEmpty(native) && !actions.Contains(native)) actions.Add(native);

                bool matches = (!interactive || actions.Count > 0) &&
                    (!hasFind || (name + " " + aid + " " + role).IndexOf(find, StringComparison.OrdinalIgnoreCase) >= 0);

                if (matches) {
                    int[] ridArr = el.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty) as int[];
                    if (ridArr == null || ridArr.Length == 0) ridArr = el.GetRuntimeId();
                    string rid = ridArr != null ? string.Join("_", ridArr) : "";
                    if (!string.IsNullOrEmpty(native) && !isChild && handleCache != null && nh != IntPtr.Zero) {
                        if (handleCache.Count >= 500) handleCache.Clear();
                        handleCache[windowToken + ":" + rid] = nh;
                    }
                    var data = new Dictionary<string, object>();
                    data["id"] = rid;
                    data["role"] = role;
                    data["name"] = name.Length > 180 ? name.Substring(0, 180) : name;
                    if (!string.IsNullOrEmpty(aid)) data["automationId"] = aid;
                    if (actions.Count > 0) data["actions"] = actions.ToArray();
                    if (includeValues && actions.Contains("Value")) {
                        if (native == "Value" && ctProg == "ControlType.Pane") {
                            data["value"] = origName.Length > 500 ? origName.Substring(0, 500) : origName;
                        } else {
                            object patObj;
                            if (el.TryGetCachedPattern(ValuePattern.Pattern, out patObj)) {
                                string val = ((ValuePattern)patObj).Cached.Value ?? "";
                                data["value"] = val.Length > 500 ? val.Substring(0, 500) + "..." : val;
                            } else {
                                data["value"] = GetValueText(el);
                            }
                        }
                    }
                    Rect br = c.BoundingRectangle;
                    if (!br.IsEmpty && br.Width > 0 && br.Height > 0 && !double.IsInfinity(br.X) && !double.IsInfinity(br.Y)) {
                        data["rect"] = new int[] {
                            (int)Math.Round(br.X - bounds.X),
                            (int)Math.Round(br.Y - bounds.Y),
                            (int)Math.Round(br.Width),
                            (int)Math.Round(br.Height)
                        };
                    }
                    result.Add(data);
                }

                if (level < depth && !LeafRoles.Contains(role)) {
                    AutomationElementCollection kids = null;
                    try {
                        using (cacheReq.Activate()) {
                            kids = el.FindAll(TreeScope.Children, Automation.ControlViewCondition);
                        }
                    } catch {}
                    if (kids != null) {
                        for (int i = 0; i < kids.Count && queue.Count + seen < 1200; i++) {
                            queue.Enqueue(new KeyValuePair<AutomationElement, int>(kids[i], level + 1));
                        }
                    }
                }
            } catch { continue; }
        }
        return new Dictionary<string, object> {
            { "controls", result.ToArray() },
            { "truncated", queue.Count > 0 || seen >= 1200 },
            { "depth", depth }
        };
    }

    public static string GetValueText(AutomationElement el) {
        try {
            if (IsSensitive(el)) return "[redacted]";
            object pat;
            if (!el.TryGetCurrentPattern(ValuePattern.Pattern, out pat)) return "";
            string val = ((ValuePattern)pat).Current.Value ?? "";
            return val.Length > 500 ? val.Substring(0, 500) + "..." : val;
        } catch { return ""; }
    }

    public static AutomationElement FindByRuntimeId(AutomationElement root, int[] target) {
        if (root == null || target == null || target.Length == 0) return null;
        try {
            var direct = root.FindFirst(TreeScope.Subtree, new PropertyCondition(AutomationElement.RuntimeIdProperty, target));
            if (direct != null) return direct;
        } catch {}
        var req = new CacheRequest {
            TreeScope = TreeScope.Element,
            AutomationElementMode = AutomationElementMode.Full,
            TreeFilter = Automation.ControlViewCondition
        };
        req.Add(AutomationElement.RuntimeIdProperty);
        var queue = new Queue<AutomationElement>();
        try { queue.Enqueue(root.GetUpdatedCache(req)); }
        catch { queue.Enqueue(root); }
        int visited = 0;
        while (queue.Count > 0 && visited < 1500) {
            var el = queue.Dequeue();
            visited++;
            try {
                int[] rid = el.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty) as int[];
                if (rid != null && rid.Length == target.Length) {
                    bool match = true;
                    for (int i = 0; i < rid.Length; i++) if (rid[i] != target[i]) { match = false; break; }
                    if (match) return el;
                }
                AutomationElementCollection kids = null;
                using (req.Activate()) { kids = el.FindAll(TreeScope.Children, Automation.ControlViewCondition); }
                if (kids != null) {
                    for (int i = 0; i < kids.Count && queue.Count + visited < 1500; i++) queue.Enqueue(kids[i]);
                }
            } catch {}
        }
        return null;
    }

    public static int[] ElementRect(AutomationElement el, Rectangle bounds) {
        try {
            Rect br = el.Current.BoundingRectangle;
            if (br.IsEmpty || br.Width <= 0 || br.Height <= 0 || double.IsInfinity(br.X) || double.IsInfinity(br.Y)) return null;
            return new int[] {
                (int)Math.Round(br.X - bounds.X),
                (int)Math.Round(br.Y - bounds.Y),
                (int)Math.Round(br.Width),
                (int)Math.Round(br.Height)
            };
        } catch { return null; }
    }
}
