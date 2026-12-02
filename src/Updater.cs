using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ChargeTray
{
    public sealed class UpdateInfo
    {
        public Version Version;
        public string Tag, Notes, Url, Page, Sha256;
        public long Size;
        public string VersionText { get { return AppInfo.Text(Version); } }
    }

    /// <summary>
    /// Updates from the latest GitHub release: the release carries ChargeTray-Setup.exe, which is downloaded,
    /// checked (size, SHA-256 from GitHub, product name) and started with --apply-update. That process waits
    /// for this one to quit, copies itself over our exe and starts it again.
    /// </summary>
    public static class Updater
    {
        static string TempDir { get { return Path.Combine(Path.GetTempPath(), "ChargeTray-update"); } }

        static HttpWebRequest Request(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "ChargeTray/" + AppInfo.VersionText;
            req.Timeout = 20000;
            req.ReadWriteTimeout = 30000;
            return req;
        }

        /// <summary>The latest release if it is newer than this build, otherwise null. Throws on network errors.</summary>
        public static UpdateInfo Check()
        {
            var req = Request("https://api.github.com/repos/" + AppInfo.Repo + "/releases/latest");
            req.Accept = "application/vnd.github+json";
            string json;
            try
            {
                using (var r = req.GetResponse())
                using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    json = sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                var hr = ex.Response as HttpWebResponse;
                if (hr != null && hr.StatusCode == HttpStatusCode.NotFound) return null; // no release yet
                throw;
            }
            var d = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (d == null) return null;
            string tag = Str(d, "tag_name");
            Version v;
            if (tag == null || !Version.TryParse(tag.TrimStart('v', 'V'), out v)) return null;
            v = AppInfo.Normalize(v);
            if (v <= AppInfo.Version) return null;

            Dictionary<string, object> asset = null;
            var assets = d.ContainsKey("assets") ? d["assets"] as IEnumerable : null;
            if (assets != null)
                foreach (object o in assets)
                {
                    var a = o as Dictionary<string, object>;
                    string name = Str(a, "name") ?? "";
                    if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    if (asset == null || name.Equals(AppInfo.SetupAsset, StringComparison.OrdinalIgnoreCase)) asset = a;
                }
            if (asset == null) return null;
            string digest = Str(asset, "digest");
            long size = 0;
            try { size = Convert.ToInt64(asset["size"]); } catch { }
            return new UpdateInfo
            {
                Version = v, Tag = tag, Notes = Str(d, "body") ?? "", Page = Str(d, "html_url"),
                Url = Str(asset, "browser_download_url"), Size = size,
                Sha256 = digest != null && digest.StartsWith("sha256:") ? digest.Substring(7).ToLowerInvariant() : null
            };
        }

        public static string Download(UpdateInfo u, Action<int> progress)
        {
            Directory.CreateDirectory(TempDir);
            string file = Path.Combine(TempDir, AppInfo.SetupAsset);
            using (var r = Request(u.Url).GetResponse())
            using (var s = r.GetResponseStream())
            using (var f = File.Create(file))
            {
                long total = r.ContentLength > 0 ? r.ContentLength : u.Size, got = 0;
                var buf = new byte[81920];
                int n, last = -1;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    f.Write(buf, 0, n);
                    got += n;
                    int p = total > 0 ? (int)Math.Min(100, got * 100 / total) : 0;
                    if (p != last) { last = p; progress(p); }
                }
            }
            long len = new FileInfo(file).Length;
            if (u.Size > 0 && len != u.Size) throw new InvalidDataException("файл завантажився не повністю");
            if (u.Sha256 != null)
            {
                string hash;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(file))
                    hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                if (hash != u.Sha256) throw new InvalidDataException("контрольна сума не збігається");
            }
            if (FileVersionInfo.GetVersionInfo(file).ProductName != "ChargeTray")
                throw new InvalidDataException("завантажений файл не є ChargeTray");
            return file;
        }

        /// <summary>Starts the downloaded build; it replaces our exe once this process has exited.</summary>
        public static void Launch(string file)
        {
            Process.Start(new ProcessStartInfo(file,
                "--apply-update \"" + AppInfo.ExePath + "\" " + Process.GetCurrentProcess().Id) { UseShellExecute = false });
        }

        /// <summary>Runs in the downloaded build (ChargeTray.exe --apply-update target pid).</summary>
        public static void Apply(string target, int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) p.WaitForExit(20000); } catch { }
            Installer.StopRunning();
            try
            {
                Installer.CopyWithRetry(AppInfo.ExePath, target);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не вдалося оновити ChargeTray:\n" + ex.Message, "ChargeTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            try { Process.Start(new ProcessStartInfo(target, "--updated") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target) }); }
            catch { }
        }

        /// <summary>Removes the downloaded installer once the updated app is running.</summary>
        public static void CleanupLater()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                for (int i = 0; i < 10; i++)
                {
                    Thread.Sleep(3000);
                    try { if (Directory.Exists(TempDir)) Directory.Delete(TempDir, true); return; } catch { }
                }
            });
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v; return d != null && d.TryGetValue(k, out v) && v != null ? v.ToString() : null;
        }

        /// <summary>Release notes are Markdown; show them as plain text.</summary>
        public static string PlainNotes(string md)
        {
            var sb = new StringBuilder();
            foreach (var raw in (md ?? "").Replace("\r", "").Split('\n'))
            {
                string l = raw.TrimEnd().Replace("**", "").Replace("`", "");
                string t = l.TrimStart();
                if (t.StartsWith("#")) l = t.TrimStart('#').Trim();
                else if (t.StartsWith("- ") || t.StartsWith("* ")) l = new string(' ', l.Length - t.Length) + "• " + t.Substring(2);
                sb.Append(l).Append("\r\n");
            }
            return sb.ToString().Trim();
        }
    }

    public sealed class UpdateForm : DarkForm
    {
        public bool Skip;
        bool busy;

        public UpdateForm(UpdateInfo u)
        {
            Text = "Оновлення ChargeTray";
            int w = S(560), x = S(24), y = S(20);
            AddLabel("Доступна нова версія " + u.VersionText, x, y, 20, true); y += S(40);
            AddLabel("Зараз встановлена " + AppInfo.VersionText + ". Що нового:", x, y, 14, false, Theme.Sub); y += S(32);

            var card = new Panel { BackColor = Theme.Card, Location = new Point(x, y), Size = new Size(w - 2 * x, S(200)) };
            var notes = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
                BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.UiFont(S(13.5f)),
                Location = new Point(S(12), S(10)), Size = new Size(card.Width - S(20), card.Height - S(20)),
                Text = Updater.PlainNotes(u.Notes), TabStop = false
            };
            card.Controls.Add(notes);
            Controls.Add(card);
            y += card.Height + S(14);

            var status = AddLabel("Програма закриється на кілька секунд і запуститься вже новою версією.", x, y, 13, false, Theme.Sub);
            y += S(34);
            var skip = AddButton("Пропустити версію", false, x, y, S(180));
            var later = AddButton("Пізніше", false, w - x - S(140) * 2 - S(8), y, S(140));
            var upd = AddButton("Оновити", true, w - x - S(140), y, S(140));
            ClientSize = new Size(w, y + S(36) + S(20));
            AcceptButton = upd; CancelButton = later;
            Shown += (o, e) => upd.Focus();

            skip.Click += (o, e) => { Skip = true; DialogResult = DialogResult.Cancel; };
            later.Click += (o, e) => DialogResult = DialogResult.Cancel;
            FormClosing += (o, e) => { if (busy && DialogResult != DialogResult.OK) e.Cancel = true; };
            upd.Click += (o, e) =>
            {
                busy = true;
                upd.Enabled = later.Enabled = skip.Enabled = false;
                status.ForeColor = Theme.Sub;
                status.Text = "Завантаження… 0%";
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        string file = Updater.Download(u, p => Post(() => status.Text = "Завантаження… " + p + "%"));
                        Post(() =>
                        {
                            status.Text = "Встановлення…";
                            try { Updater.Launch(file); DialogResult = DialogResult.OK; }
                            catch (Exception ex) { Fail(status, ex, upd, later, skip); }
                        });
                    }
                    catch (Exception ex)
                    {
                        Scanner.Log("update download: " + ex.Message);
                        Post(() => Fail(status, ex, upd, later, skip));
                    }
                });
            };
        }

        void Fail(Label status, Exception ex, params Button[] buttons)
        {
            busy = false;
            status.ForeColor = Theme.Red;
            status.Text = "Не вдалося оновити: " + ex.Message;
            foreach (var b in buttons) b.Enabled = true;
        }

        void Post(Action a)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { }
        }
    }
}
