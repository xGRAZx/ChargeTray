using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ChargeTray
{
    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(32, 32, 32);
        public static readonly Color Card = Color.FromArgb(43, 43, 43);
        public static readonly Color CardHover = Color.FromArgb(52, 52, 52);
        public static readonly Color Border = Color.FromArgb(62, 62, 62);
        public static readonly Color Text = Color.FromArgb(245, 245, 245);
        public static readonly Color Sub = Color.FromArgb(160, 160, 160);
        public static readonly Color Track = Color.FromArgb(68, 68, 68);
        public static readonly Color Green = Color.FromArgb(108, 203, 95);
        public static readonly Color Amber = Color.FromArgb(252, 185, 0);
        public static readonly Color Red = Color.FromArgb(255, 99, 97);
        public static readonly Color Grey = Color.FromArgb(125, 125, 125);
        public static Color Accent = ReadAccent();

        public static Color ReadAccent()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    object v = k == null ? null : k.GetValue("AccentColor");
                    if (v is int)
                    {
                        int abgr = (int)v;
                        var c = Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
                        // lighten for dark background
                        return Blend(c, Color.White, 0.35f);
                    }
                }
            }
            catch { }
            return Color.FromArgb(76, 194, 255);
        }

        public static bool TaskbarIsLight()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("SystemUsesLightTheme");
                    return v is int && (int)v == 1;
                }
            }
            catch { return false; }
        }

        public static Color Blend(Color a, Color b, float t)
        {
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static Color LevelColor(int? level, int threshold, bool active)
        {
            if (!active || !level.HasValue) return Grey;
            if (level.Value <= threshold) return Red;
            if (level.Value <= Math.Max(threshold + 20, 45)) return Amber;
            return Green;
        }

        // ------------------------------------------------------------------ fonts
        static string iconFamily;
        /// <summary>Windows' own symbol font, used for buttons and menu commands.</summary>
        public static string IconFamily
        {
            get
            {
                if (iconFamily == null)
                {
                    iconFamily = "Segoe MDL2 Assets";
                    using (var fc = new InstalledFontCollection())
                        foreach (var f in fc.Families)
                            if (f.Name == "Segoe Fluent Icons") { iconFamily = f.Name; break; }
                }
                return iconFamily;
            }
        }

        public static Font IconFont(float px) { return new Font(IconFamily, px, GraphicsUnit.Pixel); }

        static bool? variable;
        static bool HasFamily(string name)
        {
            try { using (new FontFamily(name)) return true; } catch { return false; }
        }

        /// <summary>Segoe UI Variable (the Windows 11 UI font) when present, Segoe UI otherwise.</summary>
        public static Font UiFont(float px, bool bold = false)
        {
            if (variable == null) variable = HasFamily("Segoe UI Variable Text");
            if (variable.Value)
            {
                // optical sizes: "Display" is drawn for large text, "Text" for body text
                string name = px >= 17
                    ? (bold ? "Segoe UI Variable Display Semib" : "Segoe UI Variable Display")
                    : (bold ? "Segoe UI Variable Text Semibold" : "Segoe UI Variable Text");
                try { return new Font(name, px, GraphicsUnit.Pixel); } catch { }
            }
            return new Font(bold ? "Segoe UI Semibold" : "Segoe UI", px, GraphicsUnit.Pixel);
        }

        static bool? bahn;
        /// <summary>Narrow, sharp digits for tiny tray icons (Bahnschrift ships with Windows 10/11).</summary>
        public static Font DigitFont(float px, bool condensed)
        {
            if (bahn == null) bahn = HasFamily("Bahnschrift Condensed");
            if (bahn.Value)
            {
                try
                {
                    return condensed ? new Font("Bahnschrift Condensed", px, FontStyle.Bold, GraphicsUnit.Pixel)
                                     : new Font("Bahnschrift SemiBold SemiConden", px, GraphicsUnit.Pixel);
                }
                catch { }
            }
            return new Font("Segoe UI", px * 0.85f, FontStyle.Bold, GraphicsUnit.Pixel);
        }

        // ------------------------------------------------------------------ device icons (Material Icons)
        static readonly object fontLock = new object();
        static PrivateFontCollection deviceFonts;
        static IntPtr deviceFontMem;
        static FontFamily deviceFamily;

        /// <summary>A FontFamily of the embedded icon font. GDI+ objects are not thread-safe: each thread gets its own.</summary>
        public static FontFamily NewDeviceFamily()
        {
            lock (fontLock)
            {
                if (deviceFonts == null)
                {
                    deviceFonts = new PrivateFontCollection();
                    try
                    {
                        using (var s = typeof(Theme).Assembly.GetManifestResourceStream("ChargeTray.MaterialIcons.ttf"))
                        using (var ms = new MemoryStream())
                        {
                            s.CopyTo(ms);
                            var data = ms.ToArray();
                            deviceFontMem = Marshal.AllocCoTaskMem(data.Length);   // must stay alive while the font is used
                            Marshal.Copy(data, 0, deviceFontMem, data.Length);
                            deviceFonts.AddMemoryFont(deviceFontMem, data.Length);
                        }
                    }
                    catch (Exception ex) { Scanner.Log("icon font: " + ex.Message); }
                }
                var fams = deviceFonts.Families;
                return fams.Length > 0 ? new FontFamily(fams[0].Name, deviceFonts) : new FontFamily(IconFamily);
            }
        }

        /// <summary>The icon font for the UI thread.</summary>
        public static FontFamily DeviceFamily
        {
            get { if (deviceFamily == null) deviceFamily = NewDeviceFamily(); return deviceFamily; }
        }

        /// <summary>
        /// Draws a Material icon: <paramref name="box"/> is the icon's design square (the artwork uses ~20/24 of it),
        /// centred in <paramref name="r"/>.
        /// </summary>
        public static void DrawDevice(Graphics g, char glyph, float box, Color c, RectangleF r, FontFamily fam = null)
        {
            fam = fam ?? DeviceFamily;
            float x = r.X + (r.Width - box) / 2f, y = r.Y + (r.Height - box) / 2f;
            float asc = box * fam.GetCellAscent(FontStyle.Regular) / fam.GetEmHeight(FontStyle.Regular);
            using (var p = new GraphicsPath())
            {
                p.AddString(glyph.ToString(), fam, (int)FontStyle.Regular, box, new PointF(x, y + box - asc), StringFormat.GenericTypographic);
                var old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(c)) g.FillPath(b, p);
                g.SmoothingMode = old;
            }
        }

        public static Bitmap DeviceBitmap(char glyph, int size, Color c)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
                DrawDevice(g, glyph, size * 1.1f, c, new RectangleF(0, 0, size, size));
            return bmp;
        }

        // ------------------------------------------------------------------ shapes and symbols
        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            if (d <= 0) { p.AddRectangle(r); return p; }
            d = Math.Min(d, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void DrawGlyph(Graphics g, char glyph, float px, Color c, RectangleF r)
        {
            using (var f = IconFont(px))
            using (var b = new SolidBrush(c))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(glyph.ToString(), f, b, r, sf);
        }

        public static Bitmap GlyphBitmap(char glyph, int size, Color c)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                DrawGlyph(g, glyph, size * 0.8f, c, new RectangleF(0, 1, size, size));
            }
            return bmp;
        }
    }

    /// <summary>Renders the little pictures that live in the notification area.</summary>
    public static class TrayRenderer
    {
        public static Icon Render(int? level, DeviceKind kind, TrayStyle style, bool active, bool charging,
                                  int threshold, bool colored, int size)
        {
            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                }
                Color fg = Theme.TaskbarIsLight() ? Color.FromArgb(25, 25, 25) : Color.White;
                Color lc = Theme.LevelColor(level, threshold, active);
                if (!active) fg = Color.FromArgb(150, fg);
                // Auto = the app itself (battery), used when no device is connected
                char glyph = kind == DeviceKind.Auto ? Mi.Battery : Kinds.Get(kind).Glyph;
                Color hi = charging ? Theme.Green : lc;
                if (Theme.TaskbarIsLight()) hi = Theme.Blend(hi, Color.Black, 0.3f);

                if (!level.HasValue)
                    Draw(bmp, g => Theme.DrawDevice(g, glyph, size * 1.15f, fg, new RectangleF(0, 0, size, size)));
                else if (style == TrayStyle.Percent)
                {
                    bool low = level.Value <= threshold && active;
                    Color tc = charging ? hi : (colored || low) ? lc : fg;
                    var t = Text.Make(level.Value.ToString(), size, level.Value >= 100 ? 0.82f : 1f, level.Value >= 100, tc);
                    t.Over(bmp, (size - t.Ink.Width) / 2, (size - t.Ink.Height) / 2 - (charging ? 1 : 0));
                    t.Dispose();
                    if (charging)
                        Draw(bmp, g => { using (var b = new SolidBrush(hi)) g.FillRectangle(b, size * 0.2f, size - Math.Max(1, size / 16), size * 0.6f, Math.Max(1, size / 16)); });
                }
                else if (style == TrayStyle.Overlay)
                {
                    // device icon in the upper-left, a big number in the lower-right with a clear gap around it
                    Draw(bmp, g => Theme.DrawDevice(g, glyph, size * 1.05f, fg, new RectangleF(-size * 0.16f, -size * 0.16f, size, size)));
                    var t = Text.Make(level.Value.ToString(), size, level.Value >= 100 ? 0.72f : 0.86f, true, hi);
                    int x = size - t.Ink.Width, y = size - t.Ink.Height;
                    t.Knock(bmp, x, y, Math.Max(1, size / 16));
                    t.Over(bmp, x, y);
                    t.Dispose();
                }
                else if (style == TrayStyle.Badge)
                {
                    Draw(bmp, g => Theme.DrawDevice(g, glyph, size * 1.0f, fg, new RectangleF(-size * 0.14f, -size * 0.16f, size, size)));
                    var t = Text.Make(level.Value.ToString(), size, level.Value >= 100 ? 0.6f : 0.7f, true, Color.FromArgb(18, 18, 18));
                    int pad = Math.Max(1, size / 12), bh = t.Ink.Height + 2 * pad, bw = Math.Min(size, t.Ink.Width + 2 * pad + 1);
                    var badge = new Rectangle(size - bw, size - bh, bw, bh);
                    Draw(bmp, g =>
                    {
                        var old = g.CompositingMode;
                        g.CompositingMode = CompositingMode.SourceCopy;
                        using (var clear = new SolidBrush(Color.Transparent))
                        using (var gp = Theme.Round(RectangleF.Inflate(badge, Math.Max(1, size / 16), Math.Max(1, size / 16)), bh / 2.4f))
                            g.FillPath(clear, gp);
                        g.CompositingMode = old;
                        using (var b = new SolidBrush(hi)) using (var p = Theme.Round(badge, bh / 3f)) g.FillPath(b, p);
                    });
                    t.Over(bmp, badge.X + (badge.Width - t.Ink.Width + 1) / 2, badge.Y + pad);
                    t.Dispose();
                }
                else if (style == TrayStyle.Ring)
                {
                    Draw(bmp, g =>
                    {
                        float w = Math.Max(2f, size / 8f);
                        var r = new RectangleF(w / 2, w / 2, size - w, size - w);
                        using (var tp = new Pen(Color.FromArgb(70, fg), w)) g.DrawEllipse(tp, r);
                        using (var lp = new Pen(hi, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            if (level.Value > 0) g.DrawArc(lp, r, -90, 360f * level.Value / 100f);
                        Theme.DrawDevice(g, charging ? Mi.Bolt : glyph, size * 0.66f, fg, new RectangleF(0, 0, size, size));
                    });
                }
                else
                {
                    Draw(bmp, g =>
                    {
                        float bh = Math.Max(3f, size / 5.5f);
                        Theme.DrawDevice(g, glyph, size * 0.98f, fg, new RectangleF(0, -size * 0.04f, size, size - bh));
                        var tr = new RectangleF(size * 0.06f, size - bh - 0.5f, size * 0.88f, bh);
                        using (var tb = new SolidBrush(Color.FromArgb(90, fg)))
                        using (var path = Theme.Round(tr, bh / 3))
                            g.FillPath(tb, path);
                        float fw = Math.Max(bh / 1.5f, tr.Width * level.Value / 100f);
                        using (var lb = new SolidBrush(hi))
                        using (var path = Theme.Round(new RectangleF(tr.X, tr.Y, fw, tr.Height), bh / 3))
                            g.FillPath(lb, path);
                    });
                }
                IntPtr h = bmp.GetHicon();
                var icon = (Icon)Icon.FromHandle(h).Clone();
                Native.DestroyIcon(h);
                return icon;
            }
        }

        static void Draw(Bitmap bmp, Action<Graphics> a)
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                a(g);
            }
        }

        /// <summary>
        /// Hinted digits cut to their ink and placed on whole pixels, so they stay sharp at 16 px
        /// (drawing text as a path would blur every edge).
        /// </summary>
        sealed class Text : IDisposable
        {
            public Bitmap Bmp;
            public Rectangle Ink;

            public static Text Make(string s, int size, float scale, bool condensed, Color c)
            {
                float px = (float)Math.Round(size * scale);
                var bmp = new Bitmap((int)(px * 3) + 8, (int)(px * 2) + 8, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                using (var f = Theme.DigitFont(px, condensed))
                using (var b = new SolidBrush(c))
                {
                    g.Clear(Color.Transparent);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.DrawString(s, f, b, 4, 4, StringFormat.GenericTypographic);
                }
                var px32 = Pixels(bmp);
                int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
                for (int y = 0; y < bmp.Height; y++)
                    for (int x = 0; x < bmp.Width; x++)
                        if ((px32[y * bmp.Width + x] >> 24 & 0xFF) > 24)
                        { if (x < x0) x0 = x; if (y < y0) y0 = y; if (x > x1) x1 = x; if (y > y1) y1 = y; }
                if (x1 < 0) { x0 = y0 = 0; x1 = y1 = 0; }
                return new Text { Bmp = bmp, Ink = Rectangle.FromLTRB(x0, y0, x1 + 1, y1 + 1) };
            }

            /// <summary>Paints the digits onto <paramref name="dst"/> with their top-left ink pixel at (x, y).</summary>
            public void Over(Bitmap dst, int x, int y)
            {
                using (var g = Graphics.FromImage(dst))
                {
                    g.CompositingMode = CompositingMode.SourceOver;
                    g.DrawImage(Bmp, new Rectangle(x, y, Ink.Width, Ink.Height), Ink, GraphicsUnit.Pixel);
                }
            }

            /// <summary>Clears <paramref name="dst"/> within <paramref name="r"/> pixels of the digits.</summary>
            public void Knock(Bitmap dst, int x, int y, int r)
            {
                var src = Pixels(Bmp);
                var d = Pixels(dst);
                int w = dst.Width, h = dst.Height;
                for (int dy = 0; dy < h; dy++)
                    for (int dx = 0; dx < w; dx++)
                    {
                        int m = 0;
                        for (int oy = -r; oy <= r && m < 255; oy++)
                            for (int ox = -r; ox <= r; ox++)
                            {
                                int sx = dx + ox - x + Ink.X, sy = dy + oy - y + Ink.Y;
                                if (sx < Ink.X || sy < Ink.Y || sx >= Ink.Right || sy >= Ink.Bottom) continue;
                                m = Math.Max(m, src[sy * Bmp.Width + sx] >> 24 & 0xFF);
                            }
                        if (m == 0) continue;
                        int p = d[dy * w + dx], a = (p >> 24 & 0xFF) * (255 - m) / 255;
                        d[dy * w + dx] = (a << 24) | (p & 0xFFFFFF);
                    }
                SetPixels(dst, d);
            }

            public void Dispose() { Bmp.Dispose(); }
        }

        static int[] Pixels(Bitmap b)
        {
            var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var a = new int[b.Width * b.Height];
            for (int y = 0; y < b.Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, a, y * b.Width, b.Width);
            b.UnlockBits(data);
            return a;
        }

        static void SetPixels(Bitmap b, int[] a)
        {
            var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            for (int y = 0; y < b.Height; y++) Marshal.Copy(a, y * b.Width, data.Scan0 + y * data.Stride, b.Width);
            b.UnlockBits(data);
        }
    }
}
