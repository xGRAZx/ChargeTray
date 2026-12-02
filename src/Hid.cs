using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ChargeTray
{
    /// <summary>One HID top-level collection (a physical device usually has several).</summary>
    public sealed class HidIface
    {
        public string Path, Product, Serial;
        public int Vid, Pid, UsagePage, Usage, InLen, OutLen, FeatLen;
        public bool Bluetooth;   // HID over Bluetooth: reports differ from USB
        public string Key { get { return Vid.ToString("X4") + ":" + Pid.ToString("X4"); } }
        public override string ToString()
        {
            return string.Format("{0} {1} page=0x{2:X4} usage=0x{3:X2} in={4} out={5} feat={6}{7}",
                Key, Product, UsagePage, Usage, InLen, OutLen, FeatLen, Bluetooth ? " BT" : "");
        }
    }

    /// <summary>
    /// Battery of USB / 2.4 GHz / Bluetooth HID devices that Windows itself does not report:
    /// Sony DualShock 4 / DualSense, Nintendo Switch controllers, Razer (OpenRazer protocol),
    /// Logitech HID++ 2.0 (when G HUB is not running), 2.4 GHz dongles of RongYuan-based
    /// keyboards and mice (HATOR, and other brands using the same firmware) and any device that
    /// exposes the standard HID "Battery Strength" usage. Only status / read requests are sent.
    /// </summary>
    public static class HidDevices
    {
        // ------------------------------------------------------------------ native
        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
                NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteFile(SafeFileHandle h, IntPtr buf, int len, IntPtr written, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr overlapped, out int transferred, bool wait);
        [DllImport("kernel32.dll")]
        static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, ref HIDP_CAPS caps);
        [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type, byte[] caps, ref ushort len, IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, IntPtr p, byte[] report, uint len);
        [DllImport("hid.dll")] static extern bool HidD_GetProductString(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] static extern bool HidD_GetSerialNumberString(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] static extern bool HidD_GetInputReport(SafeFileHandle h, byte[] buf, int len);

        const uint GENERIC_RW = 0xC0000000, SHARE_RW = 3, OPEN_EXISTING = 3, OVERLAPPED = 0x40000000;
        const int HIDP_STATUS_SUCCESS = 0x00110000;
        static readonly Guid HidGuid = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
        // USB: vid_054c&pid_09cc   Bluetooth: vid&0002054c_pid&09cc   BLE: vid&02046d_pid&b023
        static readonly Regex VidRx = new Regex(@"vid[_&]([0-9a-f]{4,8})", RegexOptions.IgnoreCase);
        static readonly Regex PidRx = new Regex(@"pid[_&]([0-9a-f]{4})", RegexOptions.IgnoreCase);

        static SafeFileHandle Open(string path, bool rw)
        {
            return CreateFileW(path, rw ? GENERIC_RW : 0, SHARE_RW, IntPtr.Zero, OPEN_EXISTING, OVERLAPPED, IntPtr.Zero);
        }

        static string HidString(SafeFileHandle h, bool serial)
        {
            var b = new byte[512];
            bool ok = serial ? HidD_GetSerialNumberString(h, b, b.Length) : HidD_GetProductString(h, b, b.Length);
            if (!ok) return null;
            string s = Encoding.Unicode.GetString(b);
            int z = s.IndexOf('\0');
            s = (z >= 0 ? s.Substring(0, z) : s).Trim();
            return s.Length == 0 ? null : s;
        }

        public static List<HidIface> Enumerate()
        {
            var res = new List<HidIface>();
            Guid g = HidGuid;
            IntPtr set = Native.SetupDiGetClassDevsW(ref g, null, IntPtr.Zero, Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
            if (set == new IntPtr(-1) || set == IntPtr.Zero) return res;
            try
            {
                for (uint i = 0; ; i++)
                {
                    var ifd = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                    if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref ifd)) break;
                    var dev = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                    uint req;
                    Native.SetupDiGetDeviceInterfaceDetailW(set, ref ifd, IntPtr.Zero, 0, out req, ref dev);
                    if (req == 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal((int)req);
                    string path;
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!Native.SetupDiGetDeviceInterfaceDetailW(set, ref ifd, buf, req, out req, ref dev)) continue;
                        path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                    }
                    finally { Marshal.FreeHGlobal(buf); }

                    var mv = VidRx.Match(path); var mp = PidRx.Match(path);
                    if (!mv.Success || !mp.Success) continue;
                    string vid = mv.Groups[1].Value;
                    using (var h = Open(path, false))
                    {
                        if (h.IsInvalid) continue;
                        IntPtr pp;
                        if (!HidD_GetPreparsedData(h, out pp)) continue;
                        var caps = new HIDP_CAPS();
                        HidP_GetCaps(pp, ref caps);
                        HidD_FreePreparsedData(pp);
                        res.Add(new HidIface
                        {
                            Path = path,
                            Vid = Convert.ToInt32(vid.Substring(vid.Length - 4), 16),
                            Pid = Convert.ToInt32(mp.Groups[1].Value, 16),
                            UsagePage = caps.UsagePage, Usage = caps.Usage,
                            InLen = caps.InputReportByteLength, OutLen = caps.OutputReportByteLength, FeatLen = caps.FeatureReportByteLength,
                            Product = HidString(h, false), Serial = HidString(h, true),
                            Bluetooth = path.IndexOf("{00001124-0000-1000-8000-00805f9b34fb}", StringComparison.OrdinalIgnoreCase) >= 0
                                     || path.IndexOf("{00001812-0000-1000-8000-00805f9b34fb}", StringComparison.OrdinalIgnoreCase) >= 0
                        });
                    }
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
            return res;
        }

        // ------------------------------------------------------------------ entry point
        /// <param name="logitechCovered">G HUB is running and already reports Logitech devices.</param>
        public static void Scan(List<DeviceInfo> list, bool logitechCovered)
        {
            List<HidIface> all;
            try { all = Enumerate(); } catch (Exception ex) { Scanner.Log("hid enum: " + ex.Message); return; }
            var handled = new HashSet<string>();   // VID:PID read by a dedicated module

            Try("sony", () => Sony.Scan(all, list, handled));
            Try("nintendo", () => Nintendo.Scan(all, list, handled));
            Try("razer", () => Razer.Scan(all, list, handled));
            Try("rongyuan", () => RongYuan.Scan(all, list, handled));
            if (!logitechCovered) Try("hid++", () => HidPP.Scan(all, list, handled));
            else foreach (var f in all.Where(x => x.Vid == 0x046D)) handled.Add(f.Key);
            Try("msi", () => Msi.Label(all, list));
            Try("hid-battery", () => Generic.Scan(all, list, handled));
        }

        static void Try(string what, Action a)
        {
            try { a(); } catch (Exception ex) { Scanner.Log(what + ": " + ex.Message); }
        }

        static void Add(List<DeviceInfo> list, DeviceInfo d)
        {
            if (list.Any(x => x.Id == d.Id)) return;
            list.Add(d);
        }

        static string Name(HidIface f, string fallback)
        {
            return string.IsNullOrWhiteSpace(f.Product) ? fallback : f.Product.Trim();
        }

        static DeviceInfo Make(string id, string name, string source, int level, bool charging, DeviceKind kind, bool approx = false)
        {
            return new DeviceInfo
            {
                Id = id, Name = name, Source = source, Level = Math.Max(0, Math.Min(100, level)),
                Charging = charging, Connected = true, Approximate = approx, AutoKind = kind, LastSeen = DateTime.Now
            };
        }

        // ------------------------------------------------------------------ I/O helpers
        /// <summary>Writes one output report with a timeout (a synchronous write can hang on Bluetooth).</summary>
        sealed class Writer : IDisposable
        {
            readonly SafeFileHandle h;
            public Writer(string path) { h = Open(path, true); }
            public bool Ok { get { return !h.IsInvalid; } }

            public bool Write(byte[] data, int ms)
            {
                if (h.IsInvalid) return false;
                using (var ev = new ManualResetEvent(false))
                {
                    var ov = new NativeOverlapped { EventHandle = ev.SafeWaitHandle.DangerousGetHandle() };
                    IntPtr pov = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeOverlapped)));
                    var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                    try
                    {
                        Marshal.StructureToPtr(ov, pov, false);
                        int n;
                        if (!WriteFile(h, pin.AddrOfPinnedObject(), data.Length, IntPtr.Zero, pov) && Marshal.GetLastWin32Error() != 997)
                            return false;
                        if (!ev.WaitOne(ms))
                        {
                            CancelIoEx(h, pov);
                            GetOverlappedResult(h, pov, out n, true);
                            return false;
                        }
                        return GetOverlappedResult(h, pov, out n, false);
                    }
                    finally { pin.Free(); Marshal.FreeHGlobal(pov); }
                }
            }

            public void Dispose() { h.Dispose(); }
        }

        /// <summary>
        /// Opens its own handle, optionally sends one output report, then reads input reports for up to
        /// <paramref name="ms"/> until <paramref name="accept"/> returns true.
        /// </summary>
        static bool Exchange(HidIface f, byte[] output, int ms, Func<byte[], int, bool> accept)
        {
            if (f.InLen <= 0) return false;
            using (var h = Open(f.Path, true))
            {
                if (h.IsInvalid) return false;
                using (var fs = new FileStream(h, FileAccess.Read, f.InLen, true))
                {
                    var end = DateTime.Now.AddMilliseconds(ms);
                    var buf = new byte[f.InLen];
                    var ar = fs.BeginRead(buf, 0, buf.Length, null, null);   // start reading before asking
                    if (output != null)
                        using (var w = new Writer(f.Path))
                            if (!w.Write(output, 1000)) return false;
                    while (true)
                    {
                        var left = end - DateTime.Now;
                        if (left <= TimeSpan.Zero || !ar.AsyncWaitHandle.WaitOne(left)) return false; // disposing cancels the read
                        int n;
                        try { n = fs.EndRead(ar); } catch { return false; }
                        if (n > 0 && accept(buf, n)) return true;
                        buf = new byte[f.InLen];
                        ar = fs.BeginRead(buf, 0, buf.Length, null, null);
                    }
                }
            }
        }

        // ================================================================== Sony
        static class Sony
        {
            static readonly int[] DS4 = { 0x05C4, 0x09CC, 0x0BA0 };
            static readonly int[] DualSense = { 0x0CE6, 0x0DF2 };

            public static void Scan(List<HidIface> all, List<DeviceInfo> list, HashSet<string> handled)
            {
                foreach (var f in all.Where(x => x.Vid == 0x054C && x.UsagePage == 1 && (x.Usage == 5 || x.Usage == 4)))
                {
                    bool ds4 = DS4.Contains(f.Pid), dse = DualSense.Contains(f.Pid);
                    if (!ds4 && !dse) continue;
                    handled.Add(f.Key);
                    int level; bool charging;
                    if (!Read(f, ds4, out level, out charging))
                    {
                        if (!f.Bluetooth) continue;
                        // Bluetooth: the controller sends a short report without battery until a calibration
                        // feature report is read (this is what the Linux driver and DS4Windows do).
                        using (var h = Open(f.Path, true))
                        {
                            if (h.IsInvalid) continue;
                            var fb = new byte[f.FeatLen > 0 ? f.FeatLen : 64];
                            fb[0] = (byte)(ds4 ? 0x02 : 0x05);
                            HidD_GetFeature(h, fb, fb.Length);
                        }
                        if (!Read(f, ds4, out level, out charging)) continue;
                    }
                    string name = ds4 ? "DualShock 4" : (f.Pid == 0x0DF2 ? "DualSense Edge" : "DualSense");
                    Add(list, Make("hid:sony:" + (f.Serial ?? f.Key), name, f.Bluetooth ? "Bluetooth" : "USB", level, charging, DeviceKind.Gamepad));
                }
            }

            static bool Read(HidIface f, bool ds4, out int level, out bool charging)
            {
                int lv = -1; bool ch = false;
                Exchange(f, null, 600, (b, n) =>
                {
                    if (ds4)
                    {
                        int off;
                        if (b[0] == 0x01 && n >= 64) off = 30;        // USB
                        else if (b[0] == 0x11 && n >= 78) off = 32;   // Bluetooth full report
                        else return false;
                        int cap = b[off] & 0x0F;
                        bool cable = (b[off] & 0x10) != 0;
                        if (!cable) { cap = Math.Min(10, cap + 1); ch = false; }
                        else if (cap > 10) { cap = 10; ch = false; }   // full
                        else ch = true;
                        lv = cap * 10;
                    }
                    else
                    {
                        int off;
                        if (b[0] == 0x01 && n >= 64) off = 53;        // USB
                        else if (b[0] == 0x31 && n >= 78) off = 54;   // Bluetooth full report
                        else return false;
                        int cap = b[off] & 0x0F, st = b[off] >> 4;
                        if (st == 2) { lv = 100; ch = false; }
                        else if (st == 0 || st == 1) { lv = Math.Min(100, cap * 10 + 5); ch = st == 1; }
                        else return false;                             // error states
                    }
                    return true;
                });
                level = lv; charging = ch;
                return lv >= 0;
            }
        }

        // ================================================================== Nintendo
        static class Nintendo
        {
            static byte counter;

            public static void Scan(List<HidIface> all, List<DeviceInfo> list, HashSet<string> handled)
            {
                foreach (var f in all.Where(x => x.Vid == 0x057E && x.UsagePage == 1 &&
                         (x.Pid == 0x2009 || x.Pid == 0x2006 || x.Pid == 0x2007 || x.Pid == 0x2017)))
                {
                    handled.Add(f.Key);
                    int lv = -1; bool ch = false;
                    Func<byte[], int, bool> parse = (b, n) =>
                    {
                        // full input report (0x30) and sub-command replies (0x21) carry the battery nibble
                        if ((b[0] != 0x30 && b[0] != 0x21) || n < 3) return false;
                        int nib = b[2] >> 4;
                        ch = (nib & 1) != 0;
                        lv = new[] { 0, 10, 40, 70, 100 }[Math.Min(4, nib >> 1)];   // empty/critical/low/medium/full
                        return true;
                    };
                    if (!Exchange(f, null, 400, parse) && f.OutLen >= 11)
                    {
                        // sub-command 0x02 "request device info" (read only); its reply also has the battery
                        var req = new byte[f.OutLen];
                        req[0] = 0x01; req[1] = (byte)(counter++ & 0x0F);
                        byte[] neutral = { 0x00, 0x01, 0x40, 0x40, 0x00, 0x01, 0x40, 0x40 };
                        Array.Copy(neutral, 0, req, 2, 8);
                        req[10] = 0x02;
                        Exchange(f, req, 700, parse);
                    }
                    if (lv < 0) continue;
                    string name = f.Pid == 0x2006 ? "Joy-Con (L)" : f.Pid == 0x2007 ? "Joy-Con (R)" : f.Pid == 0x2017 ? "SNES Controller" : "Switch Pro Controller";
                    Add(list, Make("hid:nintendo:" + (f.Serial ?? f.Key), name, f.Bluetooth ? "Bluetooth" : "USB", lv, ch, DeviceKind.Gamepad, true));
                }
            }
        }

        // ================================================================== Razer (OpenRazer protocol)
        static class Razer
        {
            static readonly ConcurrentDictionary<string, byte> TxFor = new ConcurrentDictionary<string, byte>();

            public static void Scan(List<HidIface> all, List<DeviceInfo> list, HashSet<string> handled)
            {
                var got = new HashSet<string>();
                // the control interface has a 90-byte feature report (91 with the report id)
                foreach (var f in all.Where(x => x.Vid == 0x1532 && x.FeatLen == 91))
                {
                    if (got.Contains(f.Key)) continue;
                    using (var h = Open(f.Path, true))
                    {
                        if (h.IsInvalid) continue;
                        byte tx;
                        int raw = Query(h, f.Key, 0x80, out tx);
                        if (raw < 0) continue;
                        got.Add(f.Key); handled.Add(f.Key);
                        int chg = Query(h, 0x84, tx);
                        string name = Name(f, "Razer");
                        if (!name.StartsWith("Razer", StringComparison.OrdinalIgnoreCase)) name = "Razer " + name;
                        var kind = KindDetect.Guess(name, null, null);
                        if (kind == DeviceKind.Bluetooth || kind == DeviceKind.Other) kind = DeviceKind.Mouse;
                        Add(list, Make("hid:razer:" + f.Key + ":" + (f.Serial ?? ""), name, "Razer", (int)Math.Round(raw * 100 / 255.0), chg == 1, kind));
                    }
                }
            }

            static int Query(SafeFileHandle h, string key, byte cmd, out byte usedTx)
            {
                byte known;
                var order = TxFor.TryGetValue(key, out known) ? new[] { known } : new byte[] { 0x1F, 0x3F, 0xFF, 0x9F };
                foreach (byte tx in order)
                {
                    int v = Query(h, cmd, tx);
                    if (v >= 0) { usedTx = tx; TxFor[key] = tx; return v; }
                }
                usedTx = 0;
                return -1;
            }

            static int Query(SafeFileHandle h, byte cmd, byte tx)
            {
                var r = new byte[91];
                r[2] = tx; r[6] = 0x02; r[7] = 0x07; r[8] = cmd;    // power class: get battery (0x80) / get charging (0x84)
                byte crc = 0;
                for (int i = 3; i < 89; i++) crc ^= r[i];
                r[89] = crc;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (!HidD_SetFeature(h, r, r.Length)) return -1;
                    Thread.Sleep(60);
                    var resp = new byte[91];
                    if (!HidD_GetFeature(h, resp, resp.Length)) return -1;
                    byte status = resp[1];
                    if (status == 0x01) continue;                    // busy, ask again
                    if (status != 0x02 || resp[8] != cmd) return -1;   // failed / not supported / other transaction id
                    return resp[10];
                }
                return -1;
            }
        }

        // ================================================================== RongYuan 2.4 GHz dongles (HATOR & co)
        /// <summary>
        /// Dongles of keyboards / mice built on RongYuan firmware (HATOR SyncHUB, and the same chips sold
        /// under other brands). Feature request 0xF7 returns the link status of the paired keyboard and mouse:
        /// [1] readable, [2] keyboard %, [3] mouse %, [4] keyboard offline, [5] mouse offline, [6] can send,
        /// [7] paired devices (1 keyboard, 2 mouse, 3 both). The vendor app polls exactly this request.
        /// </summary>
        static class RongYuan
        {
            static readonly HashSet<int> Dongles = new HashSet<int>(new[]
            {
                0x046A012F, 0x0DB0197E, 0x0DB08E9A, 0x145F0376, 0x145F038D, 0x14A5C045, 0x25AA2008, 0x25AA4008, 0x25AA4018,
                0x31514011, 0x31514014, 0x31514017, 0x31514021, 0x31514027, 0x3151402D, 0x31514038, 0x31515006, 0x31515007,
                0x31515008, 0x31515020, 0x31515026, 0x3151502B, 0x31515031, 0x31515037, 0x31515038, 0x3151503D, 0x3151503F,
                0x31515040, 0x31515042, 0x31515045, 0x3151504B, 0x3151504E, 0x31515050, 0x31515052, 0x31515055, 0x3151505A,
                0x342DE3E0, 0x342DE3E1, 0x342DE3E2, 0x342DE3E6, 0x342DE3E7, 0x342DE3E8, 0x342DE3F5, 0x342DE3F6, 0x342DE3F7,
                0x342DE3FB, 0x342DE3FC, 0x342DE3FD, 0x347AA302, 0x347AA305, 0x374AA205, 0x374AA217, 0x374AA220, 0x374AA223,
                0x374AA226, 0x374AA229, 0x374AA234, 0x374AA237, 0x374AA251, 0x374AA263, 0x374AA268, 0x374AA311, 0x374AA314,
                0x374AA319, 0x374AA322, 0x374AA329, 0x374AA355, 0x379A1804, 0x379A1807, 0x379A3334, 0x379A3337, 0x379A3611,
                0x379A3627, 0x379A3900, 0x379A3903, 0x38A90002, 0x38EE0000, 0x38EE0002, 0x38EE0039, 0x391D1A04, 0x391D1A08,
                0x391D1A0E, 0x391D1A13, 0x391D1A25, 0x391D1A2B, 0x391D1A34, 0x391D2A05, 0x391D2A07,
            });

            public static void Scan(List<HidIface> all, List<DeviceInfo> list, HashSet<string> handled)
            {
                foreach (var f in all.Where(x => x.UsagePage == 0xFFFF && x.Usage == 2 && x.FeatLen == 65 &&
                                                 Dongles.Contains((x.Vid << 16) | x.Pid)))
                {
                    var r = Status(f);
                    if (r == null) continue;
                    handled.Add(f.Key);
                    string brand = Brand(f);
                    bool kb = (r[7] == 1 || r[7] == 3) && r[4] == 0;
                    bool mouse = (r[7] == 2 || r[7] == 3) && r[5] == 0;
                    if (kb) Add(list, Make("hid:ry:" + f.Key + ":kb", "Клавіатура " + brand, "2.4 ГГц", r[2], false, DeviceKind.Keyboard));
                    if (mouse) Add(list, Make("hid:ry:" + f.Key + ":mouse", "Миша " + brand, "2.4 ГГц", r[3], false, DeviceKind.Mouse));
                }
            }

            /// <returns>the 65-byte status reply (report id first), or null</returns>
            public static byte[] Status(HidIface f)
            {
                using (var h = Open(f.Path, true))
                {
                    if (h.IsInvalid) return null;
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        var cmd = new byte[65];
                        cmd[1] = 0xF7;
                        if (!HidD_SetFeature(h, cmd, cmd.Length)) return null;
                        Thread.Sleep(20);
                        var resp = new byte[65];
                        if (!HidD_GetFeature(h, resp, resp.Length)) return null;
                        // the vendor app may be talking to the dongle too: only trust a well-formed status reply
                        if (resp[1] <= 1 && resp[4] <= 1 && resp[5] <= 1 && resp[6] <= 1 && resp[7] <= 3 && resp[2] <= 100 && resp[3] <= 100)
                            return resp;
                        Thread.Sleep(30);
                    }
                }
                return null;
            }

            static string Brand(HidIface f)
            {
                if (f.Vid == 0x379A) return "HATOR";
                var p = (f.Product ?? "").Trim();
                int sp = p.IndexOf(' ');
                string first = sp > 0 ? p.Substring(0, sp) : p;
                return first.Length >= 2 && !first.Contains("2.4") ? first : "2.4G";
            }
        }

        // ================================================================== Logitech HID++ 2.0 (no G HUB)
        static class HidPP
        {
            static readonly int[] ReceiverPids = { 0xC52B, 0xC532, 0xC534, 0xC539, 0xC53A, 0xC53D, 0xC53F, 0xC541, 0xC545, 0xC547, 0xC548, 0xC54D };

            // the same USB interface without the collection part: ...&mi_02&col02#9&3a3e05a0&0&0001#{guid}
            static string Parent(string path)
            {
                string p = Regex.Replace(path, @"&col[0-9a-f]{2}", "", RegexOptions.IgnoreCase);
                return Regex.Replace(p, @"&[0-9a-f]{4}#\{", "#{", RegexOptions.IgnoreCase).ToLowerInvariant();
            }

            public static void Scan(List<HidIface> all, List<DeviceInfo> list, HashSet<string> handled)
            {
                foreach (var lng in all.Where(x => x.Vid == 0x046D && x.UsagePage == 0xFF00 && x.Usage == 0x02 && x.OutLen == 20 && !x.Bluetooth))
                {
                    bool receiver = ReceiverPids.Contains(lng.Pid) ||
                                    (lng.Product != null && lng.Product.IndexOf("Receiver", StringComparison.OrdinalIgnoreCase) >= 0);
                    // the receiver answers "no such device" with a short report on the sibling collection
                    var sht = all.FirstOrDefault(x => x.Vid == 0x046D && x.UsagePage == 0xFF00 && x.Usage == 0x01 && Parent(x.Path) == Parent(lng.Path));
                    using (var ch = new Channel(lng, sht))
                    {
                        if (!ch.Ok) continue;
                        foreach (byte idx in receiver ? new byte[] { 1, 2, 3, 4, 5, 6 } : new byte[] { 0xFF })
                        {
                            var d = ReadDevice(ch, idx);
                            if (d == null) continue;
                            handled.Add(lng.Key);
                            d.Id = "hid:logi:" + lng.Key + ":" + d.Name;
                            Add(list, d);
                        }
                    }
                }
            }

            static DeviceInfo ReadDevice(Channel ch, byte idx)
            {
                // battery: unified 0x1004, then status 0x1000, then voltage 0x1001
                int lv = -1; bool charging = false, approx = false;
                int fi = ch.FeatureIndex(idx, 0x1004);
                if (fi < 0) return null;            // nothing answers at this index
                if (fi > 0)
                {
                    var r = ch.Call(idx, (byte)fi, 1, null);
                    if (r != null)
                    {
                        lv = r[0];
                        charging = r[2] == 1 || r[2] == 2;
                        if (lv == 0 && r[1] != 0) { lv = r[1] >= 8 ? 100 : r[1] >= 4 ? 50 : r[1] >= 2 ? 20 : 5; approx = true; }
                    }
                }
                if (lv < 0 && (fi = ch.FeatureIndex(idx, 0x1000)) > 0)
                {
                    var r = ch.Call(idx, (byte)fi, 0, null);
                    if (r != null) { lv = r[0]; charging = r[2] == 1 || r[2] == 2 || r[2] == 4; }
                }
                if (lv < 0 && (fi = ch.FeatureIndex(idx, 0x1001)) > 0)
                {
                    var r = ch.Call(idx, (byte)fi, 0, null);
                    if (r != null)
                    {
                        lv = VoltageToPercent((r[0] << 8) | r[1]); approx = true;
                        charging = (r[2] & 0x80) != 0;
                    }
                }
                if (lv < 0) return null;

                string name = "Logitech";
                DeviceKind kind = DeviceKind.Mouse;
                int nf = ch.FeatureIndex(idx, 0x0005);
                if (nf > 0)
                {
                    var c = ch.Call(idx, (byte)nf, 0, null);
                    if (c != null)
                    {
                        var sb = new StringBuilder();
                        int total = c[0];
                        while (sb.Length < total)
                        {
                            var part = ch.Call(idx, (byte)nf, 1, new[] { (byte)sb.Length });
                            if (part == null) break;
                            int before = sb.Length;
                            for (int i = 0; i < 16 && sb.Length < total; i++)
                            {
                                if (part[i] == 0) { total = sb.Length; break; }
                                sb.Append((char)part[i]);
                            }
                            if (sb.Length == before) break;
                        }
                        if (sb.Length > 0) name = sb.ToString().Trim();
                    }
                    var t = ch.Call(idx, (byte)nf, 2, null);
                    if (t != null)
                        switch (t[0])
                        {
                            case 0: case 2: kind = DeviceKind.Keyboard; break;
                            case 4: kind = DeviceKind.Touchpad; break;
                            case 8: kind = DeviceKind.Headset; break;
                            case 10: case 11: case 12: kind = DeviceKind.Gamepad; break;
                            case 14: kind = DeviceKind.Speaker; break;
                            default: kind = DeviceKind.Mouse; break;
                        }
                }
                if (!name.StartsWith("Logitech", StringComparison.OrdinalIgnoreCase)) name = "Logitech " + name;
                return Make(null, name, "Logitech", lv, charging, kind, approx);
            }

            static int VoltageToPercent(int mv)
            {
                int[] v = { 4186, 4067, 3989, 3922, 3866, 3822, 3785, 3756, 3720, 3684, 3500 };
                for (int i = 0; i < v.Length; i++) if (mv >= v[i]) return 100 - i * 10;
                return 0;
            }

            /// <summary>Request / response over the HID++ long report (0x11) collection.</summary>
            sealed class Channel : IDisposable
            {
                readonly SafeFileHandle rh, sh;
                readonly FileStream fs, ss;
                readonly Writer w;
                readonly BlockingCollection<byte[]> inbox = new BlockingCollection<byte[]>();
                volatile bool closing;
                const byte SW = 0x0B;   // our software id: other apps ignore replies carrying it
                public bool Ok { get { return fs != null && w.Ok; } }

                public Channel(HidIface f, HidIface shortIface)
                {
                    rh = Open(f.Path, true);
                    w = new Writer(f.Path);
                    if (rh.IsInvalid) return;
                    fs = new FileStream(rh, FileAccess.Read, 20, true);
                    new Thread(() => Loop(fs, 20)) { IsBackground = true, Name = "hid++ reader" }.Start();
                    if (shortIface != null && shortIface.InLen >= 7)
                    {
                        sh = Open(shortIface.Path, true);
                        if (sh.IsInvalid) return;
                        ss = new FileStream(sh, FileAccess.Read, shortIface.InLen, true);
                        new Thread(() => Loop(ss, shortIface.InLen)) { IsBackground = true, Name = "hid++ short reader" }.Start();
                    }
                }

                void Loop(FileStream s, int len)
                {
                    while (!closing)
                    {
                        var b = new byte[Math.Max(20, len)];
                        int n;
                        try { n = s.Read(b, 0, len); } catch { return; }
                        if (n <= 0) return;
                        inbox.Add(b);
                    }
                }

                /// <returns>16 response parameters, or null.</returns>
                public byte[] Call(byte idx, byte feature, byte fn, byte[] args)
                {
                    var req = new byte[20];
                    req[0] = 0x11; req[1] = idx; req[2] = feature; req[3] = (byte)((fn << 4) | SW);
                    if (args != null) Array.Copy(args, 0, req, 4, Math.Min(16, args.Length));
                    byte[] dummy;
                    while (inbox.TryTake(out dummy)) { }
                    if (!w.Write(req, 500)) return null;
                    var end = DateTime.Now.AddMilliseconds(300);
                    while (true)
                    {
                        var left = end - DateTime.Now;
                        byte[] r;
                        if (left <= TimeSpan.Zero || !inbox.TryTake(out r, left)) return null;
                        // HID++ 1.0 error from the receiver (no device in this slot / device asleep)
                        if (r[0] == 0x10 && r[1] == idx && r[2] == 0x8F && r[3] == feature && r[4] == req[3]) return null;
                        if (r[0] != 0x11 || r[1] != idx) continue;
                        if (r[2] == 0xFF && r[3] == feature && r[4] == req[3]) return null;   // HID++ 2.0 error
                        if (r[2] == feature && r[3] == req[3]) { var p = new byte[16]; Array.Copy(r, 4, p, 0, 16); return p; }
                    }
                }

                /// <returns>feature index, 0 = not supported, -1 = no answer</returns>
                public int FeatureIndex(byte idx, ushort feature)
                {
                    var r = Call(idx, 0x00, 0, new[] { (byte)(feature >> 8), (byte)feature });
                    return r == null ? -1 : r[0];
                }

                public void Dispose()
                {
                    closing = true;
                    try { if (fs != null) fs.Dispose(); } catch { }
                    try { if (ss != null) ss.Dispose(); } catch { }
                    try { rh.Dispose(); } catch { }
                    try { if (sh != null) sh.Dispose(); } catch { }
                    w.Dispose();
                }
            }
        }

        // ================================================================== MSI gamepads
        /// <summary>
        /// MSI FORCE GC300 WIRELESS shows up in XInput when it is switched on; its own dongle (2565:0578)
        /// tells us that the XInput controller is that gamepad. (MSI Center reads the exact percentage
        /// through a vendor command on the Xbox GIP driver; XInput gives four levels.)
        /// </summary>
        static class Msi
        {
            public static void Label(List<HidIface> all, List<DeviceInfo> list)
            {
                if (!all.Any(x => x.Vid == 0x2565 && x.Pid == 0x0578)) return;
                var pads = list.Where(d => d.Id.StartsWith("xinput:")).ToList();
                if (pads.Count != 1) return;
                pads[0].Name = "MSI FORCE GC300 WIRELESS";
                pads[0].Source = "MSI 2.4 ГГц";
            }
        }

        // ================================================================== standard HID "Battery Strength"
        static class Generic
        {
            static readonly ConcurrentDictionary<string, bool> NoInputReport = new ConcurrentDictionary<string, bool>();

            public static void Scan(List<HidIface> all, List<DeviceInfo> list, HashSet<string> handled)
            {
                foreach (var f in all)
                {
                    if (f.Bluetooth || handled.Contains(f.Key)) continue;   // Bluetooth batteries come from Windows itself
                    var h = Open(f.Path, true);
                    if (h.IsInvalid) { h.Dispose(); h = Open(f.Path, false); }
                    using (h)
                    {
                        if (h.IsInvalid) continue;
                        IntPtr pp;
                        if (!HidD_GetPreparsedData(h, out pp)) continue;
                        try
                        {
                            var caps = new HIDP_CAPS();
                            HidP_GetCaps(pp, ref caps);
                            int lv = Read(h, f.Path, pp, 2, caps.NumberFeatureValueCaps, caps.FeatureReportByteLength);
                            if (lv < 0) lv = Read(h, f.Path, pp, 0, caps.NumberInputValueCaps, caps.InputReportByteLength);
                            if (lv < 0) continue;
                            string name = Name(f, "HID " + f.Key);
                            Add(list, Make("hid:" + f.Key + ":" + (f.Serial ?? name), name, "USB", lv, false, KindDetect.Guess(name, null, null)));
                            handled.Add(f.Key);
                        }
                        finally { HidD_FreePreparsedData(pp); }
                    }
                }
            }

            // HIDP_VALUE_CAPS is 72 bytes: page @0, report id @2, link collection @6, IsRange @12,
            // logical min/max @40/@44, usage (or usage min) @56, usage max @58
            static int Read(SafeFileHandle h, string path, IntPtr pp, int type, int count, int reportLen)
            {
                if (count == 0 || reportLen == 0) return -1;
                ushort n = (ushort)count;
                var vc = new byte[72 * n];
                if (HidP_GetValueCaps(type, vc, ref n, pp) != HIDP_STATUS_SUCCESS) return -1;
                for (int k = 0; k < n; k++)
                {
                    int o = k * 72;
                    ushort page = BitConverter.ToUInt16(vc, o), usage = BitConverter.ToUInt16(vc, o + 56), umax = BitConverter.ToUInt16(vc, o + 58);
                    bool range = vc[o + 12] != 0;
                    if (page != 0x06 || !(usage == 0x20 || (range && usage <= 0x20 && umax >= 0x20))) continue;
                    if (type == 0 && NoInputReport.ContainsKey(path)) return -1;   // GET_REPORT(Input) may stall: try once
                    var rep = new byte[reportLen];
                    rep[0] = vc[o + 2];
                    bool ok = type == 2 ? HidD_GetFeature(h, rep, rep.Length) : HidD_GetInputReport(h, rep, rep.Length);
                    if (!ok) { if (type == 0) NoInputReport[path] = true; continue; }
                    uint val;
                    if (HidP_GetUsageValue(type, 0x06, BitConverter.ToUInt16(vc, o + 6), 0x20, out val, pp, rep, (uint)rep.Length) != HIDP_STATUS_SUCCESS) continue;
                    int min = BitConverter.ToInt32(vc, o + 40), max = BitConverter.ToInt32(vc, o + 44);
                    if (max <= min) { min = 0; max = 100; }
                    return (int)Math.Round(((int)val - min) * 100.0 / (max - min));
                }
                return -1;
            }
        }

        // ------------------------------------------------------------------ diagnostics (--diag <file>)
        public static string Diagnose()
        {
            var sb = new StringBuilder();
            var all = Enumerate();
            sb.AppendLine("HID collections: " + all.Count);
            foreach (var f in all.OrderBy(x => x.Key)) sb.AppendLine("  " + f);
            foreach (var f in all.Where(x => x.UsagePage == 0xFFFF && x.Usage == 2 && x.FeatLen == 65 && x.Vid == 0x379A))
            {
                var r = RongYuan.Status(f);
                sb.AppendLine("  rongyuan status " + f.Key + ": " + (r == null ? "-" : BitConverter.ToString(r, 0, 12)));
            }
            var list = new List<DeviceInfo>();
            Scan(list, false);
            sb.AppendLine("HID batteries (Logitech HID++ forced on): " + list.Count);
            foreach (var d in list) sb.AppendLine(string.Format("  {0} | {1} | {2}% {3}| {4}", d.Id, d.Name, d.Level, d.Charging ? "charging " : "", d.Source));
            return sb.ToString();
        }
    }
}
