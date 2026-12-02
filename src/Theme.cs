using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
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

        static string iconFamily;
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
        public static Font UiFont(float px, bool bold = false)
        {
            return new Font(bold ? "Segoe UI Semibold" : "Segoe UI", px, GraphicsUnit.Pixel);
        }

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
            using (var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    Color fg = Theme.TaskbarIsLight() ? Color.FromArgb(25, 25, 25) : Color.White;
                    Color lc = Theme.LevelColor(level, threshold, active);
                    if (!active) fg = Color.FromArgb(150, fg);
                    // Auto = the app itself (battery glyph), used when no device is connected
                    var glyph = kind == DeviceKind.Auto ? (char)0xE83F : Kinds.Get(kind).Glyph;

                    if (!level.HasValue)
                    {
                        Theme.DrawGlyph(g, glyph, size * 0.82f, fg, new RectangleF(0, 0, size, size));
                    }
                    else if (style == TrayStyle.Overlay)
                    {
                        Color nc = charging ? Theme.Green : lc;
                        if (Theme.TaskbarIsLight()) nc = Theme.Blend(nc, Color.Black, 0.35f);
                        DrawIconNumber(g, glyph, level.Value, nc, fg, size);
                    }
                    else if (style == TrayStyle.Badge)
                    {
                        DrawOverlay(g, glyph, level.Value, charging ? Theme.Green : lc, fg, size);
                    }
                    else if (style == TrayStyle.Percent)
                    {
                        bool low = level.Value <= threshold && active;
                        Color tc = (colored || low) ? lc : fg;
                        DrawNumber(g, level.Value, tc, size);
                        if (charging)
                            using (var p = new Pen(Theme.Green, Math.Max(1f, size / 16f)))
                                g.DrawLine(p, size * 0.15f, size - p.Width / 2, size * 0.85f, size - p.Width / 2);
                    }
                    else if (style == TrayStyle.Ring)
                    {
                        float w = Math.Max(2f, size / 8f);
                        var r = new RectangleF(w / 2, w / 2, size - w, size - w);
                        using (var tp = new Pen(Color.FromArgb(70, fg), w))
                            g.DrawEllipse(tp, r);
                        using (var lp = new Pen(lc, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            if (level.Value > 0) g.DrawArc(lp, r, -90, 360f * level.Value / 100f);
                        Theme.DrawGlyph(g, charging ? (char)0xE945 : glyph, size * 0.48f, fg,
                            new RectangleF(0, size * 0.04f, size, size));
                    }
                    else
                    {
                        float bh = Math.Max(3f, size / 5.5f);
                        Theme.DrawGlyph(g, glyph, size * 0.68f, fg, new RectangleF(0, -size * 0.02f, size, size - bh));
                        var tr = new RectangleF(size * 0.06f, size - bh - 0.5f, size * 0.88f, bh);
                        using (var tb = new SolidBrush(Color.FromArgb(90, fg)))
                        using (var path = Theme.Round(tr, bh / 3))
                            g.FillPath(tb, path);
                        float fw = Math.Max(bh / 1.5f, tr.Width * level.Value / 100f);
                        using (var lb = new SolidBrush(charging ? Theme.Green : lc))
                        using (var path = Theme.Round(new RectangleF(tr.X, tr.Y, fw, tr.Height), bh / 3))
                            g.FillPath(lb, path);
                    }
                }
                IntPtr h = bmp.GetHicon();
                var icon = (Icon)Icon.FromHandle(h).Clone();
                Native.DestroyIcon(h);
                return icon;
            }
        }

        /// <summary>
        /// Full-size device icon with the charge number in the lower-right corner; the icon is cut away
        /// around the digits so both stay readable at 16 px.
        /// </summary>
        static void DrawIconNumber(Graphics g, char glyph, int value, Color numColor, Color fg, int size)
        {
            Theme.DrawGlyph(g, glyph, size * 0.80f, fg, new RectangleF(-size * 0.13f, -size * 0.15f, size, size));
            string s = value.ToString();
            using (var fam = new FontFamily("Segoe UI"))
            using (var path = new GraphicsPath())
            {
                path.AddString(s, fam, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
                var b = path.GetBounds();
                float th = (float)Math.Round(size * 0.45f);                 // 16 px icon -> 7 px digits
                float k = th / b.Height, sx = 1f;
                float tw = b.Width * k, maxW = size - 1f;
                if (tw > maxW) { sx = maxW / tw; tw = maxW; }                // squeeze "100"
                float cx = size - tw / 2f, cy = size - th / 2f;
                using (var m = new Matrix())
                {
                    m.Translate(cx, cy);
                    m.Scale(k * sx, k);
                    m.Translate(-(b.X + b.Width / 2f), -(b.Y + b.Height / 2f));
                    path.Transform(m);
                }
                // transparent halo around the digits
                float halo = Math.Max(1.2f, size / 12f);
                var old = g.CompositingMode;
                g.CompositingMode = CompositingMode.SourceCopy;
                using (var pen = new Pen(Color.Transparent, halo * 2) { LineJoin = LineJoin.Round })
                using (var clear = new SolidBrush(Color.Transparent))
                {
                    g.DrawPath(pen, path);
                    g.FillPath(clear, path);
                }
                g.CompositingMode = old;
                using (var br = new SolidBrush(numColor))
                    g.FillPath(br, path);
            }
        }

        /// <summary>Device icon with the charge number on a coloured badge in the lower-right corner.</summary>
        static void DrawOverlay(Graphics g, char glyph, int value, Color badgeColor, Color fg, int size)
        {
            Theme.DrawGlyph(g, glyph, size * 0.74f, fg, new RectangleF(-size * 0.12f, -size * 0.14f, size, size));
            string s = value.ToString();
            using (var fam = new FontFamily("Segoe UI"))
            using (var path = new GraphicsPath())
            {
                path.AddString(s, fam, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
                var b = path.GetBounds();
                float bh = (float)Math.Round(size * 0.58f);                          // 16 px icon -> 9 px badge
                float th = bh - Math.Max(2f, (float)Math.Round(size / 8f));          // digit height
                float k = th / b.Height, sx = 1f;
                float padX = Math.Max(1f, size / 12f);
                float tw = b.Width * k;
                if (tw + 2 * padX > size) { sx = (size - 2 * padX) / tw; tw = size - 2 * padX; } // squeeze "100"
                float bw = (float)Math.Ceiling(tw + 2 * padX);
                var badge = new RectangleF(size - bw, size - bh, bw, bh);

                // cut a transparent gap around the badge so it stands apart from the device icon
                float gp = Math.Max(1f, size / 16f);
                var old = g.CompositingMode;
                g.CompositingMode = CompositingMode.SourceCopy;
                using (var gap = Theme.Round(RectangleF.Inflate(badge, gp, gp), bh / 2.6f))
                using (var clear = new SolidBrush(Color.Transparent))
                    g.FillPath(clear, gap);
                g.CompositingMode = old;

                using (var bp = Theme.Round(badge, bh / 3f))
                using (var bb = new SolidBrush(badgeColor))
                    g.FillPath(bb, bp);
                using (var m = new Matrix())
                {
                    m.Translate(badge.X + badge.Width / 2f, badge.Y + badge.Height / 2f);
                    m.Scale(k * sx, k);
                    m.Translate(-(b.X + b.Width / 2f), -(b.Y + b.Height / 2f));
                    path.Transform(m);
                }
                using (var tb = new SolidBrush(Color.FromArgb(18, 18, 18)))
                    g.FillPath(tb, path);
            }
        }

        static void DrawNumber(Graphics g, int value, Color c, int size)
        {
            string s = value.ToString();
            using (var fam = new FontFamily("Segoe UI"))
            using (var path = new GraphicsPath())
            {
                var style = FontStyle.Bold;
                path.AddString(s, fam, (int)style, 100f, PointF.Empty, StringFormat.GenericTypographic);
                var b = path.GetBounds();
                float maxW = size * (s.Length >= 3 ? 1.0f : 0.98f);
                float maxH = size * 0.78f;
                float k = Math.Min(maxW / b.Width, maxH / b.Height);
                using (var m = new Matrix())
                {
                    m.Translate(size / 2f, size / 2f);
                    m.Scale(k * (s.Length >= 3 ? 0.98f : 1f), k);
                    m.Translate(-(b.X + b.Width / 2), -(b.Y + b.Height / 2));
                    path.Transform(m);
                }
                using (var br = new SolidBrush(c))
                    g.FillPath(br, path);
            }
        }
    }
}
