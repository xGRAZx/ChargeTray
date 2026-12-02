using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace ChargeTray
{
    public class DarkForm : Form
    {
        protected float s = 1f;
        public DarkForm()
        {
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.UiFont(14);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            try
            {
                var bmp = Theme.DeviceBitmap(Mi.Battery, 32, Theme.Accent);
                Icon = Icon.FromHandle(bmp.GetHicon());
            }
            catch { }
        }
        protected int S(float v) { return (int)Math.Round(v * s); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.RoundCorners(Handle);
        }

        protected Label AddLabel(string text, int x, int y, float px = 14, bool bold = false, Color? c = null)
        {
            var l = new Label
            {
                Text = text, AutoSize = true, Location = new Point(x, y), BackColor = Color.Transparent,
                ForeColor = c ?? Theme.Text, Font = Theme.UiFont(S(px), bold)
            };
            Controls.Add(l);
            return l;
        }

        protected CheckBox AddCheck(string text, bool value, int x, int y)
        {
            var c = new CheckBox
            {
                Text = text, Checked = value, AutoSize = true, Location = new Point(x, y),
                ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat, Font = Theme.UiFont(S(14))
            };
            c.FlatAppearance.BorderColor = Theme.Sub;
            c.FlatAppearance.CheckedBackColor = Theme.Accent;
            Controls.Add(c);
            return c;
        }

        protected DarkButton AddButton(string text, bool primary, int x, int y, int w)
        {
            var b = new DarkButton(primary) { Text = text, Location = new Point(x, y), Size = new Size(w, S(36)), Font = Theme.UiFont(S(14), primary) };
            Controls.Add(b);
            return b;
        }

        protected ComboBox AddCombo(IEnumerable<string> items, int sel, int x, int y, int w)
        {
            var c = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Location = new Point(x, y), Width = w,
                BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.UiFont(S(14))
            };
            c.DrawMode = DrawMode.OwnerDrawFixed;
            c.ItemHeight = S(24);
            c.DrawItem += (o, e) =>
            {
                if (e.Index < 0) return;
                bool sel = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                using (var b = new SolidBrush(sel ? Theme.Blend(Theme.Card, Theme.Accent, 0.35f) : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
                TextRenderer.DrawText(e.Graphics, c.Items[e.Index].ToString(), c.Font, new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 4, e.Bounds.Height),
                    c.Enabled ? Theme.Text : Theme.Grey, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            };
            c.EnabledChanged += (o, e) => c.Invalidate();
            c.Items.AddRange(items.Cast<object>().ToArray());
            if (c.Items.Count > 0) c.SelectedIndex = Math.Max(0, Math.Min(sel, c.Items.Count - 1));
            Controls.Add(c);
            return c;
        }

        protected NumericUpDown AddNumber(int value, int min, int max, int x, int y, int w)
        {
            var n = new NumericUpDown
            {
                Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)), Location = new Point(x, y), Width = w,
                BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.UiFont(S(14))
            };
            Controls.Add(n);
            return n;
        }
    }

    public sealed class DarkButton : Button
    {
        readonly bool primary;
        bool hot;
        public DarkButton(bool primary)
        {
            this.primary = primary;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            Color bg = primary ? (hot ? Theme.Blend(Theme.Accent, Color.White, 0.15f) : Theme.Accent) : (hot ? Theme.CardHover : Theme.Card);
            using (var b = new SolidBrush(bg))
            using (var p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 5)) g.FillPath(b, p);
            if (!primary) using (var pen = new Pen(Theme.Border)) using (var p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 5)) g.DrawPath(pen, p);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, primary ? Color.FromArgb(10, 10, 10) : Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>A grid of device-type tiles to pick an icon from.</summary>
    public sealed class IconGrid : Control
    {
        public DeviceKind Selected;
        public DeviceKind AutoKind;
        readonly List<DeviceKind> kinds = new List<DeviceKind>();
        int hover = -1, cols, tw, th;
        readonly float s;
        public event EventHandler SelectionChanged;

        public IconGrid(float scale, int width)
        {
            s = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            kinds.Add(DeviceKind.Auto);
            kinds.AddRange(Kinds.All.Select(k => k.Kind));
            tw = (int)(84 * s); th = (int)(78 * s);
            cols = Math.Max(1, width / tw);
            tw = width / cols;
            Size = new Size(width, ((kinds.Count + cols - 1) / cols) * th);
            BackColor = Theme.Bg;
            Cursor = Cursors.Hand;
        }

        Rectangle Tile(int i) { return new Rectangle((i % cols) * tw, (i / cols) * th, tw, th); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Bg);
            using (var f = Theme.UiFont(11.5f * s))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                for (int i = 0; i < kinds.Count; i++)
                {
                    var r = Tile(i); r.Inflate(-(int)(3 * s), -(int)(3 * s));
                    bool sel = kinds[i] == Selected;
                    using (var b = new SolidBrush(sel ? Color.FromArgb(55, Theme.Accent) : (i == hover ? Theme.CardHover : Theme.Card)))
                    using (var p = Theme.Round(r, 6 * s))
                    {
                        g.FillPath(b, p);
                        if (sel) using (var pen = new Pen(Theme.Accent, 1.5f * s)) g.DrawPath(pen, p);
                    }
                    var ki = kinds[i] == DeviceKind.Auto ? Kinds.Get(AutoKind) : Kinds.Get(kinds[i]);
                    Theme.DrawDevice(g, ki.Glyph, 32 * s, sel ? Theme.Accent : Theme.Text, new RectangleF(r.X, r.Y + 6 * s, r.Width, 36 * s));
                    if (kinds[i] == DeviceKind.Auto)
                        Theme.DrawGlyph(g, (char)0xE9F5, 10 * s, Theme.Accent, new RectangleF(r.Right - 20 * s, r.Y + 4 * s, 16 * s, 16 * s));
                    string label = kinds[i] == DeviceKind.Auto ? "Автоматично" : ki.Label;
                    using (var b = new SolidBrush(sel ? Theme.Text : Theme.Sub))
                        g.DrawString(label, f, b, new RectangleF(r.X + 2, r.Y + 46 * s, r.Width - 4, 22 * s), sf);
                }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = -1;
            for (int i = 0; i < kinds.Count; i++) if (Tile(i).Contains(e.Location)) h = i;
            if (h != hover) { hover = h; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (hover < 0) return;
            Selected = kinds[hover];
            Invalidate();
            if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }
    }

    // ---------------------------------------------------------------------- per-device dialog
    public sealed class DeviceDialog : DarkForm
    {
        public DeviceDialog(TrayApp app, ViewItem it)
        {
            Text = "Налаштування пристрою";
            int w = S(720), x = S(20), y = S(16);
            ClientSize = new Size(w, S(100));

            var preview = new Panel { Location = new Point(x, y), Size = new Size(S(52), S(52)), BackColor = Theme.Bg };
            Controls.Add(preview);
            AddLabel(it.Prefs.LastName ?? it.Name, x + S(66), y + S(2), 16, true);
            AddLabel((it.Source ?? "") + (it.Level.HasValue ? " · " + it.Level + "%" : "") + (it.Connected ? " · підключено" : " · не підключено"),
                x + S(67), y + S(28), 12, false, Theme.Sub);
            y += S(70);

            AddLabel("Власна назва", x, y, 12, false, Theme.Sub);
            y += S(22);
            var name = new TextBox
            {
                Location = new Point(x, y), Width = w - 2 * x, Text = it.Prefs.CustomName ?? "",
                BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.UiFont(S(14))
            };
            Controls.Add(name);
            y += name.Height + S(18);

            AddLabel("Тип пристрою та іконка", x, y, 12, false, Theme.Sub);
            y += S(24);
            var grid = new IconGrid(s, w - 2 * x) { Selected = it.Prefs.Kind, AutoKind = it.AutoKind };
            var host = new Panel { Location = new Point(x, y), Size = new Size(w - 2 * x, Math.Min(grid.Height, S(480))), AutoScroll = grid.Height > S(480), BackColor = Theme.Bg };
            host.Controls.Add(grid);
            Controls.Add(host);
            y += host.Height + S(16);

            bool panelMode = app.Settings.TaskbarPanel;
            bool per = !panelMode && app.Settings.PerDeviceIcons;
            CheckBox inTray = null, prim = null, pin = null;
            if (panelMode) { inTray = AddCheck("Показувати цей пристрій на панелі завдань", !it.Prefs.TrayHidden, x, y); y += S(30); }
            else
            {
                if (per) { inTray = AddCheck("Показувати іконку цього пристрою в треї", !it.Prefs.TrayHidden, x, y); y += S(30); }
                pin = AddCheck(per ? "Тримати в треї, навіть коли пристрій не підключено" : "Окрема іконка цього пристрою в треї",
                    it.Prefs.PinToTray, x, y); y += S(30);
                if (!per) { prim = AddCheck("Показувати на спільній іконці трею", app.Settings.PrimaryId == it.Id, x, y); y += S(30); }
            }
            var low = AddCheck("Сповіщати, коли заряд низький", it.Prefs.NotifyLow, x, y); y += S(30);
            var hidden = AddCheck("Сховати пристрій зі списку", it.Prefs.Hidden, x, y); y += S(44);

            var ok = AddButton("Зберегти", true, w - x - S(130) * 2 - S(8), y, S(130));
            var cancel = AddButton("Скасувати", false, w - x - S(130), y, S(130));
            ClientSize = new Size(w, y + S(34) + S(18));
            AcceptButton = ok; CancelButton = cancel;

            preview.Paint += (o, e) =>
            {
                var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
                var k = grid.Selected == DeviceKind.Auto ? it.AutoKind : grid.Selected;
                var lc = Theme.LevelColor(it.Level, app.Settings.LowThreshold, it.Connected);
                using (var b = new SolidBrush(Color.FromArgb(40, lc))) g.FillEllipse(b, 1, 1, preview.Width - 2, preview.Height - 2);
                Theme.DrawDevice(g, Kinds.Get(k).Glyph, S(32), lc, new RectangleF(0, 0, preview.Width, preview.Height));
            };
            grid.SelectionChanged += (o, e) => preview.Invalidate();

            ok.Click += (o, e) =>
            {
                it.Prefs.CustomName = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim();
                it.Prefs.Kind = grid.Selected;
                if (inTray != null) it.Prefs.TrayHidden = !inTray.Checked;
                if (pin != null)
                {
                    it.Prefs.PinToTray = pin.Checked;
                    if (it.Prefs.PinToTray) it.Prefs.TrayHidden = false;
                }
                it.Prefs.NotifyLow = low.Checked;
                it.Prefs.Hidden = hidden.Checked;
                if (prim != null)
                {
                    if (prim.Checked) app.Settings.PrimaryId = it.Id;
                    else if (app.Settings.PrimaryId == it.Id) app.Settings.PrimaryId = null;
                }
                DialogResult = DialogResult.OK;
            };
            cancel.Click += (o, e) => DialogResult = DialogResult.Cancel;
        }
    }

    // ---------------------------------------------------------------------- app settings
    public sealed class SettingsForm : DarkForm
    {
        public SettingsForm(TrayApp app)
        {
            Text = "ChargeTray — налаштування";
            var st = app.Settings;
            int w = S(620), x = S(22), y = S(18), col = S(340), cw = S(258);

            AddLabel("Загальні", x, y, 16, true); y += S(34);
            var auto = AddCheck("Запускати разом з Windows", TrayApp.Autostart, x, y); y += S(30);
            var notif = AddCheck("Сповіщення про низький заряд", st.Notifications, x, y); y += S(30);
            var offline = AddCheck("Показувати відключені пристрої (останній заряд)", st.ShowOffline, x, y); y += S(30);
            var upd = AddCheck("Автоматично перевіряти оновлення", st.AutoUpdate, x, y); y += S(38);

            AddLabel("Поріг низького заряду, %", x, y + S(3), 14); var thr = AddNumber(st.LowThreshold, 5, 60, col, y, S(90)); y += S(38);
            AddLabel("Інтервал оновлення, секунд", x, y + S(3), 14); var intv = AddNumber(st.RefreshSeconds, 10, 900, col, y, S(90)); y += S(46);

            AddLabel("Панель завдань і трей", x, y, 16, true); y += S(34);
            AddLabel("Як показувати пристрої", x, y + S(3), 14);
            var mode = AddCombo(new[] { "Панель на панелі завдань", "Окрема іконка для кожного", "Одна спільна іконка" },
                st.TaskbarPanel ? 0 : st.PerDeviceIcons ? 1 : 2, col, y, cw); y += S(38);
            AddLabel("Вигляд панелі", x, y + S(3), 14);
            var panelStyle = AddCombo(new[] { "Кільця заряду", "Смужки заряду", "Лише кольоровий відсоток" }, (int)st.PanelStyle, col, y, cw); y += S(38);
            var withIcon = AddCheck("Разом із панеллю показувати значок у треї", st.TrayIconWithPanel, x, y); y += S(38);
            var styles = new[] { "Відсоток (число)", "Кільце з іконкою", "Іконка зі смужкою", "Іконка + число", "Іконка + число на плашці" };
            AddLabel("Стиль іконок пристроїв", x, y + S(3), 14); var pinStyle = AddCombo(styles, (int)st.PinnedStyle, col, y, cw); y += S(38);
            AddLabel("Стиль спільної іконки", x, y + S(3), 14); var mainStyle = AddCombo(styles, (int)st.MainStyle, col, y, cw); y += S(38);

            var devs = app.Items.ToList();
            var names = new List<string> { "Найнижчий заряд (авто)" };
            names.AddRange(devs.Select(d => d.Name));
            int selIdx = st.PrimaryId == null ? 0 : devs.FindIndex(d => d.Id == st.PrimaryId) + 1;
            AddLabel("Спільна іконка показує", x, y + S(3), 14); var prim = AddCombo(names, Math.Max(0, selIdx), col, y, cw); y += S(38);
            var colored = AddCheck("Кольорове число (зелений / жовтий / червоний)", st.ColoredTrayText, x, y); y += S(30);
            var keep = AddCheck("Не ховати іконки під стрілку ^ (показувати на панелі завдань)", st.KeepVisible, x, y); y += S(42);

            EventHandler sync = (o, e) =>
            {
                int md = mode.SelectedIndex;
                panelStyle.Enabled = md == 0; withIcon.Enabled = md == 0;
                pinStyle.Enabled = md == 1; mainStyle.Enabled = md != 1; prim.Enabled = md != 1;
            };
            mode.SelectedIndexChanged += sync;
            sync(null, EventArgs.Empty);

            int hiddenCount = st.Devices.Count(d => d.Hidden);
            var unhide = AddButton("Показати приховані пристрої (" + hiddenCount + ")", false, x, y, S(300));
            unhide.Enabled = hiddenCount > 0;
            unhide.Click += (o, e) => { foreach (var d in st.Devices) d.Hidden = false; unhide.Text = "Приховані пристрої повернуто"; unhide.Enabled = false; };
            y += S(46);

            AddLabel("Підказка: клікніть по картці пристрою, щоб змінити іконку, назву чи прибрати його з панелі. " +
                     "Правий клік по пристрою на панелі завдань відкриває його меню.",
                     x, y, 12.5f, false, Theme.Sub).MaximumSize = new Size(w - 2 * x, 0);
            y += S(52);

            AddLabel("ChargeTray " + AppInfo.VersionText, x, y + S(9), 13, false, Theme.Sub);
            var ok = AddButton("Зберегти", true, w - x - S(130) * 2 - S(8), y, S(130));
            var cancel = AddButton("Скасувати", false, w - x - S(130), y, S(130));
            ClientSize = new Size(w, y + S(34) + S(18));
            AcceptButton = ok; CancelButton = cancel;

            ok.Click += (o, e) =>
            {
                try { TrayApp.Autostart = auto.Checked; } catch { }
                st.Notifications = notif.Checked;
                st.AutoUpdate = upd.Checked;
                st.ShowOffline = offline.Checked;
                st.LowThreshold = (int)thr.Value;
                st.RefreshSeconds = (int)intv.Value;
                st.TaskbarPanel = mode.SelectedIndex == 0;
                if (mode.SelectedIndex > 0) st.PerDeviceIcons = mode.SelectedIndex == 1;
                st.PanelStyle = (PanelStyle)panelStyle.SelectedIndex;
                st.TrayIconWithPanel = withIcon.Checked;
                st.MainStyle = (TrayStyle)mainStyle.SelectedIndex;
                st.PinnedStyle = (TrayStyle)pinStyle.SelectedIndex;
                st.ColoredTrayText = colored.Checked;
                st.KeepVisible = keep.Checked;
                st.PrimaryId = prim.SelectedIndex <= 0 ? null : devs[prim.SelectedIndex - 1].Id;
                DialogResult = DialogResult.OK;
            };
            cancel.Click += (o, e) => DialogResult = DialogResult.Cancel;
        }
    }
}
