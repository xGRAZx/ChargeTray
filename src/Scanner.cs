using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ChargeTray
{
    /// <summary>Finds every device with a battery that Windows can tell us about.</summary>
    public static class Scanner
    {
        static readonly IntPtr INVALID = new IntPtr(-1);

        public static List<DeviceInfo> Scan()
        {
            var list = new List<DeviceInfo>();
            try { ScanBluetooth(list); } catch (Exception ex) { Log("bt: " + ex.Message); }
            try { ScanSystemBatteries(list); } catch (Exception ex) { Log("wmi: " + ex.Message); }
            try { ScanXInput(list); } catch (Exception ex) { Log("xinput: " + ex.Message); }
            try { LogitechGHub.Scan(list); } catch (Exception ex) { Log("ghub: " + (ex.InnerException ?? ex).Message); }
            // USB / 2.4 GHz devices: Sony, Nintendo, Razer, HATOR-type dongles, Logitech HID++ (when G HUB is not running)
            bool ghub = System.Diagnostics.Process.GetProcessesByName("lghub_agent").Length > 0;
            try { HidDevices.Scan(list, ghub); } catch (Exception ex) { Log("hid: " + ex.Message); }
            return list;
        }

        public static void Log(string s)
        {
            try
            {
                System.IO.Directory.CreateDirectory(AppSettings.Folder);
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppSettings.Folder, "log.txt"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + Environment.NewLine);
            }
            catch { }
        }

        // ------------------------------------------------------------------ Bluetooth
        sealed class BtAgg
        {
            public string Mac, Name;
            public bool Paired, Connected, AnyPresent, Ble, Classic;
            public int? Level; public bool LevelFromPresent;
            public uint? Cod;
            public DateTime? Last;
            public List<string> Classes = new List<string>();
            public List<string> Names = new List<string>();
        }

        static readonly Regex GuidRx = new Regex(@"\{[0-9A-Fa-f\-]{36}\}", RegexOptions.Compiled);
        static readonly Regex DevRx = new Regex(@"DEV_([0-9A-F]{12})(?![0-9A-F])", RegexOptions.Compiled);
        static readonly Regex Hex12Rx = new Regex(@"(?<![0-9A-F])([0-9A-F]{12})(?![0-9A-F])", RegexOptions.Compiled);

        public static string ExtractMac(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return null;
            string s = GuidRx.Replace(instanceId, "").ToUpperInvariant();
            var m = DevRx.Match(s);
            if (m.Success && m.Groups[1].Value != "000000000000") return m.Groups[1].Value;
            string found = null;
            foreach (Match x in Hex12Rx.Matches(s))
                if (x.Groups[1].Value != "000000000000") found = x.Groups[1].Value;
            return found;
        }

        static void ScanBluetooth(List<DeviceInfo> list)
        {
            var map = new Dictionary<string, BtAgg>();
            foreach (var en in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" })
            {
                IntPtr set = Native.SetupDiGetClassDevsW(IntPtr.Zero, en, IntPtr.Zero, Native.DIGCF_ALLCLASSES);
                if (set == INVALID || set == IntPtr.Zero) continue;
                try
                {
                    for (uint i = 0; ; i++)
                    {
                        var d = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                        if (!Native.SetupDiEnumDeviceInfo(set, i, ref d)) break;
                        string id = Native.GetInstanceId(set, ref d);
                        string mac = ExtractMac(id);
                        if (mac == null) continue;

                        BtAgg a;
                        if (!map.TryGetValue(mac, out a)) { a = new BtAgg { Mac = mac }; map[mac] = a; }

                        bool present = Native.GetBool(set, ref d, Native.PKEY_IsPresent) ?? false;
                        string uid = id.ToUpperInvariant();
                        bool devNode = uid.StartsWith(@"BTHENUM\DEV_") || uid.StartsWith(@"BTHLE\DEV_");
                        string fname = Native.GetString(set, ref d, Native.PKEY_FriendlyName) ?? Native.GetString(set, ref d, Native.PKEY_DeviceDesc);

                        if (devNode)
                        {
                            a.Paired = true;
                            if (!string.IsNullOrEmpty(fname) && (a.Name == null || uid.StartsWith(@"BTHENUM"))) a.Name = fname;
                            if (Native.GetBool(set, ref d, Native.PKEY_IsConnected) == true) a.Connected = true;
                            if (uid.StartsWith("BTHLE")) a.Ble = true; else a.Classic = true;
                            var cod = Native.GetUInt(set, ref d, Native.PKEY_BthClassOfDevice);
                            if (cod.HasValue) a.Cod = cod;
                            var last = Native.GetFileTime(set, ref d, Native.PKEY_BthLastConnected);
                            if (last.HasValue && (!a.Last.HasValue || last > a.Last)) a.Last = last;
                        }
                        else if (!string.IsNullOrEmpty(fname)) a.Names.Add(fname);

                        if (present)
                        {
                            a.AnyPresent = true;
                            string cls = Native.GetString(set, ref d, Native.PKEY_Class);
                            if (!string.IsNullOrEmpty(cls)) a.Classes.Add(cls);
                        }

                        int? lvl = Native.GetByte(set, ref d, Native.PKEY_Battery);
                        if (lvl.HasValue && lvl.Value >= 0 && lvl.Value <= 100)
                        {
                            if (present && !a.LevelFromPresent) { a.Level = lvl; a.LevelFromPresent = true; }
                            else if (!a.Level.HasValue) a.Level = lvl;
                        }
                    }
                }
                finally { Native.SetupDiDestroyDeviceInfoList(set); }
            }

            // Bluetooth LE devices that expose the standard GATT Battery Service (0x180F)
            Dictionary<string, int> gatt = null;
            try { gatt = ReadGattBatteries(map); } catch (Exception ex) { Log("gatt: " + ex.Message); }

            foreach (var a in map.Values)
            {
                if (!a.Paired) continue;
                int? level = a.Level;
                bool fromDevice = a.Connected && a.LevelFromPresent;
                int g;
                if (gatt != null && gatt.TryGetValue(a.Mac, out g))
                {
                    if (!level.HasValue || !fromDevice) level = g;
                }
                if (!level.HasValue) continue;

                var info = new DeviceInfo
                {
                    Id = "bt:" + a.Mac,
                    Name = a.Name ?? (a.Names.Count > 0 ? a.Names[0] : a.Mac),
                    Source = a.Classic ? "Bluetooth" : "Bluetooth LE",
                    Level = level,
                    Connected = a.Connected,
                    FromCache = !a.Connected,
                    LastSeen = a.Connected ? DateTime.Now : a.Last,
                };
                info.AutoKind = KindDetect.Guess(info.Name, a.Cod, a.Classes);
                list.Add(info);
            }
        }

        // ------------------------------------------------------------------ BLE GATT
        const int BSVC = 24;   // sizeof(BTH_LE_GATT_SERVICE)
        const int BCHR = 36;   // sizeof(BTH_LE_GATT_CHARACTERISTIC)
        static readonly Guid BatteryService = new Guid("0000180F-0000-1000-8000-00805F9B34FB");
        static readonly Guid BatteryLevelChar = new Guid("00002A19-0000-1000-8000-00805F9B34FB");

        static Dictionary<string, int> ReadGattBatteries(Dictionary<string, BtAgg> map)
        {
            var res = new Dictionary<string, int>();
            Guid g = BatteryService;
            IntPtr set = Native.SetupDiGetClassDevsW(ref g, null, IntPtr.Zero, Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
            if (set == INVALID || set == IntPtr.Zero) return res;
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

                    string mac = ExtractMac(Native.GetInstanceId(set, ref dev));
                    if (mac == null) continue;
                    BtAgg a;
                    bool connected = map.TryGetValue(mac, out a) && a.Connected;
                    int? lvl = null;
                    if (connected) lvl = ReadGattLevel(path, 4 /*FORCE_READ_FROM_DEVICE*/);
                    if (!lvl.HasValue) lvl = ReadGattLevel(path, 8 /*FORCE_READ_FROM_CACHE*/);
                    if (lvl.HasValue && lvl.Value <= 100) res[mac] = lvl.Value;
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
            return res;
        }

        static int? ReadGattLevel(string path, uint flags)
        {
            IntPtr h = Native.CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h == INVALID) h = Native.CreateFileW(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h == INVALID) return null;
            IntPtr svc = IntPtr.Zero, chr = IntPtr.Zero, val = IntPtr.Zero;
            try
            {
                ushort n;
                Native.BluetoothGATTGetServices(h, 0, IntPtr.Zero, out n, 0);
                if (n == 0) return null;
                svc = Marshal.AllocHGlobal(BSVC * n);
                if (Native.BluetoothGATTGetServices(h, n, svc, out n, 0) != 0) return null;

                for (int s = 0; s < n; s++)
                {
                    IntPtr sp = new IntPtr(svc.ToInt64() + BSVC * s);
                    ushort cn;
                    Native.BluetoothGATTGetCharacteristics(h, sp, 0, IntPtr.Zero, out cn, 0);
                    if (cn == 0) continue;
                    if (chr != IntPtr.Zero) Marshal.FreeHGlobal(chr);
                    chr = Marshal.AllocHGlobal(BCHR * cn);
                    if (Native.BluetoothGATTGetCharacteristics(h, sp, cn, chr, out cn, 0) != 0) continue;
                    for (int c = 0; c < cn; c++)
                    {
                        IntPtr cp = new IntPtr(chr.ToInt64() + BCHR * c);
                        bool isShort = Marshal.ReadByte(cp, 4) != 0;
                        bool match;
                        if (isShort) match = (ushort)Marshal.ReadInt16(cp, 8) == 0x2A19;
                        else
                        {
                            byte[] gb = new byte[16];
                            Marshal.Copy(new IntPtr(cp.ToInt64() + 8), gb, 0, 16);
                            match = new Guid(gb) == BatteryLevelChar;
                        }
                        if (!match) continue;
                        ushort need;
                        Native.BluetoothGATTGetCharacteristicValue(h, cp, 0, IntPtr.Zero, out need, flags);
                        if (need < 8) need = 8;
                        val = Marshal.AllocHGlobal(need);
                        if (Native.BluetoothGATTGetCharacteristicValue(h, cp, need, val, out need, flags) != 0) return null;
                        if (Marshal.ReadInt32(val) < 1) return null;
                        return Marshal.ReadByte(val, 4);
                    }
                }
                return null;
            }
            catch { return null; }
            finally
            {
                if (svc != IntPtr.Zero) Marshal.FreeHGlobal(svc);
                if (chr != IntPtr.Zero) Marshal.FreeHGlobal(chr);
                if (val != IntPtr.Zero) Marshal.FreeHGlobal(val);
                Native.CloseHandle(h);
            }
        }

        // ------------------------------------------------------------------ laptop / UPS
        static void ScanSystemBatteries(List<DeviceInfo> list)
        {
            var ps = SystemInformation.PowerStatus;
            bool noSystemBattery = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0;
            using (var q = new ManagementObjectSearcher("SELECT DeviceID, Name, EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery"))
            {
                int idx = 0;
                foreach (ManagementObject mo in q.Get())
                {
                    idx++;
                    object lv = mo["EstimatedChargeRemaining"];
                    if (lv == null) continue;
                    int level = Math.Min(100, Convert.ToInt32(lv));
                    int status = mo["BatteryStatus"] == null ? 0 : Convert.ToInt32(mo["BatteryStatus"]);
                    string name = (mo["Name"] as string ?? "").Trim();
                    string devId = (mo["DeviceID"] as string ?? idx.ToString()).Trim();
                    string lname = name.ToLowerInvariant();
                    bool ups = noSystemBattery || lname.Contains("ups") || lname.Contains("apc") ||
                               lname.Contains("cyberpower") || lname.Contains("eaton") || lname.Contains("powercom");
                    bool charging = (status >= 6 && status <= 9) ||
                                    (status == 2 && ps.PowerLineStatus == PowerLineStatus.Online && level < 100);
                    list.Add(new DeviceInfo
                    {
                        Id = "sys:" + devId,
                        Name = ups ? (string.IsNullOrEmpty(name) ? "ДБЖ" : name) : "Батарея ноутбука",
                        Source = ups ? "ДБЖ" : "Система",
                        Level = level,
                        Connected = true,
                        Charging = charging,
                        AutoKind = ups ? DeviceKind.Ups : DeviceKind.Laptop,
                        LastSeen = DateTime.Now
                    });
                }
            }
        }

        // ------------------------------------------------------------------ Xbox controllers
        static void ScanXInput(List<DeviceInfo> list)
        {
            for (int i = 0; i < 4; i++)
            {
                XINPUT_STATE st;
                if (Native.XInputGetState(i, out st) != 0) continue;
                XINPUT_BATTERY_INFORMATION bi;
                if (Native.XInputGetBatteryInformation(i, 0, out bi) != 0) continue;
                if (bi.BatteryType != 2 && bi.BatteryType != 3 && bi.BatteryType != 0xFF) continue; // wired / disconnected
                if (bi.BatteryType == 0xFF) continue;
                int[] map = { 5, 30, 65, 100 };
                list.Add(new DeviceInfo
                {
                    Id = "xinput:" + i,
                    Name = "Xbox-контролер " + (i + 1),
                    Source = "Xbox",
                    Level = map[Math.Min(3, (int)bi.BatteryLevel)],
                    Approximate = true,
                    Connected = true,
                    AutoKind = DeviceKind.Gamepad,
                    LastSeen = DateTime.Now
                });
            }
        }
    }

    public static class KindDetect
    {
        static bool Has(string s, params string[] keys)
        {
            foreach (var k in keys) if (s.Contains(k)) return true;
            return false;
        }

        public static DeviceKind Guess(string name, uint? cod, List<string> classes)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (Has(n, "buds", "airpods", "earbud", "tws", "freebuds", "pods", "earfun", "liberty", "elite ", "wf-", "ear (")) return DeviceKind.Earbuds;
            if (Has(n, "watch", "годинник", "gear s", "amazfit gtr", "fenix", "forerunner")) return DeviceKind.Watch;
            if (Has(n, " band", "mi band", "smart band", "fitbit", "whoop", "браслет")) return DeviceKind.FitnessBand;
            if (Has(n, "controller", "gamepad", "dualsense", "dualshock", "xbox", "joy-con", "8bitdo", "геймпад", "джойстик")) return DeviceKind.Gamepad;
            if (Has(n, "keyboard", "keys", "клав", "k380", "k810", "craft")) return Has(n, "mouse", "combo") ? DeviceKind.KeyboardMouse : DeviceKind.Keyboard;
            if (Has(n, "mouse", "mx master", "mx anywhere", "миш", "trackball")) return DeviceKind.Mouse;
            if (Has(n, "trackpad", "touchpad")) return DeviceKind.Touchpad;
            if (Has(n, "pencil", "stylus", " pen", "стилус")) return DeviceKind.Stylus;
            if (Has(n, "quest", "vr", "glasses", "окуляри", "ray-ban")) return DeviceKind.VrHeadset;
            if (Has(n, "airtag", "tile ", "smarttag", "tag")) return DeviceKind.Tracker;
            if (Has(n, "headphone", "навушн", "wh-", "qc35", "qc45", "quietcomfort", "momentum", "major", "studio")) return DeviceKind.Headphones;
            if (Has(n, "headset", "гарнітур", "hands-free")) return DeviceKind.Headset;
            if (Has(n, "speaker", "колонк", "jbl", "charge", "flip", "boom", "soundcore", "marshall", "soundlink", "sonos", "megaboom", "partybox")) return DeviceKind.Speaker;
            if (Has(n, "iphone", "galaxy s", "galaxy a", "galaxy z", "pixel", "redmi", "xiaomi", "phone", "телефон", "oneplus", "poco")) return DeviceKind.Phone;
            if (Has(n, "ipad", "galaxy tab", " tab ", "планшет")) return DeviceKind.Tablet;
            if (Has(n, "mic", "мікрофон")) return DeviceKind.Microphone;
            if (Has(n, "car", "авто", "sync", "carkit")) return DeviceKind.Car;
            if (Has(n, "power bank", "powerbank", "павербанк")) return DeviceKind.PowerBank;

            if (cod.HasValue)
            {
                uint major = (cod.Value >> 8) & 0x1F, minor = (cod.Value >> 2) & 0x3F;
                switch (major)
                {
                    case 1: return DeviceKind.Laptop;
                    case 2: return DeviceKind.Phone;
                    case 4:
                        switch (minor)
                        {
                            case 1: case 2: return DeviceKind.Headset;
                            case 4: return DeviceKind.Microphone;
                            case 5: case 7: return DeviceKind.Speaker;
                            case 6: return DeviceKind.Headphones;
                            case 8: return DeviceKind.Car;
                            case 12: case 13: return DeviceKind.Camera;
                            default: return DeviceKind.AudioWave;
                        }
                    case 5:
                        {
                            uint kb = minor & 0x30, sub = minor & 0x0F;
                            if (sub == 1 || sub == 2) return DeviceKind.Gamepad;
                            if (sub == 5) return DeviceKind.Stylus;
                            if (kb == 0x10) return DeviceKind.Keyboard;
                            if (kb == 0x20) return DeviceKind.Mouse;
                            if (kb == 0x30) return DeviceKind.KeyboardMouse;
                            break;
                        }
                    case 6: return DeviceKind.Printer;
                    case 7:
                        if (minor == 1) return DeviceKind.Watch;
                        if (minor == 4 || minor == 5) return DeviceKind.VrHeadset;
                        return DeviceKind.FitnessBand;
                    case 8: return DeviceKind.Gamepad;
                    case 9: return DeviceKind.FitnessBand;
                }
            }

            if (classes != null)
            {
                bool kb = classes.Contains("Keyboard"), ms = classes.Contains("Mouse");
                if (kb && ms) return DeviceKind.KeyboardMouse;
                if (kb) return DeviceKind.Keyboard;
                if (ms) return DeviceKind.Mouse;
                if (classes.Contains("AudioEndpoint") || classes.Contains("MEDIA")) return DeviceKind.Headphones;
            }
            return DeviceKind.Bluetooth;
        }
    }
}
