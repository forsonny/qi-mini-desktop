using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

public static class QiNative {
    [DllImport("user32.dll",EntryPoint="SetProcessDPIAware")] static extern bool LegacySetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    public static bool SetProcessDPIAware(){
        try{if(SetProcessDpiAwarenessContext(new IntPtr(-4)))return true;}catch{}
        return LegacySetProcessDPIAware();
    }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback f,IntPtr param);
    delegate bool Callback(IntPtr h,IntPtr arg);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder text,int size);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,uint flags);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr z,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetNamedPipeClientSessionId(IntPtr h,out uint id);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool ProcessIdToSessionId(int pid,out int sid);
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetProcessTimes(IntPtr h,out long create,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h,int flags,StringBuilder text,ref int size);
    [StructLayout(LayoutKind.Sequential)] struct WINRECT { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll",SetLastError=true)] static extern bool GetWindowRect(IntPtr h,out WINRECT rect);
    public static bool GetWindowBounds(IntPtr h,out Rectangle bounds){
        WINRECT r;
        if(!GetWindowRect(h,out r) || r.Right<=r.Left || r.Bottom<=r.Top){bounds=Rectangle.Empty;return false;}
        bounds=new Rectangle(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);
        return true;
    }
    public static bool TryGetProcessMeta(int pid,out int sessionId,out string name,out long startTicks){
        sessionId=-1;name="";startTicks=0;
        if(pid<=4 || !ProcessIdToSessionId(pid,out sessionId))return false;
        IntPtr h=OpenProcess(0x1000u,false,pid);
        if(h==IntPtr.Zero)return false;
        try{
            long c,e,k,u;
            if(!GetProcessTimes(h,out c,out e,out k,out u))return false;
            var sb=new StringBuilder(512);
            int cap=sb.Capacity;
            if(!QueryFullProcessImageName(h,0,sb,ref cap))return false;
            name=Path.GetFileNameWithoutExtension(sb.ToString(0,cap));
            startTicks=DateTime.FromFileTime(c).Ticks;
            return name.Length>0;
        }finally{CloseHandle(h);}
    }
    public static bool LocalClient(NamedPipeServerStream pipe,int host){
        uint id;
        return GetNamedPipeClientSessionId(pipe.SafePipeHandle.DangerousGetHandle(),out id) && id==host;
    }
    public static NamedPipeServerStream Pipe(string name){return Pipe(name,8);}
    public static NamedPipeServerStream Pipe(string name,int maxInstances){
        var acl=new PipeSecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        return new NamedPipeServerStream(name,PipeDirection.InOut,maxInstances,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,65536,65536,acl);
    }
    public static int Owner(IntPtr h){int pid;GetWindowThreadProcessId(h,out pid);return pid;}
    public static string Title(IntPtr h){var b=new StringBuilder(1024);GetWindowText(h,b,b.Capacity);return b.ToString();}
    public static List<long> Windows(){
        var items=new List<long>();
        EnumWindows(delegate(IntPtr h,IntPtr a){if(IsWindowVisible(h)&&Title(h).Length>0)items.Add(h.ToInt64());return true;},IntPtr.Zero);
        return items;
    }
    public static bool Hit(IntPtr h,int x,int y){return GetAncestor(WindowFromPoint(new Point(x,y)),2)==h;}
    public static Bitmap Capture(IntPtr h,int width,int height){
        if(width<=0||height<=0||(long)width*height>40000000)throw new Exception("Unsupported window dimensions");
        var bmp=new Bitmap(width,height);
        try{
            using(var g=Graphics.FromImage(bmp)){
                IntPtr dc=g.GetHdc();
                try{if(!PrintWindow(h,dc,2))throw new Exception("Window capture unsupported");}
                finally{g.ReleaseHdc(dc);}
            }
            return bmp;
        }catch{bmp.Dispose();throw;}
    }

    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int Style(IntPtr h,int index);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder name,int size);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="SendMessageTimeoutW")] static extern IntPtr Message(IntPtr h,uint msg,IntPtr wp,string lp,uint flags,uint ms,out IntPtr result);
    public static string Pattern(IntPtr root,IntPtr h) {
        if(h==IntPtr.Zero || GetAncestor(h,2)!=root || Owner(root)!=Owner(h))return "";
        var name=new StringBuilder(256);GetClassName(h,name,256);
        string cls=name.ToString().ToUpperInvariant();
        int style=Style(h,-16);
        if(cls=="EDIT"||cls.StartsWith("WINDOWSFORMS10.EDIT.")){
            if((style&32)!=0)return "Protected";
            if((style&2048)==0)return "Value";
        }
        if(cls=="BUTTON"||cls.StartsWith("WINDOWSFORMS10.BUTTON.")){
            switch(style&15){
                case 0:case 1:case 11:return "Invoke";
                case 2:case 3:case 5:case 6:return "Toggle";
            }
        }
        return "";
    }
    public static void ControlAction(IntPtr root,IntPtr h,string expected,string text){
        if(Pattern(root,h)!=expected)throw new Exception("Control changed");
        IntPtr result;
        bool write=expected=="Value";
        if(Message(h,write?12u:245u,IntPtr.Zero,write?text:null,2,1500,out result)==IntPtr.Zero || (write&&result==IntPtr.Zero))
            throw new Exception("Control did not confirm delivery. Check its state.");
    }
}

