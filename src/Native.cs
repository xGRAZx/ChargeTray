using System;
using System.Runtime.InteropServices;
using System.Text;

namespace ChargeTray
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
        public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct XINPUT_BATTERY_INFORMATION
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public ushort wButtons;
        public byte bLeftTrigger, bRightTrigger;
        public short sThumbLX, sThumbLY, sThumbRX, sThumbRY;
    }

    internal static class Native
    {
        public const uint DIGCF_PRESENT = 0x2;
        public const uint DIGCF_ALLCLASSES = 0x4;
        public const uint DIGCF_DEVICEINTERFACE = 0x10;

        public const uint DEVPROP_TYPE_BYTE = 0x3;
        public const uint DEVPROP_TYPE_UINT32 = 0x7;
        public const uint DEVPROP_TYPE_FILETIME = 0x10;
        public const uint DEVPROP_TYPE_BOOLEAN = 0x11;
        public const uint DEVPROP_TYPE_STRING = 0x12;

        public static readonly DEVPROPKEY PKEY_Battery = new DEVPROPKEY("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
        public static readonly DEVPROPKEY PKEY_FriendlyName = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
        public static readonly DEVPROPKEY PKEY_DeviceDesc = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
        public static readonly DEVPROPKEY PKEY_Class = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 9);
        public static readonly DEVPROPKEY PKEY_IsPresent = new DEVPROPKEY("540b947e-8b40-45bc-a8a2-6a0b894cbda2", 5);
        public static readonly DEVPROPKEY PKEY_IsConnected = new DEVPROPKEY("83DA6326-97A6-4088-9453-A1923F573B29", 15);
        public static readonly DEVPROPKEY PKEY_BthClassOfDevice = new DEVPROPKEY("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A", 4);
        public static readonly DEVPROPKEY PKEY_BthLastConnected = new DEVPROPKEY("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A", 5);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int required);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key,
            out uint propType, byte[] buffer, uint bufferSize, out uint requiredSize, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid interfaceGuid, uint index, ref SP_DEVICE_INTERFACE_DATA data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail,
            uint detailSize, out uint requiredSize, ref SP_DEVINFO_DATA devInfo);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr h);

        [DllImport("BluetoothApis.dll")]
        public static extern int BluetoothGATTGetServices(IntPtr hDevice, ushort count, IntPtr services, out ushort actual, uint flags);

        [DllImport("BluetoothApis.dll")]
        public static extern int BluetoothGATTGetCharacteristics(IntPtr hDevice, IntPtr service, ushort count, IntPtr chars, out ushort actual, uint flags);

        [DllImport("BluetoothApis.dll")]
        public static extern int BluetoothGATTGetCharacteristicValue(IntPtr hDevice, IntPtr characteristic, uint valueSize, IntPtr value, out ushort required, uint flags);

        [DllImport("xinput1_4.dll")]
        public static extern int XInputGetBatteryInformation(int userIndex, byte devType, out XINPUT_BATTERY_INFORMATION info);

        [DllImport("xinput1_4.dll")]
        public static extern int XInputGetState(int userIndex, out XINPUT_STATE state);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr h);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr h);

        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int processId);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void RoundCorners(IntPtr hwnd)
        {
            try
            {
                int pref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref pref, 4);
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, 4); // immersive dark mode
            }
            catch { }
        }

        // ---------- typed property helpers ----------
        public static byte[] GetProp(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key, out uint type)
        {
            uint req;
            type = 0;
            byte[] buf = new byte[512];
            if (SetupDiGetDevicePropertyW(set, ref d, ref key, out type, buf, (uint)buf.Length, out req, 0))
            {
                if (req < buf.Length) Array.Resize(ref buf, (int)req);
                return buf;
            }
            if (req > buf.Length && req < 65536)
            {
                buf = new byte[req];
                if (SetupDiGetDevicePropertyW(set, ref d, ref key, out type, buf, (uint)buf.Length, out req, 0))
                    return buf;
            }
            return null;
        }

        public static string GetString(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key)
        {
            uint t;
            var b = GetProp(set, ref d, key, out t);
            if (b == null || t != DEVPROP_TYPE_STRING) return null;
            return Encoding.Unicode.GetString(b).TrimEnd('\0');
        }

        public static bool? GetBool(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key)
        {
            uint t;
            var b = GetProp(set, ref d, key, out t);
            if (b == null || t != DEVPROP_TYPE_BOOLEAN || b.Length < 1) return null;
            return b[0] != 0;
        }

        public static int? GetByte(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key)
        {
            uint t;
            var b = GetProp(set, ref d, key, out t);
            if (b == null || b.Length < 1) return null;
            if (t == DEVPROP_TYPE_BYTE) return b[0];
            if (t == DEVPROP_TYPE_UINT32 && b.Length >= 4) return (int)BitConverter.ToUInt32(b, 0);
            return null;
        }

        public static uint? GetUInt(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key)
        {
            uint t;
            var b = GetProp(set, ref d, key, out t);
            if (b == null || t != DEVPROP_TYPE_UINT32 || b.Length < 4) return null;
            return BitConverter.ToUInt32(b, 0);
        }

        public static DateTime? GetFileTime(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key)
        {
            uint t;
            var b = GetProp(set, ref d, key, out t);
            if (b == null || t != DEVPROP_TYPE_FILETIME || b.Length < 8) return null;
            long ft = BitConverter.ToInt64(b, 0);
            if (ft <= 0) return null;
            try { return DateTime.FromFileTimeUtc(ft).ToLocalTime(); } catch { return null; }
        }

        public static string GetInstanceId(IntPtr set, ref SP_DEVINFO_DATA d)
        {
            var sb = new StringBuilder(512);
            int req;
            if (SetupDiGetDeviceInstanceIdW(set, ref d, sb, sb.Capacity, out req)) return sb.ToString();
            return null;
        }
    }
}
