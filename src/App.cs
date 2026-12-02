using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ChargeTray
{
    /// <summary>What the UI shows for one device: scan result merged with user preferences.</summary>
    public sealed class ViewItem
    {
        public string Id, Name, Source;
        public int? Level;
        public bool Connected, Charging, Approximate, Pinned, Primary;
        public DeviceKind Kind, AutoKind;
        public DateTime? LastSeen;
        public double? HoursLeft;
        public DeviceSettings Prefs;
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            int diag = Array.FindIndex(args, a => a.Equals("--diag", StringComparison.OrdinalIgnoreCase));
            if (diag >= 0)
            {
                // ChargeTray.exe --diag report.txt : HID collections and what each module reads (no UI)
                string report;
                try
                {
                    var sb = new System.Text.StringBuilder(HidDevices.Diagnose());
                    sb.AppendLine("Full scan:");
                    foreach (var d in Scanner.Scan())
                        sb.AppendLine(string.Format("  {0} | {1} | {2}% {3}| {4}", d.Id, d.Name, d.Level, d.Charging ? "charging " : "", d.Source));
                    report = sb.ToString();
                }
                catch (Exception ex) { report = ex.ToString(); }
                System.IO.File.WriteAllText(diag + 1 < args.Length ? args[diag + 1] : "chargetray-diag.txt", report, System.Text.Encoding.UTF8);
                return;
            }
            Func<string, bool> has = name => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            bool demo = has("--demo");
            bool exitReq = has("--exit");

            // update / install / uninstall (no tray icon, no single-instance lock)
            int au = Array.FindIndex(args, a => a.Equals("--apply-update", StringComparison.OrdinalIgnoreCase));
            if (au >= 0 && au + 2 < args.Length)
            {
                int pid;
                int.TryParse(args[au + 2], out pid);
                Updater.Apply(args[au + 1], pid);
                return;
            }
            if (has("--uninstall") || has("--install") || (AppInfo.IsSetupFile && !demo && !exitReq))
            {
                try { Native.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (has("--uninstall")) Installer.Uninstall(has("--quiet"));
                else if (has("--quiet"))
                {
                    Installer.Install(!has("--no-autostart"), false);
                    System.Diagnostics.Process.Start(AppInfo.InstalledExe);
                }
                else Application.Run(new SetupForm());
                return;
            }

            bool created;
            using (var mutex = new Mutex(true, demo ? "ChargeTray.Demo" : Installer.MutexName, out created))
            {
                if (!created)
                {
                    // already running: ask that copy to open its window (or to quit with --exit)
                    if (!demo)
                    {
                        try { Native.AllowSetForegroundWindow(-1); } catch { }
                        TrayApp.Signal(exitReq ? TrayApp.ExitEventName : TrayApp.ShowEventName);
                    }
                    return;
                }
                if (exitReq) return;
                try { Native.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp(args, demo));
            }
        }
    }

    public sealed class TrayApp : ApplicationContext
    {
        public const string ShowEventName = "ChargeTray.Show", ExitEventName = "ChargeTray.Exit";
        const int MainUid = 1;

        public AppSettings Settings;
        public List<ViewItem> Items = new List<ViewItem>();
        public DateTime? LastScan;
        readonly NotifyIcon main;
        readonly Dictionary<string, NotifyIcon> deviceIcons = new Dictionary<string, NotifyIcon>();
        readonly Dictionary<string, bool> lowNotified = new Dictionary<string, bool>();
        readonly System.Windows.Forms.Timer timer, debounce, promoteTimer, holdTimer;
        System.Windows.Forms.Timer updateTimer;
        int promotePasses;
        bool holdMain;          // app icon shown only to carry a notification
        Action balloonAction;   // what a click on the current notification does
        UpdateInfo update;      // newer release found on GitHub
        string notifiedTag;
        readonly FlyoutForm flyout;
        readonly TaskbarPanel panel;
        int busy;
        readonly bool demo, noTray;
        bool exiting;
        string snapshotDir;

        public TrayApp(string[] args, bool demo)
        {
            this.demo = demo;
            int si = Array.FindIndex(args, a => a.Equals("--snapshot", StringComparison.OrdinalIgnoreCase));
            if (si >= 0 && si + 1 < args.Length) snapshotDir = args[si + 1];
            noTray = snapshotDir != null; // screenshots only: don't register tray icons with Windows
            Settings = demo ? new AppSettings { NoSave = true } : AppSettings.Load();

            flyout = new FlyoutForm(this);
            flyout.CreateControl();
            var h = flyout.Handle; // need a window for WM_DEVICECHANGE and Invoke

            main = NewIcon(MainUid);
            main.Text = "ChargeTray";
            main.Icon = IdleIcon();
            main.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) flyout.Toggle(); };
            main.ContextMenuStrip = BuildAppMenu(null);
            main.BalloonTipClicked += OnBalloonClicked;
            main.BalloonTipClosed += (s, e) => ReleaseHold();
            if (!noTray) main.Visible = true;
            holdTimer = new System.Windows.Forms.Timer { Interval = 30000 };
            holdTimer.Tick += (s, e) => ReleaseHold();

            if (!demo && !noTray)
            {
                panel = new TaskbarPanel(id => flyout.Toggle(), PanelMenu);
                panel.VisibleChanged += UpdateTray;
            }

            promoteTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            promoteTimer.Tick += (s, e) => { PromoteOwnIcons(); if (++promotePasses >= 3) promoteTimer.Stop(); };
            SchedulePromote();

            timer = new System.Windows.Forms.Timer { Interval = Settings.RefreshSeconds * 1000 };
            timer.Tick += (s, e) => RefreshAsync();
            timer.Start();
            debounce = new System.Windows.Forms.Timer { Interval = 2500 };
            debounce.Tick += (s, e) => { debounce.Stop(); RefreshAsync(); };

            SystemEvents.PowerModeChanged += OnPower;
            SystemEvents.UserPreferenceChanged += OnPrefs;
            if (!demo) { FixAutostartPath(); ListenForSignals(); }
            if (!demo && !noTray)
            {
                Installer.RefreshRegistration();
                updateTimer = new System.Windows.Forms.Timer { Interval = 20000 };
                updateTimer.Tick += (s, e) =>
                {
                    updateTimer.Interval = 6 * 3600 * 1000;
                    if (Settings.AutoUpdate) CheckForUpdates(false);
                };
                updateTimer.Start();
                if (args.Any(a => a.Equals("--updated", StringComparison.OrdinalIgnoreCase)))
                {
                    Updater.CleanupLater();
                    var once = new System.Windows.Forms.Timer { Interval = 4000 };
                    once.Tick += (s, e) =>
                    {
                        once.Stop(); once.Dispose();
                        Notify("ChargeTray оновлено", "Тепер у вас версія " + AppInfo.VersionText + ".", ToolTipIcon.Info, null);
                    };
                    once.Start();
                }
            }
            RefreshAsync();
        }

        // ------------------------------------------------------------------ notifications
        /// <summary>
        /// Shows a Windows notification. In panel mode there may be no tray icon to attach it to:
        /// then the app icon is shown just for the notification and hidden again afterwards.
        /// </summary>
        public void Notify(string title, string text, ToolTipIcon icon, Action click, string deviceId = null)
        {
            if (noTray || exiting) return;
            NotifyIcon n = null;
            if (deviceId != null && deviceIcons.TryGetValue(deviceId, out n) && !n.Visible) n = null;
            if (n == null) n = main.Visible ? main : deviceIcons.Values.FirstOrDefault(x => x.Visible);
            if (n == null)
            {
                n = main;
                holdMain = true;
                main.Visible = true;
                holdTimer.Stop(); holdTimer.Start();
            }
            balloonAction = click;
            n.ShowBalloonTip(10000, title, text, icon);
        }

        void OnBalloonClicked(object s, EventArgs e)
        {
            var a = balloonAction ?? (() => flyout.ShowFlyout());
            balloonAction = null;
            ReleaseHold();
            a();
        }

        void ReleaseHold()
        {
            holdTimer.Stop();
            if (!holdMain) return;
            holdMain = false;
            UpdateTray();
        }

        // ------------------------------------------------------------------ updates
        public void CheckForUpdates(bool manual)
        {
            if (demo) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                UpdateInfo u = null;
                Exception err = null;
                try { u = Updater.Check(); }
                catch (Exception ex) { err = ex; Scanner.Log("update check: " + ex.Message); }
                try { flyout.BeginInvoke((Action)(() => OnUpdateChecked(u, err, manual))); } catch { }
            });
        }

        void OnUpdateChecked(UpdateInfo u, Exception err, bool manual)
        {
            if (exiting) return;
            update = u;
            if (u == null)
            {
                if (manual)
                    MessageBox.Show(err != null ? "Не вдалося перевірити оновлення:\n" + err.Message
                                                : "У вас остання версія ChargeTray (" + AppInfo.VersionText + ").",
                        "ChargeTray", MessageBoxButtons.OK, err != null ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                return;
            }
            if (manual) { ShowUpdate(); return; }
            if (u.Tag == Settings.SkipVersion || u.Tag == notifiedTag) return;
            notifiedTag = u.Tag;
            Notify("Доступна нова версія ChargeTray " + u.VersionText, "Натисніть, щоб подивитися, що нового, і оновити.",
                ToolTipIcon.Info, ShowUpdate);
        }

        public void ShowUpdate()
        {
            if (update == null || exiting) return;
            flyout.HideFlyout();
            using (var f = new UpdateForm(update))
            {
                var r = f.ShowDialog();
                if (f.Skip) { Settings.SkipVersion = update.Tag; Settings.Save(); }
                if (r == DialogResult.OK) ExitApp();
            }
        }

        public static int IconSize { get { return SystemInformation.SmallIconSize.Width; } }

        Icon IdleIcon()
        {
            return TrayRenderer.Render(null, DeviceKind.Auto, TrayStyle.Percent, true, false, 20, false, IconSize);
        }

        void OnPower(object s, PowerModeChangedEventArgs e) { RequestRefresh(); }
        void OnPrefs(object s, UserPreferenceChangedEventArgs e)
        {
            Theme.Accent = Theme.ReadAccent();
            if (flyout.IsHandleCreated) flyout.BeginInvoke((Action)UpdateTray);
        }

        public void RequestRefresh()
        {
            if (!flyout.IsHandleCreated) return;
            flyout.BeginInvoke((Action)(() => { debounce.Stop(); debounce.Start(); }));
        }

        public void RefreshAsync()
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            flyout.SetBusy(true);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<DeviceInfo> found;
                try { found = demo ? DemoData() : Scanner.Scan(); }
                catch (Exception ex) { Scanner.Log("scan: " + ex); found = new List<DeviceInfo>(); }
                try { flyout.BeginInvoke((Action)(() => { Apply(found); Interlocked.Exchange(ref busy, 0); flyout.SetBusy(false); })); }
                catch { Interlocked.Exchange(ref busy, 0); }
            });
        }

        void Apply(List<DeviceInfo> found)
        {
            if (exiting) return;
            LastScan = DateTime.Now;
            foreach (var d in found)
            {
                var p = Settings.For(d.Id, true);
                p.LastName = d.Name;
                p.LastSource = d.Source;
                p.LastAutoKind = d.AutoKind;
                p.LastApprox = d.Approximate;
                if (d.Level.HasValue && (d.Connected || p.LastLevel < 0)) p.LastLevel = d.Level.Value;
                if (d.Connected) p.LastSeen = DateTime.Now;
                else if (d.LastSeen.HasValue && (!p.LastSeen.HasValue || d.LastSeen > p.LastSeen)) p.LastSeen = d.LastSeen;
            }
            Settings.Save();
            Rebuild(found);
        }

        List<DeviceInfo> lastFound = new List<DeviceInfo>();

        public void Rebuild(List<DeviceInfo> found = null)
        {
            if (exiting) return;
            if (found != null) lastFound = found;
            var list = new List<ViewItem>();
            var ids = new HashSet<string>();
            foreach (var d in lastFound)
            {
                ids.Add(d.Id);
                var p = Settings.For(d.Id, true);
                if (p.Hidden) continue;
                if (!d.Connected && !Settings.ShowOffline) continue;
                var vi = Make(p, d.Name, d.Source, d.Connected ? d.Level : (p.LastLevel >= 0 ? p.LastLevel : d.Level),
                    d.Connected, d.Charging, d.Approximate, d.AutoKind, d.Connected ? DateTime.Now : p.LastSeen);
                vi.HoursLeft = d.Connected ? d.HoursLeft : null;
                list.Add(vi);
            }
            if (Settings.ShowOffline)
                foreach (var p in Settings.Devices)
                    if (!ids.Contains(p.Id) && !p.Hidden && p.LastLevel >= 0 && !p.Id.StartsWith("sys:"))
                        list.Add(Make(p, p.LastName ?? p.Id, p.LastSource ?? "", p.LastLevel, false, false,
                            p.LastApprox, p.LastAutoKind, p.LastSeen));

            Items = list.OrderByDescending(i => i.Connected)
                        .ThenBy(i => i.Level ?? 101)
                        .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            UpdateTray();
            CheckLow();
            flyout.RefreshView();
            if (snapshotDir != null && found != null) Snapshot();
        }

        ViewItem Make(DeviceSettings p, string name, string src, int? level, bool conn, bool chg, bool approx,
                      DeviceKind auto, DateTime? last)
        {
            if (auto == DeviceKind.Auto) auto = DeviceKind.Bluetooth;
            return new ViewItem
            {
                Id = p.Id,
                Name = string.IsNullOrWhiteSpace(p.CustomName) ? name : p.CustomName,
                Source = src, Level = level, Connected = conn, Charging = chg, Approximate = approx,
                AutoKind = auto, Kind = p.Kind == DeviceKind.Auto ? auto : p.Kind,
                LastSeen = last, Pinned = p.PinToTray, Primary = Settings.PrimaryId == p.Id, Prefs = p
            };
        }

        void CheckLow()
        {
            foreach (var i in Items)
            {
                if (!i.Connected || !i.Level.HasValue) continue;
                bool was;
                lowNotified.TryGetValue(i.Id, out was);
                if (i.Level.Value <= Settings.LowThreshold && !i.Charging)
                {
                    if (!was && Settings.Notifications && i.Prefs.NotifyLow && !noTray)
                        Notify("Низький заряд: " + i.Name, "Залишилось " + i.Level.Value + "%. Час поставити на зарядку.",
                            ToolTipIcon.Warning, null, i.Id);
                    lowNotified[i.Id] = true;
                }
                else if (i.Level.Value > Settings.LowThreshold + 5 || i.Charging) lowNotified[i.Id] = false;
            }
        }

        // ------------------------------------------------------------------ tray icons
        static readonly FieldInfo IdField = typeof(NotifyIcon).GetField("id", BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>
        /// Windows remembers "show on the taskbar / hide under ^" per (exe path, icon id). WinForms numbers
        /// icons in creation order, so each icon gets a stable id of our own instead.
        /// </summary>
        static NotifyIcon NewIcon(int uid)
        {
            var n = new NotifyIcon();
            try { if (IdField != null) IdField.SetValue(n, uid); } catch { }
            return n;
        }

        int UidFor(DeviceSettings p)
        {
            if (p.TrayUid < 100)
            {
                int max = Settings.Devices.Count == 0 ? 0 : Settings.Devices.Max(d => d.TrayUid);
                p.TrayUid = Math.Max(demo ? 9000 : 100, max + 1);
                Settings.Save();
            }
            return p.TrayUid;
        }

        /// <summary>Which devices get their own icon in the notification area.</summary>
        List<ViewItem> TrayDevices()
        {
            return Settings.PerDeviceIcons
                ? Items.Where(i => (i.Connected && !i.Prefs.TrayHidden) || i.Pinned).ToList()
                : Items.Where(i => i.Pinned).ToList();
        }

        /// <summary>Devices on the taskbar panel, in a stable order (by type, then name).</summary>
        List<ViewItem> PanelDevices()
        {
            return Items.Where(i => i.Connected && i.Level.HasValue && !i.Prefs.TrayHidden)
                        .OrderBy(i => Array.FindIndex(Kinds.All, k => k.Kind == i.Kind))
                        .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        PanelItem ToPanelItem(ViewItem i)
        {
            string state = i.Charging ? "заряджається"
                : i.HoursLeft.HasValue ? "ще ≈" + Math.Round(i.HoursLeft.Value) + " год" : "підключено";
            return new PanelItem
            {
                Id = i.Id, Title = i.Name, Glyph = Kinds.Get(i.Kind).Glyph, Level = i.Level,
                Detail = Level(i) + " · " + state + (string.IsNullOrEmpty(i.Source) ? "" : " · " + i.Source),
                Charging = i.Charging, Approx = i.Approximate,
                Low = i.Level.HasValue && i.Level.Value <= Settings.LowThreshold,
                LevelColor = Theme.LevelColor(i.Level, Settings.LowThreshold, true)
            };
        }

        void PanelMenu(string id)
        {
            var it = id == null ? null : Items.FirstOrDefault(x => x.Id == id);
            var m = it != null ? BuildDeviceMenu(it, true) : BuildAppMenu(null);
            m.Closed += (s, e) => flyout.BeginInvoke((Action)(() => m.Dispose()));
            Native.SetForegroundWindow(flyout.Handle); // so the menu closes when clicking elsewhere
            m.Show(Cursor.Position);
        }

        public void UpdateTray()
        {
            if (exiting) return;
            int size = IconSize;
            var st = Settings;
            bool panelMode = st.TaskbarPanel && panel != null;
            var onPanel = panelMode ? PanelDevices() : new List<ViewItem>();
            if (panel != null) panel.Show(onPanel.Select(ToPanelItem).ToList(), st.PanelStyle);
            bool panelShown = panelMode && panel.Visible && onPanel.Count > 0;
            var show = panelMode ? new List<ViewItem>() : TrayDevices();

            // shared icon: in single mode; in per-device mode only while no device has an icon;
            // with the panel only while the panel is not on screen (or when asked to keep it)
            bool mainVisible = holdMain || (panelMode ? (!panelShown || st.TrayIconWithPanel) : (!st.PerDeviceIcons || show.Count == 0));
            if (mainVisible)
            {
                ViewItem prim = st.PerDeviceIcons && !panelMode ? null
                    : Items.FirstOrDefault(i => i.Id == st.PrimaryId)
                      ?? Items.Where(i => i.Connected && i.Level.HasValue).OrderBy(i => i.Level).FirstOrDefault();
                SetIcon(main, prim == null ? IdleIcon()
                    : TrayRenderer.Render(prim.Level, prim.Kind, st.MainStyle, prim.Connected, prim.Charging,
                        st.LowThreshold, st.ColoredTrayText, size));
                var conn = Items.Where(i => i.Connected).ToList();
                main.Text = conn.Count == 0 ? "ChargeTray — немає підключених пристроїв" : Tip(conn);
                if (!main.Visible && !noTray) { main.Visible = true; SchedulePromote(); }
            }
            else if (main.Visible) main.Visible = false;

            var want = new HashSet<string>(show.Select(i => i.Id));
            foreach (var id in deviceIcons.Keys.ToList())
                if (!want.Contains(id)) { deviceIcons[id].Visible = false; deviceIcons[id].Dispose(); deviceIcons.Remove(id); }

            bool added = false;
            foreach (var i in show)
            {
                NotifyIcon n;
                if (!deviceIcons.TryGetValue(i.Id, out n))
                {
                    n = NewIcon(UidFor(i.Prefs));
                    string id = i.Id;
                    n.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) flyout.Toggle(); };
                    n.BalloonTipClicked += OnBalloonClicked;
                    n.ContextMenuStrip = new ContextMenuStrip();
                    n.ContextMenuStrip.Opening += (s, e) =>
                    {
                        var cms = (ContextMenuStrip)s;
                        var it = Items.FirstOrDefault(x => x.Id == id);
                        var m = it == null ? BuildAppMenu(null) : BuildDeviceMenu(it, true);
                        cms.Items.Clear();
                        foreach (var x in m.Items.Cast<ToolStripItem>().ToList()) cms.Items.Add(x);
                        m.Dispose();
                        e.Cancel = false;
                    };
                    DarkMenu.Apply(n.ContextMenuStrip);
                    deviceIcons[id] = n;
                    added = true;
                }
                SetIcon(n, TrayRenderer.Render(i.Level, i.Kind, st.PinnedStyle, i.Connected, i.Charging,
                    st.LowThreshold, st.ColoredTrayText, size));
                n.Text = DeviceTip(i);
                if (!noTray) n.Visible = true;
            }
            if (added) SchedulePromote();
        }

        static void SetIcon(NotifyIcon n, Icon ic)
        {
            var old = n.Icon;
            n.Icon = ic;
            if (old != null) old.Dispose();
        }

        static string Level(ViewItem i)
        {
            return i.Level.HasValue ? (i.Approximate ? "≈" : "") + i.Level + "%" : "—";
        }

        static string DeviceTip(ViewItem i)
        {
            string state = i.Charging ? "заряджається" : i.Connected ? "підключено" : "не підключено";
            return Trim(Short(i.Name, 40) + "\n" + Level(i) + " · " + state);
        }

        static string Tip(List<ViewItem> items)
        {
            var parts = items.Select(i => Short(i.Name, 22) + ": " + Level(i) + (i.Charging ? " ⚡" : ""));
            return Trim(string.Join("\n", parts));
        }
        static string Short(string s, int max) { return s.Length > max ? s.Substring(0, max - 1) + "…" : s; }
        static string Trim(string s) { return s.Length > 63 ? s.Substring(0, 62) + "…" : s; }

        // ------------------------------------------------------------------ keep icons on the taskbar
        void SchedulePromote()
        {
            if (demo || noTray || !Settings.KeepVisible || promoteTimer == null) return;
            promotePasses = 0;
            promoteTimer.Stop();
            promoteTimer.Start();
        }

        /// <summary>
        /// Windows 11 puts new tray icons under the ^ arrow. For our own icons that the user has never
        /// decided about (no IsPromoted value yet), choose "show on the taskbar" — the same switch as
        /// Settings → Personalization → Taskbar → Other system tray icons. A choice the user already
        /// made there (IsPromoted = 0) is left alone.
        /// </summary>
        void PromoteOwnIcons()
        {
            var uids = new HashSet<long> { MainUid };
            foreach (var p in Settings.Devices) if (p.TrayUid > 0) uids.Add(p.TrayUid);
            string exe;
            try { exe = Path.GetFullPath(Application.ExecutablePath); } catch { return; }
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings"))
                {
                    if (root == null) return;
                    foreach (var name in root.GetSubKeyNames())
                    {
                        using (var k = root.OpenSubKey(name, true))
                        {
                            if (k == null || k.GetValue("IsPromoted") != null) continue;
                            if (!SamePath(k.GetValue("ExecutablePath") as string, exe)) continue;
                            object u = k.GetValue("UID");
                            long uid = u is int ? (long)(uint)(int)u : u is long ? (long)u : -1L;
                            if (!uids.Contains(uid)) continue;
                            k.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                        }
                    }
                }
            }
            catch (Exception ex) { Scanner.Log("promote: " + ex.Message); }
        }

        static bool SamePath(string stored, string exe)
        {
            if (string.IsNullOrEmpty(stored)) return false;
            if (stored.StartsWith("{"))
            {
                // Program Files paths are stored as {known-folder-guid}\rest
                int end = stored.IndexOf('}');
                if (end < 0) return false;
                string guid = stored.Substring(1, end - 1).ToUpperInvariant(), rest = stored.Substring(end + 1);
                string folder = null;
                if (guid == "6D809377-6AF0-444B-8957-A3773F02200E") folder = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                else if (guid == "7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E") folder = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (folder == null) return false;
                stored = folder.TrimEnd('\\') + rest;
            }
            return string.Equals(stored, exe, StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------------ single instance
        public static void Signal(string name)
        {
            try { using (var e = EventWaitHandle.OpenExisting(name)) e.Set(); } catch { }
        }

        void ListenForSignals()
        {
            EventWaitHandle show, exit;
            try
            {
                show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                exit = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
            }
            catch { return; }
            var t = new Thread(() =>
            {
                while (true)
                {
                    int i = WaitHandle.WaitAny(new WaitHandle[] { show, exit });
                    try
                    {
                        if (i == 0) flyout.BeginInvoke((Action)(() => flyout.ShowFlyout(TrayCorner())));
                        else { flyout.BeginInvoke((Action)ExitApp); return; }
                    }
                    catch { return; }
                }
            }) { IsBackground = true, Name = "ChargeTray signals" };
            t.Start();
        }

        static Point TrayCorner()
        {
            var scr = Screen.PrimaryScreen;
            return new Point(scr.WorkingArea.Right - 2, scr.Bounds.Bottom - 2);
        }

        // ------------------------------------------------------------------ menus
        public ContextMenuStrip BuildAppMenu(ContextMenuStrip into)
        {
            var m = into ?? new ContextMenuStrip();
            m.Items.Clear();
            m.Items.Add(DarkMenu.Item("Відкрити", (char)0xE8A7, (s, e) => flyout.ShowFlyout()));
            m.Items.Add(DarkMenu.Item("Оновити зараз", (char)0xE72C, (s, e) => RefreshAsync()));
            Func<string> updText = () => update != null ? "Встановити версію " + update.VersionText + "…" : "Перевірити оновлення програми";
            var upd = DarkMenu.Item(updText(), (char)0xE896, (s, e) => { if (update != null) ShowUpdate(); else CheckForUpdates(true); });
            if (!demo) m.Items.Add(upd);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(DarkMenu.Item("Налаштування…", (char)0xE713, (s, e) => OpenSettings()));
            var auto = DarkMenu.Item("Запускати разом з Windows", (char)0, (s, e) => { Autostart = !Autostart; });
            auto.Checked = Autostart;
            m.Items.Add(auto);
            m.Items.Add(DarkMenu.Item("Параметри Bluetooth", (char)0xE702, (s, e) => OpenBtSettings()));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(DarkMenu.Item("Вихід", (char)0xE7E8, (s, e) => ExitApp()));
            if (into == null)
            {
                DarkMenu.Apply(m);
                m.Opening += (s, e) => { auto.Checked = Autostart; upd.Text = updText(); };
            }
            return m;
        }

        public ContextMenuStrip BuildDeviceMenu(ViewItem it, bool withApp)
        {
            var m = new ContextMenuStrip();
            var head = new ToolStripLabel(it.Name + "  ·  " + Level(it)) { Font = Theme.UiFont(13, true), Padding = new Padding(0, 4, 0, 4) };
            m.Items.Add(head);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(DarkMenu.Item("Налаштувати пристрій…", (char)0xE70F, (s, e) => EditDevice(it)));

            var kinds = DarkMenu.DeviceItem("Тип / іконка", Kinds.Get(it.Kind).Glyph, null);
            var autoK = DarkMenu.Item("Автоматично (" + Kinds.Get(it.AutoKind).Label + ")", (char)0xE9F5, (s, e) => SetKind(it, DeviceKind.Auto));
            autoK.Checked = it.Prefs.Kind == DeviceKind.Auto;
            kinds.DropDownItems.Add(autoK);
            kinds.DropDownItems.Add(new ToolStripSeparator());
            foreach (var k in Kinds.All)
            {
                var kk = k.Kind;
                var ki = DarkMenu.DeviceItem(k.Label, k.Glyph, (s, e) => SetKind(it, kk));
                ki.Checked = it.Prefs.Kind == kk;
                kinds.DropDownItems.Add(ki);
            }
            m.Items.Add(kinds);

            if (Settings.TaskbarPanel && panel != null)
            {
                var onPanel = DarkMenu.Item("Показувати на панелі", (char)0xE718, (s, e) =>
                {
                    it.Prefs.TrayHidden = !it.Prefs.TrayHidden;
                    SaveAndRebuild();
                });
                onPanel.Checked = !it.Prefs.TrayHidden;
                m.Items.Add(onPanel);
            }
            else if (Settings.PerDeviceIcons)
            {
                var inTray = DarkMenu.Item("Іконка в треї", (char)0xE718, (s, e) =>
                {
                    it.Prefs.TrayHidden = !it.Prefs.TrayHidden;
                    if (it.Prefs.TrayHidden) it.Prefs.PinToTray = false;
                    SaveAndRebuild();
                });
                inTray.Checked = !it.Prefs.TrayHidden;
                m.Items.Add(inTray);
                var always = DarkMenu.Item("Тримати в треї, навіть коли відключено", (char)0xE840, (s, e) =>
                {
                    it.Prefs.PinToTray = !it.Prefs.PinToTray;
                    if (it.Prefs.PinToTray) it.Prefs.TrayHidden = false;
                    SaveAndRebuild();
                });
                always.Checked = it.Pinned;
                m.Items.Add(always);
            }
            else
            {
                var pin = DarkMenu.Item("Окрема іконка в треї", (char)0xE718, (s, e) => { it.Prefs.PinToTray = !it.Prefs.PinToTray; SaveAndRebuild(); });
                pin.Checked = it.Pinned;
                m.Items.Add(pin);
                var prim = DarkMenu.Item("Показувати на спільній іконці", (char)0xE734, (s, e) =>
                {
                    Settings.PrimaryId = Settings.PrimaryId == it.Id ? null : it.Id;
                    SaveAndRebuild();
                });
                prim.Checked = it.Primary;
                m.Items.Add(prim);
            }
            var low = DarkMenu.Item("Сповіщати про низький заряд", (char)0xEA8F, (s, e) => { it.Prefs.NotifyLow = !it.Prefs.NotifyLow; SaveAndRebuild(); });
            low.Checked = it.Prefs.NotifyLow;
            m.Items.Add(low);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(DarkMenu.Item("Сховати пристрій", (char)0xED1A, (s, e) => { it.Prefs.Hidden = true; SaveAndRebuild(); }));
            if (!it.Connected)
                m.Items.Add(DarkMenu.Item("Забути (прибрати зі списку)", (char)0xE74D, (s, e) =>
                {
                    Settings.Devices.Remove(it.Prefs);
                    lastFound.RemoveAll(d => d.Id == it.Id);
                    SaveAndRebuild();
                }));
            if (withApp)
            {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add(DarkMenu.Item("Відкрити", (char)0xE8A7, (s, e) => flyout.ShowFlyout()));
                m.Items.Add(DarkMenu.Item("Налаштування…", (char)0xE713, (s, e) => OpenSettings()));
                m.Items.Add(DarkMenu.Item("Вихід", (char)0xE7E8, (s, e) => ExitApp()));
            }
            DarkMenu.Apply(m);
            return m;
        }

        void SetKind(ViewItem it, DeviceKind k) { it.Prefs.Kind = k; SaveAndRebuild(); }

        public void SaveAndRebuild() { Settings.Save(); Rebuild(); }

        public void EditDevice(ViewItem it)
        {
            flyout.HideFlyout();
            using (var dlg = new DeviceDialog(this, it))
                if (dlg.ShowDialog() == DialogResult.OK) SaveAndRebuild();
        }

        public void OpenSettings()
        {
            flyout.HideFlyout();
            using (var dlg = new SettingsForm(this))
            {
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    timer.Interval = Math.Max(5, Settings.RefreshSeconds) * 1000;
                    SaveAndRebuild();
                    SchedulePromote();
                }
            }
        }

        public static void OpenBtSettings()
        {
            try { System.Diagnostics.Process.Start("ms-settings:bluetooth"); } catch { }
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static bool Autostart
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue("ChargeTray") != null;
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue("ChargeTray", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("ChargeTray", false);
                }
            }
        }

        /// <summary>If the exe was moved, point the autostart entry at the new location.</summary>
        static void FixAutostartPath()
        {
            // a portable copy must not take autostart over from the installed one
            if (Installer.IsInstalled && !AppInfo.IsInstalledCopy) return;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    var v = k == null ? null : k.GetValue("ChargeTray") as string;
                    string want = "\"" + Application.ExecutablePath + "\"";
                    if (v != null && !string.Equals(v, want, StringComparison.OrdinalIgnoreCase)) k.SetValue("ChargeTray", want);
                }
            }
            catch { }
        }

        public void ExitApp()
        {
            if (exiting) return;
            exiting = true;
            timer.Stop(); debounce.Stop(); promoteTimer.Stop(); holdTimer.Stop();
            if (updateTimer != null) updateTimer.Stop();
            SystemEvents.PowerModeChanged -= OnPower;
            SystemEvents.UserPreferenceChanged -= OnPrefs;
            main.Visible = false; main.Dispose();
            if (panel != null) panel.Close();
            foreach (var n in deviceIcons.Values) { n.Visible = false; n.Dispose(); }
            deviceIcons.Clear();
            Settings.Save();
            ExitThread();
        }

        // ------------------------------------------------------------------ screenshots (--demo --snapshot <dir>)
        void Snapshot()
        {
            string dir = snapshotDir; snapshotDir = null;
            Directory.CreateDirectory(dir);
            flyout.ShowFlyout();
            var t = new System.Windows.Forms.Timer { Interval = 700 };
            t.Tick += (s, e) =>
            {
                t.Stop();
                using (var bmp = new Bitmap(flyout.Width, flyout.Height))
                {
                    flyout.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    bmp.Save(Path.Combine(dir, "flyout.png"));
                }
                SaveTraySheet(Path.Combine(dir, "tray.png"));
                SaveTaskbarMock(Path.Combine(dir, "taskbar.png"));
                SavePanelSheet(Path.Combine(dir, "panel.png"));
                var it0 = Items.FirstOrDefault();
                if (it0 != null)
                    using (var dlg = new DeviceDialog(this, it0))
                    {
                        dlg.Shown += (a, b) =>
                        {
                            Application.DoEvents();
                            using (var bmp = new Bitmap(dlg.Width, dlg.Height))
                            { dlg.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height)); bmp.Save(Path.Combine(dir, "device.png")); }
                            dlg.Close();
                        };
                        dlg.ShowDialog();
                    }
                using (var dlg = new SettingsForm(this))
                {
                    dlg.Shown += (a, b) =>
                    {
                        Application.DoEvents();
                        using (var bmp = new Bitmap(dlg.Width, dlg.Height))
                        { dlg.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height)); bmp.Save(Path.Combine(dir, "settings.png")); }
                        dlg.Close();
                    };
                    dlg.ShowDialog();
                }
                SnapForm(new SetupForm(), Path.Combine(dir, "setup.png"));
                SnapForm(new UpdateForm(new UpdateInfo
                {
                    Version = new Version(AppInfo.Version.Major, AppInfo.Version.Minor, AppInfo.Version.Build + 1),
                    Notes = "## Що нового\n- Панель на панелі завдань показує час роботи гарнітури\n- **Виправлено**: іконки після зміни теми\n- Підтримка нових донглів HATOR"
                }), Path.Combine(dir, "update.png"));
                ExitApp();
            };
            t.Start();
        }

        static void SnapForm(Form dlg, string file)
        {
            using (dlg)
            {
                dlg.Shown += (a, b) =>
                {
                    Application.DoEvents();
                    using (var bmp = new Bitmap(dlg.Width, dlg.Height))
                    { dlg.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height)); bmp.Save(file); }
                    dlg.Close();
                };
                dlg.ShowDialog();
            }
        }

        /// <summary>Every device × every style at 16/24/32 px, the 16 px ones also magnified ×4.</summary>
        void SaveTraySheet(string file)
        {
            int[] sizes = { 16, 24, 32 };
            int styles = 5, cell = 40, rows = Math.Max(1, Items.Count);
            int w = sizes.Length * styles * cell + styles * 70, h = rows * 70;
            using (var bmp = new Bitmap(w, h))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(28, 28, 28));
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                for (int r = 0; r < Items.Count; r++)
                {
                    var i = Items[r];
                    int x = 0;
                    for (int st = 0; st < styles; st++)
                    {
                        foreach (int sz in sizes)
                        {
                            using (var ic = TrayRenderer.Render(i.Level, i.Kind, (TrayStyle)st, i.Connected, i.Charging, Settings.LowThreshold, false, sz))
                                g.DrawIcon(ic, new Rectangle(x + 4, r * 70 + 4, sz, sz));
                            x += cell;
                        }
                        using (var ic = TrayRenderer.Render(i.Level, i.Kind, (TrayStyle)st, i.Connected, i.Charging, Settings.LowThreshold, false, 16))
                        using (var small = ic.ToBitmap())
                            g.DrawImage(small, new Rectangle(x + 2, r * 70 + 2, 64, 64));
                        x += 70;
                    }
                }
                bmp.Save(file);
            }
        }

        /// <summary>A strip that looks like the Windows 11 tray at 100 % scale, for a realistic preview.</summary>
        void SaveTaskbarMock(string file)
        {
            var show = TrayDevices();
            int n = Math.Max(1, show.Count);
            using (var bmp = new Bitmap(40 + n * 24 + 90, 48))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(32, 32, 44));
                int x = 16;
                foreach (var i in show)
                {
                    using (var ic = TrayRenderer.Render(i.Level, i.Kind, Settings.PinnedStyle, i.Connected, i.Charging, Settings.LowThreshold, false, 16))
                        g.DrawIcon(ic, new Rectangle(x, 16, 16, 16));
                    x += 24;
                }
                if (show.Count == 0)
                    using (var ic = IdleIcon()) { g.DrawIcon(ic, new Rectangle(x, 16, 16, 16)); x += 24; }
                using (var f = new Font("Segoe UI", 9f)) using (var b = new SolidBrush(Color.White))
                    g.DrawString("9:44:49", f, b, x + 12, 15);
                bmp.Save(file);
            }
        }

        /// <summary>The taskbar panel in every style, dark and light taskbar, hover on the second device.</summary>
        void SavePanelSheet(string file)
        {
            var items = PanelDevices().Select(ToPanelItem).ToList();
            if (items.Count == 0) return;
            var bmps = new List<Bitmap>();
            foreach (bool light in new[] { false, true })
                foreach (PanelStyle st in Enum.GetValues(typeof(PanelStyle)))
                {
                    PanelRenderer.Layout lay;
                    bmps.Add(PanelRenderer.Render(items, st, 1f, 48, false, light, st == PanelStyle.Rings ? 1 : -1, Theme.DeviceFamily, out lay));
                }
            Size tipSize;
            var tip = PanelRenderer.RenderTip(items[Math.Min(1, items.Count - 1)], 1f, out tipSize);
            int w = bmps.Max(b => b.Width) + 40, h = bmps.Count * 56 + tip.Height + 30;
            using (var bmp = new Bitmap(Math.Max(w, tip.Width + 40), h))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(24, 24, 24));
                for (int i = 0; i < bmps.Count; i++)
                {
                    bool light = i >= bmps.Count / 2;
                    using (var b = new SolidBrush(light ? Color.FromArgb(238, 238, 238) : Color.FromArgb(32, 32, 36)))
                        g.FillRectangle(b, 0, 8 + i * 56, bmp.Width, 48);
                    g.DrawImage(bmps[i], 20, 8 + i * 56);
                    bmps[i].Dispose();
                }
                g.DrawImage(tip, 20, bmps.Count * 56 + 16);
                tip.Dispose();
                bmp.Save(file);
            }
        }

        static List<DeviceInfo> DemoData()
        {
            Thread.Sleep(300);
            return new List<DeviceInfo>
            {
                new DeviceInfo { Id = "demo:1", Name = "Galaxy Buds+", Source = "Bluetooth", Level = 80, Connected = true, AutoKind = DeviceKind.Earbuds },
                new DeviceInfo { Id = "demo:2", Name = "JBL Charge 5", Source = "Bluetooth", Level = 45, Connected = true, AutoKind = DeviceKind.Speaker },
                new DeviceInfo { Id = "demo:3", Name = "MX Master 3S", Source = "Bluetooth LE", Level = 12, Connected = true, AutoKind = DeviceKind.Mouse },
                new DeviceInfo { Id = "demo:4", Name = "Xbox-контролер 1", Source = "Xbox", Level = 65, Approximate = true, Connected = true, AutoKind = DeviceKind.Gamepad },
                new DeviceInfo { Id = "demo:5", Name = "Батарея ноутбука", Source = "Система", Level = 100, Connected = true, Charging = true, AutoKind = DeviceKind.Laptop },
                new DeviceInfo { Id = "demo:6", Name = "Galaxy Watch7", Source = "Bluetooth LE", Level = 34, Connected = false, FromCache = true, AutoKind = DeviceKind.Watch, LastSeen = DateTime.Now.AddHours(-3) },
            };
        }
    }
}