public sealed class QiOverlayItem {
    public int X, Y, Width, Height;
    public string Label;
    public string ColorName;
    public string Style;
}

public static class QiOverlay {
    [StructLayout(LayoutKind.Sequential)] struct Pt { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct Sz { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack=1)] struct Blend { public byte op, flags, alpha, format; }
    [DllImport("user32.dll", SetLastError=true)] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref Pt pptDst, ref Sz psize, IntPtr hdcSrc, ref Pt pptSrc, int crKey, ref Blend pblend, int dwFlags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

    sealed class OverlayForm : Form {
        readonly System.Windows.Forms.Timer expiry = new System.Windows.Forms.Timer();
        public OverlayForm() {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            expiry.Tick += delegate { HideOverlay(); };
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams {
            get {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x080800A8; // WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_TOPMOST
                return cp;
            }
        }
        public void HideOverlay() {
            expiry.Stop();
            ShowWindow(Handle, 0);
        }
        static Color ParseColor(string name) {
            if (string.IsNullOrEmpty(name)) return Color.FromArgb(255, 255, 90, 31);
            switch (name.Trim().ToLowerInvariant()) {
                case "blue": return Color.FromArgb(255, 37, 99, 235);
                case "green": return Color.FromArgb(255, 22, 163, 74);
                case "red": return Color.FromArgb(255, 220, 38, 38);
                case "yellow": return Color.FromArgb(255, 234, 179, 8);
                case "cyan": return Color.FromArgb(255, 6, 182, 212);
                case "purple": return Color.FromArgb(255, 147, 51, 234);
                case "orange": return Color.FromArgb(255, 255, 90, 31);
            }
            try {
                var c = ColorTranslator.FromHtml(name);
                return Color.FromArgb(255, c.R, c.G, c.B);
            } catch {
                return Color.FromArgb(255, 255, 90, 31);
            }
        }
        static GraphicsPath RoundedRect(Rectangle r, int radius) {
            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var path = new GraphicsPath();
            if (d <= 0) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
        public void Render(QiOverlayItem[] items, string note, int ttlMs) {
            expiry.Stop();
            var screen = SystemInformation.VirtualScreen;
            Rectangle bounds = Rectangle.Empty;
            var targetScreen = (items != null && items.Length > 0)
                ? Screen.FromPoint(new Point(items[0].X + Math.Max(1, items[0].Width) / 2, items[0].Y + Math.Max(1, items[0].Height) / 2)).WorkingArea
                : Screen.PrimaryScreen.WorkingArea;
            Rectangle bannerRect = Rectangle.Empty;
            if (!string.IsNullOrEmpty(note)) {
                int bw = Math.Min(targetScreen.Width - 80, Math.Max(260, note.Length * 9 + 48));
                bannerRect = new Rectangle(targetScreen.Left + (targetScreen.Width - bw) / 2, targetScreen.Top + 18, bw, 42);
                bounds = bannerRect;
            }
            if (items != null) {
                foreach (var it in items) {
                    var r = new Rectangle(it.X - 40, it.Y - 40, Math.Max(1, it.Width) + 260, Math.Max(1, it.Height) + 80);
                    bounds = bounds.IsEmpty ? r : Rectangle.Union(bounds, r);
                }
            }
            if (bounds.IsEmpty) { HideOverlay(); return; }
            bounds.Inflate(16, 16);
            bounds = Rectangle.Intersect(bounds, screen);
            if (bounds.Width <= 0 || bounds.Height <= 0) { HideOverlay(); return; }

            using (var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb)) {
                using (var g = Graphics.FromImage(bmp)) {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    using (var labelFont = new Font("Segoe UI", 10f, FontStyle.Bold))
                    using (var noteFont = new Font("Segoe UI", 11f, FontStyle.Bold)) {
                        if (!bannerRect.IsEmpty) {
                            var br = new Rectangle(bannerRect.X - bounds.X, bannerRect.Y - bounds.Y, bannerRect.Width, bannerRect.Height);
                            using (var path = RoundedRect(br, 10))
                            using (var bg = new SolidBrush(Color.FromArgb(228, 20, 24, 33)))
                            using (var border = new Pen(Color.FromArgb(220, 255, 90, 31), 2f))
                            using (var fg = new SolidBrush(Color.White)) {
                                g.FillPath(bg, path);
                                g.DrawPath(border, path);
                                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
                                g.DrawString(note, noteFont, fg, br, sf);
                            }
                        }
                        if (items != null) {
                            foreach (var it in items) {
                                Color accent = ParseColor(it.ColorName);
                                var r = new Rectangle(it.X - bounds.X, it.Y - bounds.Y, Math.Max(4, it.Width), Math.Max(4, it.Height));
                                string style = (it.Style ?? "box").ToLowerInvariant();
                                if (style == "arrow") {
                                    int tx = r.X + r.Width / 2;
                                    int ty = r.Y + r.Height / 2;
                                    int sx = Math.Max(8, tx - 44);
                                    int sy = Math.Max(8, ty - 44);
                                    using (var pen = new Pen(accent, 4f)) {
                                        pen.CustomEndCap = new AdjustableArrowCap(6, 7);
                                        g.DrawLine(pen, sx, sy, tx, ty);
                                    }
                                    using (var ring = new Pen(accent, 2.5f))
                                        g.DrawEllipse(ring, tx - 10, ty - 10, 20, 20);
                                } else {
                                    using (var path = RoundedRect(r, 6))
                                    using (var fill = new SolidBrush(Color.FromArgb(style == "pulse" ? 64 : 38, accent.R, accent.G, accent.B)))
                                    using (var pen = new Pen(accent, style == "pulse" ? 3.5f : 2.5f)) {
                                        g.FillPath(fill, path);
                                        g.DrawPath(pen, path);
                                    }
                                }
                                if (!string.IsNullOrEmpty(it.Label)) {
                                    var size = g.MeasureString(it.Label, labelFont);
                                    int pw = Math.Min(bounds.Width - 8, (int)Math.Ceiling(size.Width) + 16);
                                    int ph = (int)Math.Ceiling(size.Height) + 8;
                                    int px = Math.Max(4, Math.Min(bounds.Width - pw - 4, r.X));
                                    int py = r.Y - ph - 6;
                                    if (py < 4) py = Math.Min(bounds.Height - ph - 4, r.Bottom + 6);
                                    var pill = new Rectangle(px, py, pw, ph);
                                    using (var ppath = RoundedRect(pill, 6))
                                    using (var pbg = new SolidBrush(Color.FromArgb(235, 18, 22, 30)))
                                    using (var pborder = new Pen(accent, 1.5f))
                                    using (var pfg = new SolidBrush(Color.White)) {
                                        g.FillPath(pbg, ppath);
                                        g.DrawPath(pborder, ppath);
                                        g.DrawString(it.Label, labelFont, pfg, px + 8, py + 4);
                                    }
                                }
                            }
                        }
                    }
                }
                IntPtr screenDc = GetDC(IntPtr.Zero);
                IntPtr memDc = CreateCompatibleDC(screenDc);
                IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                IntPtr old = SelectObject(memDc, hBmp);
                try {
                    var ptDst = new Pt { x = bounds.X, y = bounds.Y };
                    var size = new Sz { cx = bounds.Width, cy = bounds.Height };
                    var ptSrc = new Pt { x = 0, y = 0 };
                    var blend = new Blend { op = 0, flags = 0, alpha = 255, format = 1 };
                    ShowWindow(Handle, 8); // SW_SHOWNA
                    UpdateLayeredWindow(Handle, screenDc, ref ptDst, ref size, memDc, ref ptSrc, 0, ref blend, 2);
                    QiNative.SetWindowPos(Handle, new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010 | 0x0040);
                } finally {
                    SelectObject(memDc, old);
                    DeleteObject(hBmp);
                    DeleteDC(memDc);
                    ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
            if (ttlMs > 0) {
                expiry.Interval = Math.Min(60000, Math.Max(200, ttlMs));
                expiry.Start();
            }
        }
    }

    static readonly object gate = new object();
    static OverlayForm form;
    static Thread uiThread;
    static ManualResetEventSlim ready;

    static void EnsureStarted() {
        lock (gate) {
            if (form != null && !form.IsDisposed && uiThread != null && uiThread.IsAlive) return;
            ready = new ManualResetEventSlim(false);
            uiThread = new Thread(delegate() {
                Application.EnableVisualStyles();
                form = new OverlayForm();
                var unused = form.Handle;
                ready.Set();
                Application.Run();
            });
            uiThread.IsBackground = true;
            uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.Start();
            ready.Wait(5000);
        }
    }

    public static bool Show(QiOverlayItem[] items, string note, int ttlMs) {
        EnsureStarted();
        if (form == null || form.IsDisposed) return false;
        form.Invoke(new Action(delegate { form.Render(items, note, ttlMs); }));
        return true;
    }

    public static void Clear() {
        lock (gate) {
            if (form == null || form.IsDisposed) return;
            try { form.Invoke(new Action(delegate { form.HideOverlay(); })); } catch {}
        }
    }
}

public sealed class QiPhysicalGuard : IDisposable {
    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint msg; public IntPtr wParam, lParam; public uint time; public POINT pt; }
    [DllImport("user32.dll", SetLastError=true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint tid);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint tid, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

    readonly Thread thread;
    readonly ManualResetEventSlim started = new ManualResetEventSlim(false);
    readonly HookProc kbProc, msProc;
    readonly Stopwatch clock = Stopwatch.StartNew();
    volatile uint tid;
    volatile bool tripped;
    volatile string reason = "";
    bool hasAnchor, escReleased = true;
    int anchorX, anchorY;
    long lastEscMs = -10000;
    IntPtr kbHook, msHook;

    public bool Tripped { get { return tripped; } }
    public string Reason { get { return reason; } }

    public QiPhysicalGuard() {
        kbProc = OnKeyboard;
        msProc = OnMouse;
        thread = new Thread(RunLoop) { IsBackground = true };
        thread.Start();
        started.Wait(1500);
    }

    IntPtr OnKeyboard(int code, IntPtr wParam, IntPtr lParam) {
        if (code >= 0 && !tripped) {
            int msg = wParam.ToInt32();
            int vk = Marshal.ReadInt32(lParam);
            int flags = Marshal.ReadInt32(lParam, 8);
            if (vk == 0x1B && (flags & 0x10) == 0) {
                if (msg == 0x0101 || msg == 0x0105) {
                    escReleased = true;
                } else if ((msg == 0x0100 || msg == 0x0104) && escReleased) {
                    escReleased = false;
                    long now = clock.ElapsedMilliseconds;
                    if (now - lastEscMs <= 450) {
                        reason = "double-escape";
                        tripped = true;
                        if (tid != 0) PostThreadMessage(tid, 0x0012, IntPtr.Zero, IntPtr.Zero);
                    }
                    lastEscMs = now;
                }
            }
        }
        return CallNextHookEx(kbHook, code, wParam, lParam);
    }

    IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam) {
        if (code >= 0 && !tripped && wParam.ToInt32() == 0x0200) {
            var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
            if ((info.flags & 0x03) == 0) {
                if (!hasAnchor) {
                    hasAnchor = true;
                    anchorX = info.pt.x;
                    anchorY = info.pt.y;
                } else if (Math.Abs(info.pt.x - anchorX) + Math.Abs(info.pt.y - anchorY) >= 8) {
                    reason = "mouse-move";
                    tripped = true;
                    if (tid != 0) PostThreadMessage(tid, 0x0012, IntPtr.Zero, IntPtr.Zero);
                }
            }
        }
        return CallNextHookEx(msHook, code, wParam, lParam);
    }

    void RunLoop() {
        tid = GetCurrentThreadId();
        IntPtr mod = GetModuleHandle(null);
        kbHook = SetWindowsHookEx(13, kbProc, mod, 0);
        msHook = SetWindowsHookEx(14, msProc, mod, 0);
        started.Set();
        try {
            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) {}
        } finally {
            if (kbHook != IntPtr.Zero) UnhookWindowsHookEx(kbHook);
            if (msHook != IntPtr.Zero) UnhookWindowsHookEx(msHook);
            kbHook = IntPtr.Zero;
            msHook = IntPtr.Zero;
        }
    }

    public void Dispose() {
        if (tid != 0) PostThreadMessage(tid, 0x0012, IntPtr.Zero, IntPtr.Zero);
        if (thread.IsAlive) thread.Join(500);
        started.Dispose();
    }
}
