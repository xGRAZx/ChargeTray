using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace ChargeTray
{
    /// <summary>The popup that opens above the tray: a list of device cards.</summary>
    public sealed class FlyoutForm : Form
    {
        readonly TrayApp app;
        float s = 1f;
        int scroll, hover = -1, hoverBtn = -1;
        bool busy;
        DateTime lastHide = DateTime.MinValue;
        readonly Timer fade = new Timer { Interval = 15 };
        readonly Timer spin = new Timer { Interval = 40 };
        float spinAngle;

        const int W = 410, HEADER = 74, CARD = 86, GAP = 8, PAD = 12, FOOTER = 50, MAXCARDS = 6;

        public FlyoutForm(TrayApp app)
        {
            this.app = app;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Bg;
            DoubleBuffered = true;
            KeyPreview = true;
            Text = "ChargeTray";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            fade.Tick += (o, e) => { Opacity = Math.Min(1, Opacity + 0.16); if (Opacity >= 1) fade.Stop(); };
            spin.Tick += (o, e) => { spinAngle = (spinAngle + 24) % 360; Invalidate(BtnRect(0)); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;      // WS_EX_TOOLWINDOW: no Alt+Tab entry
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.RoundCorners(Handle);
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
        }

        int S(float v) { return (int)Math.Round(v * s); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x219) app.RequestRefresh(); // WM_DEVICECHANGE → new device plugged / paired
            base.WndProc(ref m);
        }

        // ------------------------------------------------------------------ show / hide
        public void Toggle()
        {
            if (Visible) { HideFlyout(); return; }
            if ((DateTime.Now - lastHide).TotalMilliseconds < 250) return; // click on tray that just closed us
            ShowFlyout();
        }

        public void ShowFlyout() { ShowFlyout(null); }

        /// <param name="anchor">Point to open next to; the mouse position when null.</param>
        public void ShowFlyout(Point? anchor)
        {
            scroll = 0; hover = -1;
            LayoutWindow(anchor ?? Cursor.Position);
            Opacity = 0;
            Show();
            Activate();
            Native.SetForegroundWindow(Handle);
            fade.Start();
            app.RefreshAsync();
        }

        public void HideFlyout()
        {
            if (!Visible) return;
            fade.Stop();
            Hide();
            lastHide = DateTime.Now;
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (openMenu != null && openMenu.Visible) return;
            HideFlyout();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { HideFlyout(); return true; }
            if (keyData == Keys.F5) { app.RefreshAsync(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        int ContentHeight
        {
            get
            {
                int n = app.Items.Count;
                if (n == 0) return S(170);
                return S(PAD) + Math.Min(n, MAXCARDS) * S(CARD + GAP) - S(GAP) + S(PAD) / 2 + (n > MAXCARDS ? S(CARD / 2) : 0);
            }
        }

        int TotalContent
        {
            get { int n = app.Items.Count; return n == 0 ? S(170) : S(PAD) + n * S(CARD + GAP) - S(GAP) + S(PAD) / 2; }
        }

        void LayoutWindow(Point c)
        {
            int w = S(W), h = S(HEADER) + ContentHeight + S(FOOTER);
            var scr = Screen.FromPoint(c);
            Rectangle wa = scr.WorkingArea, b = scr.Bounds;
            int m = S(12);
            int x = Math.Max(wa.Left + m, Math.Min(c.X - w / 2, wa.Right - w - m));
            int y;
            if (wa.Bottom < b.Bottom && c.Y >= wa.Bottom - 2) y = wa.Bottom - h - m;          // taskbar at bottom
            else if (wa.Top > b.Top && c.Y <= wa.Top + 2) y = wa.Top + m;                      // top
            else
            {
                y = Math.Max(wa.Top + m, Math.Min(c.Y - h / 2, wa.Bottom - h - m));
                if (wa.Right < b.Right && c.X >= wa.Right - 2) x = wa.Right - w - m;           // right
                else if (wa.Left > b.Left && c.X <= wa.Left + 2) x = wa.Left + m;              // left
                else y = wa.Bottom - h - m;
            }
            Bounds = new Rectangle(x, y, w, h);
        }

        public void RefreshView()
        {
            if (!Visible) return;
            var old = Bounds;
            int h = S(HEADER) + ContentHeight + S(FOOTER);
            if (old.Height != h)
            {
                bool bottomAnchored = old.Bottom >= Screen.FromRectangle(old).WorkingArea.Bottom - S(20);
                Bounds = bottomAnchored ? new Rectangle(old.X, old.Bottom - h, old.Width, h) : new Rectangle(old.X, old.Y, old.Width, h);
            }
            ClampScroll();
            Invalidate();
        }

        public void SetBusy(bool b)
        {
            busy = b;
            if (b) spin.Start(); else { spin.Stop(); spinAngle = 0; }
            if (Visible) Invalidate();
        }

        void ClampScroll()
        {
            int max = Math.Max(0, TotalContent - ContentHeight);
            scroll = Math.Max(0, Math.Min(scroll, max));
        }

        // ------------------------------------------------------------------ geometry
        Rectangle ContentRect { get { return new Rectangle(0, S(HEADER), ClientSize.Width, ContentHeight); } }

        Rectangle CardRect(int i)
        {
            var cr = ContentRect;
            return new Rectangle(S(PAD), cr.Top + S(PAD) + i * S(CARD + GAP) - scroll, ClientSize.Width - 2 * S(PAD), S(CARD));
        }

        Rectangle BtnRect(int i) // 0 = refresh, 1 = settings
        {
            int sz = S(34);
            return new Rectangle(ClientSize.Width - S(PAD) - sz * (2 - i) - S(4) * (1 - i), (S(HEADER) - sz) / 2, sz, sz);
        }

        Rectangle FooterLink { get { return new Rectangle(S(PAD), ClientSize.Height - S(FOOTER), S(200), S(FOOTER)); } }

        // ------------------------------------------------------------------ painting
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Bg);

            // header
            using (var f = Theme.UiFont(S(21), true)) using (var b = new SolidBrush(Theme.Text))
                g.DrawString("Заряд пристроїв", f, b, S(PAD + 4), S(12));
            int conn = app.Items.Count(i => i.Connected);
            string sub = app.LastScan.HasValue
                ? string.Format("{0} підключено · оновлено {1:HH:mm}", conn, app.LastScan.Value)
                : "Пошук пристроїв…";
            using (var f = Theme.UiFont(S(13.5f))) using (var b = new SolidBrush(Theme.Sub))
                g.DrawString(sub, f, b, S(PAD + 5), S(44));

            for (int i = 0; i < 2; i++)
            {
                var r = BtnRect(i);
                if (hoverBtn == i)
                    using (var b = new SolidBrush(Theme.CardHover)) using (var p = Theme.Round(r, S(6))) g.FillPath(b, p);
                if (i == 0 && busy)
                {
                    var st = g.Save();
                    g.TranslateTransform(r.X + r.Width / 2f, r.Y + r.Height / 2f);
                    g.RotateTransform(spinAngle);
                    Theme.DrawGlyph(g, (char)0xE72C, S(16), Theme.Accent, new RectangleF(-r.Width / 2f, -r.Height / 2f + S(1), r.Width, r.Height));
                    g.Restore(st);
                }
                else Theme.DrawGlyph(g, i == 0 ? (char)0xE72C : (char)0xE713, S(16), Theme.Text, new RectangleF(r.X, r.Y + S(1), r.Width, r.Height));
            }

            // content
            var cr = ContentRect;
            var state = g.Save();
            g.SetClip(cr);
            if (app.Items.Count == 0) PaintEmpty(g, cr);
            else
                for (int i = 0; i < app.Items.Count; i++)
                {
                    var r = CardRect(i);
                    if (r.Bottom < cr.Top || r.Top > cr.Bottom) continue;
                    PaintCard(g, app.Items[i], r, i == hover);
                }
            g.Restore(state);

            // scrollbar
            if (TotalContent > ContentHeight)
            {
                float ratio = (float)ContentHeight / TotalContent;
                int th = Math.Max(S(24), (int)(cr.Height * ratio));
                int ty = cr.Top + (int)((cr.Height - th) * (scroll / (float)(TotalContent - ContentHeight)));
                using (var b = new SolidBrush(Color.FromArgb(90, 255, 255, 255)))
                using (var p = Theme.Round(new Rectangle(ClientSize.Width - S(5), ty, S(3), th), S(1.5f)))
                    g.FillPath(b, p);
            }

            // footer
            int fy = ClientSize.Height - S(FOOTER);
            using (var p = new Pen(Theme.Border)) g.DrawLine(p, 0, fy, ClientSize.Width, fy);
            using (var b = new SolidBrush(Color.FromArgb(28, 28, 28))) g.FillRectangle(b, 0, fy + 1, ClientSize.Width, S(FOOTER));
            var fl = FooterLink;
            Color lc = hoverBtn == 2 ? Theme.Text : Theme.Accent;
            Theme.DrawDevice(g, (char)0xE1A7, S(20), lc, new RectangleF(fl.X, fy, S(22), S(FOOTER)));
            using (var f = Theme.UiFont(S(14))) using (var b = new SolidBrush(lc))
            using (var sf = new StringFormat { LineAlignment = StringAlignment.Center })
                g.DrawString("Параметри Bluetooth", f, b, new RectangleF(fl.X + S(26), fy, S(190), S(FOOTER)), sf);
            using (var f = Theme.UiFont(S(13))) using (var b = new SolidBrush(Theme.Sub))
            using (var sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far })
                g.DrawString("Низький заряд: ≤" + app.Settings.LowThreshold + "%", f, b,
                    new RectangleF(0, fy, ClientSize.Width - S(PAD + 4), S(FOOTER)), sf);

            using (var p = new Pen(Theme.Border)) g.DrawRectangle(p, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        void PaintEmpty(Graphics g, Rectangle cr)
        {
            Theme.DrawDevice(g, (char)0xE1A7, S(44), Theme.Grey, new RectangleF(0, cr.Top + S(18), cr.Width, S(50)));
            using (var f = Theme.UiFont(S(16), true)) using (var b = new SolidBrush(Theme.Text))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center })
                g.DrawString(busy && !app.LastScan.HasValue ? "Шукаю пристрої…" : "Пристроїв із батареєю не знайдено", f, b,
                    new RectangleF(S(20), cr.Top + S(76), cr.Width - S(40), S(26)), sf);
            using (var f = Theme.UiFont(S(13))) using (var b = new SolidBrush(Theme.Sub))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center })
                g.DrawString("Підключіть навушники, мишку, клавіатуру чи геймпад — вони з'являться тут автоматично.",
                    f, b, new RectangleF(S(28), cr.Top + S(104), cr.Width - S(56), S(50)), sf);
        }

        void PaintCard(Graphics g, ViewItem it, Rectangle r, bool hot)
        {
            int th = app.Settings.LowThreshold;
            Color lc = Theme.LevelColor(it.Level, th, it.Connected);
            using (var b = new SolidBrush(hot ? Theme.CardHover : Theme.Card))
            using (var p = Theme.Round(r, S(8)))
            {
                g.FillPath(b, p);
                if (it.Connected && it.Level.HasValue && it.Level.Value <= th)
                    using (var pen = new Pen(Color.FromArgb(110, Theme.Red), S(1))) g.DrawPath(pen, p);
            }

            // icon bubble
            int d = S(50);
            var ic = new Rectangle(r.X + S(14), r.Y + (r.Height - d) / 2, d, d);
            using (var b = new SolidBrush(Color.FromArgb(it.Connected ? 38 : 22, lc))) g.FillEllipse(b, ic);
            Theme.DrawDevice(g, Kinds.Get(it.Kind).Glyph, S(30), it.Connected ? lc : Theme.Sub, ic);
            if (it.Charging)
            {
                var bc = new Rectangle(ic.Right - S(17), ic.Bottom - S(17), S(20), S(20));
                using (var b = new SolidBrush(Theme.Green)) g.FillEllipse(b, bc);
                using (var p = new Pen(hot ? Theme.CardHover : Theme.Card, S(2))) g.DrawEllipse(p, bc);
                Theme.DrawDevice(g, Mi.Bolt, S(15), Color.FromArgb(20, 20, 20), bc);
            }

            // percentage
            int right = r.Right - S(14);
            string pct = it.Level.HasValue ? (it.Approximate ? "≈" : "") + it.Level.Value : "—";
            using (var fBig = Theme.UiFont(S(27), true))
            using (var fSm = Theme.UiFont(S(15), true))
            using (var b = new SolidBrush(it.Connected ? Theme.Text : Theme.Sub))
            {
                var szP = g.MeasureString("%", fSm, PointF.Empty, StringFormat.GenericTypographic);
                var szN = g.MeasureString(pct, fBig, PointF.Empty, StringFormat.GenericTypographic);
                float ny = r.Y + (r.Height - szN.Height) / 2f - S(1);
                g.DrawString(pct, fBig, b, right - szP.Width - szN.Width - S(1), ny, StringFormat.GenericTypographic);
                if (it.Level.HasValue)
                    g.DrawString("%", fSm, b, right - szP.Width, ny + szN.Height - szP.Height - S(3), StringFormat.GenericTypographic);
            }

            int tx = ic.Right + S(14);
            int textRight = r.Right - S(100);

            // badges (pinned / primary)
            int bx = textRight;
            if (it.Primary) { Theme.DrawGlyph(g, (char)0xE735, S(11), Theme.Accent, new RectangleF(bx, r.Y + S(9), S(14), S(16))); bx -= S(16); }
            if (it.Pinned) { Theme.DrawGlyph(g, (char)0xE718, S(11), Theme.Sub, new RectangleF(bx, r.Y + S(9), S(14), S(16))); bx -= S(16); }

            using (var f = Theme.UiFont(S(16.5f), true)) using (var b = new SolidBrush(Theme.Text))
            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(it.Name, f, b, new RectangleF(tx, r.Y + S(11), bx - tx + S(14), S(26)), sf);

            string status;
            if (it.Charging) status = "Заряджається";
            else if (it.Connected && it.HoursLeft.HasValue) status = it.Source + " · ще ≈" + Math.Round(it.HoursLeft.Value) + " год";
            else if (it.Connected) status = it.Source + " · підключено";
            else status = "Не підключено" + (it.LastSeen.HasValue ? " · " + Ago(it.LastSeen.Value) : "");
            using (var f = Theme.UiFont(S(13.5f))) using (var b = new SolidBrush(it.Charging ? Theme.Green : Theme.Sub))
            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(status, f, b, new RectangleF(tx, r.Y + S(38), textRight - tx + S(14), S(20)), sf);

            // bar
            var bar = new RectangleF(tx + S(1), r.Bottom - S(18), textRight - tx + S(10), S(5));
            using (var b = new SolidBrush(Theme.Track)) using (var p = Theme.Round(bar, S(2.5f))) g.FillPath(b, p);
            if (it.Level.HasValue && it.Level.Value > 0)
            {
                var fill = new RectangleF(bar.X, bar.Y, Math.Max(S(5), bar.Width * it.Level.Value / 100f), bar.Height);
                using (var b = new SolidBrush(lc)) using (var p = Theme.Round(fill, S(2.5f))) g.FillPath(b, p);
            }
        }

        static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalMinutes < 1) return "щойно";
            if (d.TotalMinutes < 60) return (int)d.TotalMinutes + " хв тому";
            if (d.TotalHours < 24) return (int)d.TotalHours + " год тому";
            if (d.TotalDays < 30) return (int)d.TotalDays + " дн тому";
            return t.ToString("dd.MM.yyyy");
        }

        // ------------------------------------------------------------------ input
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = -1, hb = -1;
            if (ContentRect.Contains(e.Location))
                for (int i = 0; i < app.Items.Count; i++) if (CardRect(i).Contains(e.Location)) { h = i; break; }
            for (int i = 0; i < 2; i++) if (BtnRect(i).Contains(e.Location)) hb = i;
            var fl = FooterLink;
            if (new Rectangle(fl.X, fl.Y, S(190), fl.Height).Contains(e.Location)) hb = 2;
            if (h != hover || hb != hoverBtn) { hover = h; hoverBtn = hb; Invalidate(); }
            Cursor = (h >= 0 || hb >= 0) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = -1; hoverBtn = -1; Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            scroll -= e.Delta / 120 * S(CARD / 2);
            ClampScroll();
            OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, e.X, e.Y, 0));
            Invalidate();
        }

        ContextMenuStrip openMenu;

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (hoverBtn == 0) { app.RefreshAsync(); return; }
            if (hoverBtn == 1) { app.OpenSettings(); return; }
            if (hoverBtn == 2) { HideFlyout(); TrayApp.OpenBtSettings(); return; }
            if (hover >= 0 && hover < app.Items.Count)
            {
                var it = app.Items[hover];
                if (e.Button == MouseButtons.Left && (ModifierKeys & Keys.Control) != 0) { app.EditDevice(it); return; }
                openMenu = app.BuildDeviceMenu(it, false);
                openMenu.Closed += (o, a) => { var m = (ContextMenuStrip)o; BeginInvoke((Action)(() => { m.Dispose(); if (!ContainsFocus) HideFlyout(); })); };
                openMenu.Show(this, e.Location);
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
        }
    }

    // ---------------------------------------------------------------------- dark context menus
    public static class DarkMenu
    {
        public static ToolStripMenuItem Item(string text, char glyph, EventHandler click)
        {
            var it = new ToolStripMenuItem(text) { ForeColor = Theme.Text };
            if (glyph != (char)0) it.Image = Theme.GlyphBitmap(glyph, 18, Theme.Text);
            if (click != null) it.Click += click;
            return it;
        }

        /// <summary>Menu item with a device icon (Material Icons).</summary>
        public static ToolStripMenuItem DeviceItem(string text, char glyph, EventHandler click)
        {
            var it = new ToolStripMenuItem(text) { ForeColor = Theme.Text, Image = Theme.DeviceBitmap(glyph, 18, Theme.Text) };
            if (click != null) it.Click += click;
            return it;
        }

        public static void Apply(ToolStrip m)
        {
            m.Renderer = new Renderer();
            m.BackColor = Color.FromArgb(44, 44, 44);
            m.ForeColor = Theme.Text;
            m.Font = Theme.UiFont(14);
            m.Padding = new Padding(2, 4, 2, 4);
            foreach (ToolStripItem i in m.Items) Style(i);
        }

        static void Style(ToolStripItem i)
        {
            i.ForeColor = Theme.Text;
            var mi = i as ToolStripMenuItem;
            if (mi == null) return;
            mi.Padding = new Padding(2, 3, 2, 3);
            if (mi.HasDropDownItems)
            {
                mi.DropDown.BackColor = Color.FromArgb(44, 44, 44);
                ((ToolStripDropDownMenu)mi.DropDown).Renderer = new Renderer();
                mi.DropDown.Font = Theme.UiFont(14);
                mi.DropDown.MaximumSize = new Size(400, Screen.PrimaryScreen.WorkingArea.Height - 40);
                foreach (ToolStripItem c in mi.DropDownItems) Style(c);
            }
        }

        sealed class Colors : ProfessionalColorTable
        {
            static readonly Color bg = Color.FromArgb(44, 44, 44), hi = Color.FromArgb(62, 62, 62);
            public override Color ToolStripDropDownBackground { get { return bg; } }
            public override Color ImageMarginGradientBegin { get { return bg; } }
            public override Color ImageMarginGradientMiddle { get { return bg; } }
            public override Color ImageMarginGradientEnd { get { return bg; } }
            public override Color MenuBorder { get { return Color.FromArgb(70, 70, 70); } }
            public override Color MenuItemBorder { get { return hi; } }
            public override Color MenuItemSelected { get { return hi; } }
            public override Color MenuItemSelectedGradientBegin { get { return hi; } }
            public override Color MenuItemSelectedGradientEnd { get { return hi; } }
            public override Color SeparatorDark { get { return Color.FromArgb(70, 70, 70); } }
            public override Color SeparatorLight { get { return bg; } }
            public override Color CheckBackground { get { return Color.FromArgb(60, Theme.Accent); } }
            public override Color CheckSelectedBackground { get { return Color.FromArgb(90, Theme.Accent); } }
            public override Color CheckPressedBackground { get { return Color.FromArgb(90, Theme.Accent); } }
        }

        sealed class Renderer : ToolStripProfessionalRenderer
        {
            public Renderer() : base(new Colors()) { RoundedEdges = false; }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Sub;
                if (e.Item is ToolStripLabel && !(e.Item is ToolStripMenuItem)) e.TextColor = Theme.Accent;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = Theme.Sub;
                base.OnRenderArrow(e);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var r = new Rectangle(e.ImageRectangle.X - 2, e.ImageRectangle.Y - 2, e.ImageRectangle.Width + 4, e.ImageRectangle.Height + 4);
                using (var b = new SolidBrush(Color.FromArgb(70, Theme.Accent)))
                using (var p = Theme.Round(r, 4)) g.FillPath(b, p);
                if (e.Image != null) g.DrawImage(e.Image, e.ImageRectangle);
                else Theme.DrawGlyph(g, (char)0xE73E, 13, Theme.Accent, e.ImageRectangle);
            }
        }
    }
}
