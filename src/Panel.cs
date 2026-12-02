using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ChargeTray
{
    /// <summary>One device on the taskbar panel (an immutable snapshot handed to the panel thread).</summary>
    public sealed class PanelItem
    {
        public string Id, Title, Detail;
        public char Glyph;
        public int? Level;
        public bool Charging, Approx, Low;
        public Color LevelColor;

        public string Key
        {
            get { return Id + "|" + Glyph + "|" + Level + "|" + Charging + Approx + Low + "|" + LevelColor.ToArgb(); }
        }
    }

    /// <summary>Draws the panel: a rounded plate with every active device (also used for screenshots).</summary>
    public static class PanelRenderer
    {
        public sealed class Layout
        {
            public Size Size;
            public Rectangle[] Items = new Rectangle[0];
        }

        static Font TextFont(float px)
        {
            try { return new Font("Segoe UI Variable Display Semib", px, GraphicsUnit.Pixel); }
            catch { return new Font("Segoe UI Semibold", px, GraphicsUnit.Pixel); }
        }

        static string Pct(PanelItem it)
        {
            return it.Level.HasValue ? (it.Approx ? "≈" : "") + it.Level.Value + "%" : "—";
        }

        /// <param name="k">DPI scale (1 = 96 dpi)</param>
        /// <param name="thickness">taskbar height (horizontal) or width (vertical)</param>
        public static Bitmap Render(IList<PanelItem> items, PanelStyle style, float k, int thickness, bool vertical,
                                    bool light, int hover, FontFamily fam, out Layout layout)
        {
            layout = new Layout();
            Color fg = light ? Color.FromArgb(20, 20, 20) : Color.White;
            Func<float, int> S = v => (int)Math.Round(v * k);
            int iconW = style == PanelStyle.Rings ? S(24) : S(20);
            int gap = S(5), itemGap = S(14), padX = S(10), padY = S(6);
            int n = items.Count;

            using (var font = TextFont(15 * k))
            using (var measure = new Bitmap(1, 1))
            using (var mg = Graphics.FromImage(measure))
            {
                mg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var textW = new int[n];
                int boltW = S(11);
                for (int i = 0; i < n; i++)
                    textW[i] = (int)Math.Ceiling(mg.MeasureString(Pct(items[i]), font, 400, StringFormat.GenericTypographic).Width)
                               + (items[i].Charging ? boltW : 0);
                int textH = (int)Math.Ceiling(font.GetHeight(mg));

                // ---- geometry
                var rects = new Rectangle[n];
                Size size;
                Rectangle plate;
                if (!vertical)
                {
                    int plateH = Math.Min(S(36), thickness - 2 * Math.Max(2, S(5)));
                    int x = padX;
                    for (int i = 0; i < n; i++)
                    {
                        if (i > 0) x += itemGap;
                        int w = iconW + gap + textW[i];
                        rects[i] = new Rectangle(x, 0, w, thickness);
                        x += w;
                    }
                    size = new Size(x + padX, thickness);
                    plate = new Rectangle(0, (thickness - plateH) / 2, size.Width - 1, plateH - 1);
                }
                else
                {
                    int y = padY, ih = iconW + S(2) + textH;
                    for (int i = 0; i < n; i++)
                    {
                        if (i > 0) y += S(10);
                        rects[i] = new Rectangle(0, y, thickness, ih);
                        y += ih;
                    }
                    size = new Size(thickness, y + padY);
                    int plateW = Math.Min(S(56), thickness - 2 * Math.Max(2, S(5)));
                    plate = new Rectangle((thickness - plateW) / 2, 0, plateW - 1, size.Height - 1);
                }
                layout.Size = size;
                layout.Items = rects;

                var bmp = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                    // plate
                    float rad = S(8);
                    using (var p = Theme.Round(plate, rad))
                    using (var b = new SolidBrush(light ? Color.FromArgb(20, 0, 0, 0) : Color.FromArgb(26, 255, 255, 255)))
                    using (var pen = new Pen(light ? Color.FromArgb(34, 0, 0, 0) : Color.FromArgb(36, 255, 255, 255), 1f))
                    { g.FillPath(b, p); g.DrawPath(pen, p); }

                    for (int i = 0; i < n; i++)
                    {
                        var it = items[i];
                        var r = rects[i];
                        Color lc = it.Charging ? Theme.Green : it.LevelColor;
                        if (light) lc = Theme.Blend(lc, Color.Black, 0.25f);
                        Color tc = it.Low && !it.Charging ? lc : it.Charging ? lc : fg;
                        if (style == PanelStyle.Plain) tc = lc;

                        if (i == hover)
                        {
                            var hr = vertical ? new Rectangle(plate.X + S(3), r.Y - S(4), plate.Width - S(6), r.Height + S(8))
                                              : new Rectangle(r.X - S(6), plate.Y + S(3), r.Width + S(12), plate.Height - S(6));
                            using (var b = new SolidBrush(light ? Color.FromArgb(22, 0, 0, 0) : Color.FromArgb(24, 255, 255, 255)))
                            using (var p = Theme.Round(hr, S(5))) g.FillPath(b, p);
                        }

                        // icon (with a charge ring around it)
                        RectangleF ic = vertical
                            ? new RectangleF(r.X + (r.Width - iconW) / 2f, r.Y, iconW, iconW)
                            : new RectangleF(r.X, (thickness - iconW) / 2f, iconW, iconW);
                        if (style == PanelStyle.Rings)
                        {
                            float sw = 2.2f * k;
                            var rr = RectangleF.Inflate(ic, -sw / 2, -sw / 2);
                            using (var tp = new Pen(Color.FromArgb(light ? 45 : 55, fg), sw)) g.DrawEllipse(tp, rr);
                            if (it.Level.HasValue && it.Level.Value > 0)
                                using (var lp = new Pen(lc, sw) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                    g.DrawArc(lp, rr, -90, 360f * Math.Min(100, it.Level.Value) / 100f);
                            Theme.DrawDevice(g, it.Glyph, 16 * k, fg, ic, fam);
                        }
                        else Theme.DrawDevice(g, it.Glyph, 20 * k, Color.FromArgb(light ? 230 : 240, fg), ic, fam);

                        // percentage
                        string s = Pct(it);
                        float tw = textW[i] - (it.Charging ? boltW : 0);
                        PointF tp2 = vertical
                            ? new PointF(r.X + (r.Width - textW[i]) / 2f, ic.Bottom + S(2))
                            : new PointF(ic.Right + gap, (thickness - textH) / 2f - (style == PanelStyle.Bars ? S(2) : 0));
                        using (var b = new SolidBrush(tc)) g.DrawString(s, font, b, tp2, StringFormat.GenericTypographic);
                        if (it.Charging)
                            Theme.DrawDevice(g, Mi.Bolt, 13 * k, lc, new RectangleF(tp2.X + tw, tp2.Y + (textH - 13 * k) / 2f + S(1), boltW, 13 * k), fam);

                        if (style == PanelStyle.Bars && it.Level.HasValue)
                        {
                            var tr = new RectangleF(tp2.X, tp2.Y + textH - S(1), tw, Math.Max(2, S(3)));
                            using (var tb = new SolidBrush(Color.FromArgb(light ? 40 : 50, fg))) using (var p = Theme.Round(tr, tr.Height / 2)) g.FillPath(tb, p);
                            var fr = new RectangleF(tr.X, tr.Y, Math.Max(tr.Height, tr.Width * Math.Min(100, it.Level.Value) / 100f), tr.Height);
                            using (var fb = new SolidBrush(lc)) using (var p = Theme.Round(fr, tr.Height / 2)) g.FillPath(fb, p);
                        }
                    }
                }
                return bmp;
            }
        }

        /// <summary>The hover card: device name and details.</summary>
        public static Bitmap RenderTip(PanelItem it, float k, out Size size)
        {
            Func<float, int> S = v => (int)Math.Round(v * k);
            using (var ft = TextFont(14 * k))
            using (var fs = Theme.UiFont(12.5f * k))
            using (var measure = new Bitmap(1, 1))
            using (var mg = Graphics.FromImage(measure))
            {
                var t1 = mg.MeasureString(it.Title ?? "", ft, S(420), StringFormat.GenericTypographic);
                var t2 = mg.MeasureString(it.Detail ?? "", fs, S(420), StringFormat.GenericTypographic);
                int w = (int)Math.Ceiling(Math.Max(t1.Width, t2.Width)) + S(28), h = (int)Math.Ceiling(t1.Height + t2.Height) + S(22);
                size = new Size(w, h);
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    using (var p = Theme.Round(new RectangleF(0.5f, 0.5f, w - 1, h - 1), S(7)))
                    using (var b = new SolidBrush(Color.FromArgb(250, 44, 44, 44)))
                    using (var pen = new Pen(Color.FromArgb(255, 70, 70, 70)))
                    { g.FillPath(b, p); g.DrawPath(pen, p); }
                    using (var b = new SolidBrush(Theme.Text)) g.DrawString(it.Title ?? "", ft, b, S(14), S(9), StringFormat.GenericTypographic);
                    using (var b = new SolidBrush(it.Charging ? Theme.Green : it.Low ? Theme.Red : Theme.Sub))
                        g.DrawString(it.Detail ?? "", fs, b, S(14), S(9) + t1.Height + S(3), StringFormat.GenericTypographic);
                }
                return bmp;
            }
        }
    }

    /// <summary>
    /// A small window embedded in the taskbar, just left of the notification area (the same technique as
    /// TrafficMonitor and similar tools). It lives on its own thread: windows of different processes in one
    /// parent/child chain share input, so nothing slow may ever run on the thread that owns it.
    /// </summary>
    public sealed class TaskbarPanel
    {
        readonly SynchronizationContext ui;
        readonly Action<string> onLeft, onRight;
        readonly object gate = new object();
        List<PanelItem> items = new List<PanelItem>();
        PanelStyle style;
        volatile bool visible;
        Host host;
        readonly ManualResetEvent ready = new ManualResetEvent(false);

        /// <summary>Raised on the UI thread when the panel appears or disappears.</summary>
        public event Action VisibleChanged;
        public bool Visible { get { return visible; } }

        public TaskbarPanel(Action<string> leftClick, Action<string> rightClick)
        {
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            onLeft = leftClick; onRight = rightClick;
            var t = new Thread(Run) { IsBackground = true, Name = "ChargeTray panel" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            ready.WaitOne(3000);
        }

        /// <summary>Shows these devices (an empty list hides the panel).</summary>
        public void Show(IList<PanelItem> list, PanelStyle st)
        {
            lock (gate) { items = list.ToList(); style = st; }
            if (host != null) host.Post(Host.WM_SYNC);
        }

        public void Close()
        {
            if (host != null) host.Post(Host.WM_QUIT_PANEL);
        }

        void Run()
        {
            try
            {
                host = new Host(this);
                ready.Set();
                Application.Run();
            }
            catch (Exception ex) { Scanner.Log("panel: " + ex); ready.Set(); }
        }

        void SetVisible(bool v)
        {
            if (visible == v) return;
            visible = v;
            ui.Post(_ => { var h = VisibleChanged; if (h != null) h(); }, null);
        }

        // ================================================================== native
        const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPSIBLINGS = 0x04000000, WS_POPUP = unchecked((int)0x80000000);
        const int WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_TOPMOST = 0x8, WS_EX_NOACTIVATE = 0x08000000,
                  WS_EX_TRANSPARENT = 0x20, WS_EX_NOPARENTNOTIFY = 0x4;
        const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_NOZORDER = 0x4, SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2;

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; public SIZE(int w, int h) { W = w; H = h; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)] struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwnd; public uint dwHoverTime; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern int MapWindowPoints(IntPtr from, IntPtr to, ref RECT r, int n);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
        [DllImport("user32.dll")] static extern bool KillTimer(IntPtr h, IntPtr id);
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);
        [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr inst, IntPtr id);
        [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr c);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] static extern int GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pptDst, ref SIZE size, IntPtr src,
            ref POINT pptSrc, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pptDst, ref SIZE size, IntPtr src,
            ref POINT pptSrc, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

        /// <summary>Pushes a 32-bit ARGB bitmap to a layered window (per-pixel alpha).</summary>
        static void Push(IntPtr hwnd, Bitmap bmp, Point? screenPos)
        {
            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hbmp = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hbmp = bmp.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(mem, hbmp);
                var size = new SIZE(bmp.Width, bmp.Height);
                var src = new POINT(0, 0);
                var blend = new BLENDFUNCTION { Op = 0, Flags = 0, Alpha = 255, Format = 1 }; // AC_SRC_ALPHA
                bool ok;
                if (screenPos.HasValue)
                {
                    var dst = new POINT(screenPos.Value.X, screenPos.Value.Y);
                    ok = UpdateLayeredWindow(hwnd, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2);
                }
                else ok = UpdateLayeredWindow(hwnd, screen, IntPtr.Zero, ref size, mem, ref src, 0, ref blend, 2); // ULW_ALPHA
                if (!ok) Scanner.Log("panel: UpdateLayeredWindow failed, error " + Marshal.GetLastWin32Error() + (screenPos.HasValue ? " (tip)" : " (panel)"));
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(mem, old);
                if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        // ================================================================== panel thread
        /// <summary>Message-only window that owns the timer and talks to the UI thread.</summary>
        sealed class Host : NativeWindow
        {
            public const int WM_SYNC = 0x8001, WM_QUIT_PANEL = 0x8002;
            const int WM_TIMER = 0x113;
            readonly TaskbarPanel owner;
            readonly FontFamily fam = Theme.NewDeviceFamily();
            PanelWnd panel;
            TipWnd tip;
            string renderedKey;
            PanelRenderer.Layout layout;
            List<PanelItem> shown = new List<PanelItem>();
            public int Hover = -1;
            int tipFor = -1;
            RECT taskbarRect;
            bool vertical;
            float k = 1;

            public Host(TaskbarPanel owner)
            {
                this.owner = owner;
                CreateHandle(new CreateParams { Caption = "ChargeTray panel host", Parent = new IntPtr(-3) }); // HWND_MESSAGE
                SetTimer(Handle, new IntPtr(1), 1000, IntPtr.Zero);
            }

            public void Post(int msg) { PostMessage(Handle, msg, IntPtr.Zero, IntPtr.Zero); }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_SYNC || (m.Msg == WM_TIMER && m.WParam == new IntPtr(1)))
                {
                    try { Sync(); } catch (Exception ex) { Scanner.Log("panel sync: " + ex.Message); }
                    return;
                }
                if (m.Msg == WM_QUIT_PANEL)
                {
                    KillTimer(Handle, new IntPtr(1));
                    DestroyPanel();
                    if (tip != null) { tip.DestroyHandle(); tip = null; }
                    DestroyHandle();
                    Application.ExitThread();
                    return;
                }
                base.WndProc(ref m);
            }

            void DestroyPanel()
            {
                if (panel != null) { try { if (panel.Handle != IntPtr.Zero) panel.DestroyHandle(); } catch { } panel = null; }
                renderedKey = null;
                HideTip();
                owner.SetVisible(false);
            }

            void Sync()
            {
                List<PanelItem> list; PanelStyle st;
                lock (owner.gate) { list = owner.items; st = owner.style; }
                IntPtr tb = FindWindow("Shell_TrayWnd", null);
                if (list.Count == 0 || tb == IntPtr.Zero || !IsWindowVisible(tb)) { if (panel != null) DestroyPanel(); return; }

                if (panel == null || panel.Handle == IntPtr.Zero || !IsWindow(panel.Handle) || GetParent(panel.Handle) != tb)
                {
                    DestroyPanel();
                    panel = new PanelWnd(this);
                    if (!panel.Create(tb)) { panel = null; return; }
                }

                RECT client; GetClientRect(tb, out client);
                GetWindowRect(tb, out taskbarRect);
                vertical = (client.B - client.T) > (client.R - client.L);
                try { k = GetDpiForWindow(tb) / 96f; } catch { k = 1; }
                if (k <= 0) k = 1;
                bool light = Theme.TaskbarIsLight();
                int thickness = vertical ? client.R - client.L : client.B - client.T;

                if (Hover >= list.Count) Hover = -1;
                string key = string.Join(";", list.Select(i => i.Key)) + "|" + st + "|" + k + "|" + thickness + "|" + vertical + "|" + light + "|" + Hover;
                Bitmap bmp = null;
                if (key != renderedKey)
                {
                    bmp = PanelRenderer.Render(list, st, k, thickness, vertical, light, Hover, fam, out layout);
                    shown = list;
                }

                // just before the notification area (clock, tray icons)
                IntPtr notify = FindWindowEx(tb, IntPtr.Zero, "TrayNotifyWnd", null);
                int w = layout.Size.Width, h = layout.Size.Height, x, y, margin = (int)Math.Round(6 * k);
                if (notify != IntPtr.Zero)
                {
                    RECT nr; GetWindowRect(notify, out nr);
                    MapWindowPoints(IntPtr.Zero, tb, ref nr, 2);
                    if (!vertical) { x = nr.L - margin - w; y = 0; }
                    else { x = 0; y = nr.T - margin - h; }
                }
                else if (!vertical) { x = client.R - (int)(280 * k) - w; y = 0; }
                else { x = 0; y = client.B - (int)(280 * k) - h; }

                panel.Place(x, y, w, h);
                if (bmp != null)
                {
                    Push(panel.Handle, bmp, null);
                    bmp.Dispose();
                    renderedKey = key;
                }
                owner.SetVisible(true);
            }

            // ---- input from the panel window
            public int HitTest(Point p)
            {
                if (layout == null) return -1;
                for (int i = 0; i < layout.Items.Length; i++)
                {
                    var r = layout.Items[i];
                    var hit = vertical ? new Rectangle(0, r.Y - (int)(5 * k), r.Width, r.Height + (int)(10 * k))
                                       : new Rectangle(r.X - (int)(7 * k), 0, r.Width + (int)(14 * k), r.Height);
                    if (hit.Contains(p)) return i;
                }
                return -1;
            }

            public void SetHover(int i)
            {
                if (i == Hover) return;
                Hover = i;
                HideTip();
                Sync();
            }

            public void Click(Point p, bool right)
            {
                HideTip();
                int i = HitTest(p);
                string id = i >= 0 && i < shown.Count ? shown[i].Id : null;
                var a = right ? owner.onRight : owner.onLeft;
                owner.ui.Post(_ => a(id), null);
            }

            public void ShowTip()
            {
                if (Hover < 0 || Hover >= shown.Count || panel == null) return;
                if (tip == null) tip = new TipWnd();
                Size sz;
                using (var bmp = PanelRenderer.RenderTip(shown[Hover], k, out sz))
                {
                    // centre on the item, on the screen side of the taskbar
                    RECT pr; GetWindowRect(panel.Handle, out pr);
                    var r = layout.Items[Hover];
                    var area = Screen.FromRectangle(Rectangle.FromLTRB(taskbarRect.L, taskbarRect.T, taskbarRect.R, taskbarRect.B)).Bounds;
                    int gap = (int)(8 * k), x, y;
                    if (!vertical)
                    {
                        x = pr.L + r.X + r.Width / 2 - sz.Width / 2;
                        bool top = taskbarRect.T <= area.Top && taskbarRect.B < area.Bottom - 50;
                        y = top ? taskbarRect.B + gap : taskbarRect.T - sz.Height - gap;
                    }
                    else
                    {
                        y = pr.T + r.Y + r.Height / 2 - sz.Height / 2;
                        bool left = taskbarRect.L <= area.Left && taskbarRect.R < area.Right - 50;
                        x = left ? taskbarRect.R + gap : taskbarRect.L - sz.Width - gap;
                    }
                    x = Math.Max(area.Left + 4, Math.Min(x, area.Right - sz.Width - 4));
                    y = Math.Max(area.Top + 4, Math.Min(y, area.Bottom - sz.Height - 4));
                    Push(tip.Handle, bmp, new Point(x, y));
                    ShowWindow(tip.Handle, 4); // SW_SHOWNOACTIVATE
                    tipFor = Hover;
                }
            }

            public void HideTip()
            {
                if (tip != null && tipFor >= 0) ShowWindow(tip.Handle, 0);
                tipFor = -1;
            }
        }

        /// <summary>The visible panel: a layered child window of the taskbar.</summary>
        sealed class PanelWnd : NativeWindow
        {
            const int WM_MOUSEMOVE = 0x200, WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205, WM_MOUSELEAVE = 0x2A3,
                      WM_MOUSEACTIVATE = 0x21, WM_SETCURSOR = 0x20, WM_TIMER = 0x113, WM_LBUTTONDOWN = 0x201, WM_RBUTTONDOWN = 0x204;
            readonly Host host;
            bool tracking;
            Rectangle placed;

            public PanelWnd(Host host) { this.host = host; }

            public bool Create(IntPtr taskbar)
            {
                try
                {
                    CreateHandle(new CreateParams
                    {
                        Caption = "ChargeTray", Parent = taskbar, X = 0, Y = 0, Width = 1, Height = 1,
                        Style = WS_CHILD | WS_CLIPSIBLINGS,
                        ExStyle = WS_EX_LAYERED | WS_EX_NOPARENTNOTIFY
                    });
                    return Handle != IntPtr.Zero;
                }
                catch (Exception ex) { Scanner.Log("panel create: " + ex.Message); return false; }
            }

            public void Place(int x, int y, int w, int h)
            {
                var r = new Rectangle(x, y, w, h);
                if (r == placed && IsWindowVisible(Handle)) return;
                SetWindowPos(Handle, IntPtr.Zero, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW); // HWND_TOP among the taskbar's children
                placed = r;
            }

            static Point Pt(IntPtr l) { long v = l.ToInt64(); return new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF)); }

            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case WM_MOUSEACTIVATE: m.Result = new IntPtr(3); return; // MA_NOACTIVATE: don't steal focus from the taskbar
                    case WM_SETCURSOR: SetCursor(LoadCursor(IntPtr.Zero, new IntPtr(32512))); m.Result = new IntPtr(1); return;
                    case WM_MOUSEMOVE:
                        if (!tracking)
                        {
                            var t = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT)), dwFlags = 2, hwnd = Handle }; // TME_LEAVE
                            TrackMouseEvent(ref t);
                            tracking = true;
                        }
                        int i = host.HitTest(Pt(m.LParam));
                        if (i != host.Hover)
                        {
                            host.SetHover(i);
                            KillTimer(Handle, new IntPtr(2));
                            if (i >= 0) SetTimer(Handle, new IntPtr(2), 450, IntPtr.Zero);
                        }
                        return;
                    case WM_MOUSELEAVE:
                        tracking = false;
                        KillTimer(Handle, new IntPtr(2));
                        host.SetHover(-1);
                        return;
                    case WM_TIMER:
                        if (m.WParam == new IntPtr(2)) { KillTimer(Handle, new IntPtr(2)); host.ShowTip(); return; }
                        break;
                    case WM_LBUTTONDOWN: case WM_RBUTTONDOWN: host.HideTip(); return;
                    case WM_LBUTTONUP: host.Click(Pt(m.LParam), false); return;
                    case WM_RBUTTONUP: host.Click(Pt(m.LParam), true); return;
                }
                base.WndProc(ref m);
            }
        }

        /// <summary>Hover card (a top-level layered popup that ignores the mouse).</summary>
        sealed class TipWnd : NativeWindow
        {
            public TipWnd()
            {
                CreateHandle(new CreateParams
                {
                    Caption = "ChargeTray tip", X = 0, Y = 0, Width = 1, Height = 1,
                    Style = WS_POPUP,
                    ExStyle = WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
                });
            }
        }
    }
}
