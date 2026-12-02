using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ChargeTray
{
    public static class AppInfo
    {
        public const string Repo = "xGRAZx/ChargeTray";
        public const string SetupAsset = "ChargeTray-Setup.exe";
        public static readonly Version Version = Normalize(Assembly.GetExecutingAssembly().GetName().Version);
        public static string VersionText { get { return Text(Version); } }

        public static Version Normalize(Version v) { return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); }
        public static string Text(Version v) { return v.Major + "." + v.Minor + "." + Math.Max(0, v.Build); }

        /// <summary>Per-user install, no administrator rights needed.</summary>
        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ChargeTray"); }
        }
        public static string InstalledExe { get { return Path.Combine(InstallDir, "ChargeTray.exe"); } }
        public static string ExePath { get { return Path.GetFullPath(Application.ExecutablePath); } }
        public static bool IsInstalledCopy { get { return string.Equals(ExePath, InstalledExe, StringComparison.OrdinalIgnoreCase); } }

        /// <summary>The release file is named ChargeTray-Setup.exe: started under that name it installs itself.</summary>
        public static bool IsSetupFile
        {
            get { return Path.GetFileName(ExePath).IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0; }
        }
    }

    public static class Installer
    {
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ChargeTray";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string MutexName = "ChargeTray.SingleInstance";

        static string StartMenuLnk
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "ChargeTray.lnk"); }
        }
        public static string DesktopLnk
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "ChargeTray.lnk"); }
        }

        public static bool IsInstalled { get { return File.Exists(AppInfo.InstalledExe); } }

        public static Version InstalledVersion()
        {
            try
            {
                if (!IsInstalled) return null;
                var fv = FileVersionInfo.GetVersionInfo(AppInfo.InstalledExe);
                return new Version(fv.FileMajorPart, fv.FileMinorPart, fv.FileBuildPart);
            }
            catch { return null; }
        }

        /// <summary>Asks a running copy (from any folder) to quit and waits until it has.</summary>
        public static void StopRunning()
        {
            Mutex m;
            if (!Mutex.TryOpenExisting(MutexName, out m)) return;
            m.Dispose();
            TrayApp.Signal(TrayApp.ExitEventName);
            for (int i = 0; i < 60; i++)
            {
                Thread.Sleep(250);
                if (!Mutex.TryOpenExisting(MutexName, out m)) { Thread.Sleep(300); return; }
                m.Dispose();
            }
        }

        /// <summary>File.Copy that waits while the target exe is still locked by a process that is quitting.</summary>
        public static void CopyWithRetry(string src, string dst)
        {
            for (int i = 0; ; i++)
            {
                try { File.Copy(src, dst, true); return; }
                catch (IOException) { if (i >= 40) throw; }
                catch (UnauthorizedAccessException) { if (i >= 40) throw; }
                Thread.Sleep(250);
            }
        }

        public static void Install(bool autostart, bool desktop)
        {
            StopRunning();
            Directory.CreateDirectory(AppInfo.InstallDir);
            if (!AppInfo.IsInstalledCopy) CopyWithRetry(AppInfo.ExePath, AppInfo.InstalledExe);
            Shortcut(StartMenuLnk, AppInfo.InstalledExe);
            if (desktop) Shortcut(DesktopLnk, AppInfo.InstalledExe); else TryDelete(DesktopLnk);
            SetAutostart(autostart ? AppInfo.InstalledExe : null);
            Register();
        }

        public static void SetAutostart(string exe)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (exe != null) k.SetValue("ChargeTray", "\"" + exe + "\"");
                else k.DeleteValue("ChargeTray", false);
            }
        }

        /// <summary>The entry in Settings → Apps (version, icon, uninstall command).</summary>
        static void Register()
        {
            string exe = AppInfo.InstalledExe;
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "ChargeTray");
                k.SetValue("DisplayVersion", AppInfo.VersionText);
                k.SetValue("Publisher", "xGRAZx");
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", AppInfo.InstallDir);
                k.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                k.SetValue("QuietUninstallString", "\"" + exe + "\" --uninstall --quiet");
                k.SetValue("URLInfoAbout", "https://github.com/" + AppInfo.Repo);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                try { k.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord); } catch { }
                if (k.GetValue("InstallDate") == null) k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            }
        }

        /// <summary>After an update the installed copy refreshes the version shown in Settings → Apps.</summary>
        public static void RefreshRegistration()
        {
            try
            {
                if (!AppInfo.IsInstalledCopy) return;
                using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                    if (k != null && (k.GetValue("DisplayVersion") as string) == AppInfo.VersionText) return;
                Register();
            }
            catch (Exception ex) { Scanner.Log("register: " + ex.Message); }
        }

        public static void Uninstall(bool quiet)
        {
            if (!quiet && MessageBox.Show("Видалити ChargeTray з цього комп'ютера?", "ChargeTray",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            StopRunning();
            TryDelete(StartMenuLnk);
            TryDelete(DesktopLnk);
            try { SetAutostart(null); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            if (!quiet && Directory.Exists(AppSettings.Folder) &&
                MessageBox.Show("Також видалити налаштування ChargeTray (назви та іконки пристроїв, останній заряд)?", "ChargeTray",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                try { Directory.Delete(AppSettings.Folder, true); } catch { }
            // a running exe cannot delete itself: a hidden cmd removes the folder a moment after we quit
            if (Directory.Exists(AppInfo.InstallDir))
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe",
                        "/c ping 127.0.0.1 -n 3 >nul & rd /s /q \"" + AppInfo.InstallDir + "\"")
                    { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
                }
                catch { }
            if (!quiet) MessageBox.Show("ChargeTray видалено.", "ChargeTray", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

        static void Shortcut(string lnk, string target)
        {
            object sh = null, l = null;
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                sh = Activator.CreateInstance(t);
                l = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                var lt = l.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, l, new object[] { target });
                lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, l, new object[] { Path.GetDirectoryName(target) });
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, l, new object[] { "Заряд пристроїв на панелі завдань" });
                lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, l, new object[] { target + ",0" });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, l, null);
            }
            catch (Exception ex) { Scanner.Log("shortcut: " + ex.Message); }
            finally
            {
                if (l != null) Marshal.FinalReleaseComObject(l);
                if (sh != null) Marshal.FinalReleaseComObject(sh);
            }
        }
    }

    /// <summary>The window shown when ChargeTray-Setup.exe is started.</summary>
    public sealed class SetupForm : DarkForm
    {
        public SetupForm()
        {
            Text = "Встановлення ChargeTray";
            int w = S(500), x = S(26), y = S(24), logo = S(60);
            var inst = Installer.InstalledVersion();
            var cur = AppInfo.Version;

            var pic = new PictureBox
            {
                Image = Theme.DeviceBitmap(Mi.Battery, logo, Theme.Accent), Location = new Point(x - S(6), y),
                Size = new Size(logo, logo), BackColor = Color.Transparent
            };
            Controls.Add(pic);
            AddLabel("ChargeTray", x + logo + S(8), y + S(2), 24, true);
            string sub = inst == null ? "Версія " + AppInfo.VersionText
                : inst < cur ? "Оновлення " + AppInfo.Text(inst) + " → " + AppInfo.VersionText
                : "Версія " + AppInfo.VersionText + " (уже встановлена)";
            AddLabel(sub, x + logo + S(10), y + S(40), 14, false, Theme.Sub);
            y += logo + S(24);

            AddLabel("Заряд навушників, мишок, клавіатур, геймпадів та інших пристроїв — на одній панельці біля годинника.",
                x, y, 14).MaximumSize = new Size(w - 2 * x, 0);
            y += S(56);
            var auto = AddCheck("Запускати разом з Windows", inst == null || TrayApp.Autostart, x, y); y += S(30);
            var desk = AddCheck("Ярлик на робочому столі", File.Exists(Installer.DesktopLnk), x, y); y += S(40);
            AddLabel("Встановлюється лише для вас, без прав адміністратора. Оновлення програма пропонує сама. " +
                     "Видалити — Параметри → Програми → ChargeTray.", x, y, 12.5f, false, Theme.Sub).MaximumSize = new Size(w - 2 * x, 0);
            y += S(56);

            var status = AddLabel("", x, y + S(8), 13.5f, false, Theme.Sub);
            var ok = AddButton(inst == null ? "Встановити" : inst < cur ? "Оновити" : "Перевстановити", true, w - x - S(140) * 2 - S(8), y, S(140));
            var cancel = AddButton("Скасувати", false, w - x - S(140), y, S(140));
            ClientSize = new Size(w, y + S(36) + S(22));
            AcceptButton = ok; CancelButton = cancel;

            ok.Click += (o, e) =>
            {
                ok.Enabled = cancel.Enabled = false;
                status.Text = "Встановлення…";
                Refresh();
                try
                {
                    Installer.Install(auto.Checked, desk.Checked);
                    Process.Start(AppInfo.InstalledExe);
                    Close();
                }
                catch (Exception ex)
                {
                    status.Text = "";
                    MessageBox.Show(this, "Не вдалося встановити ChargeTray:\n" + ex.Message, "ChargeTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    ok.Enabled = cancel.Enabled = true;
                }
            };
            cancel.Click += (o, e) => Close();
        }
    }
}
