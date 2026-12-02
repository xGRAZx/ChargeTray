using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace ChargeTray
{
    public enum DeviceKind
    {
        Auto = 0,
        Bluetooth, Headphones, Headset, Earbuds, Speaker, AudioWave, MusicPlayer, Microphone,
        Mouse, Keyboard, KeyboardMouse, Touchpad, Gamepad, Stylus,
        Phone, Tablet, Laptop, Monitor, Camera,
        Watch, FitnessBand, VrHeadset, Tracker,
        SmartHome, Lamp, Printer, Car, PowerBank, Ups, Usb, Other
    }

    /// <summary>Glyph codes in the embedded Material Icons font (Google, Apache 2.0).</summary>
    public static class Mi
    {
        public const char Battery = (char)0xE1A4, BatteryCharging = (char)0xE1A3, Bolt = (char)0xEA0B;
    }

    public sealed class KindInfo
    {
        public DeviceKind Kind;
        public string Label;
        public char Glyph;
        public KindInfo(DeviceKind k, string label, int glyph) { Kind = k; Label = label; Glyph = (char)glyph; }
    }

    public static class Kinds
    {
        public static readonly KindInfo[] All =
        {
            new KindInfo(DeviceKind.Bluetooth,     "Bluetooth",        0xE1A7),
            new KindInfo(DeviceKind.Headphones,    "Навушники",        0xF01F),
            new KindInfo(DeviceKind.Headset,       "Гарнітура",        0xE311),
            new KindInfo(DeviceKind.Earbuds,       "TWS-навушники",    0xF003),
            new KindInfo(DeviceKind.Speaker,       "Колонка",          0xE32D),
            new KindInfo(DeviceKind.AudioWave,     "Аудіо",            0xE1B8),
            new KindInfo(DeviceKind.MusicPlayer,   "Плеєр",            0xE405),
            new KindInfo(DeviceKind.Microphone,    "Мікрофон",         0xE029),
            new KindInfo(DeviceKind.Mouse,         "Мишка",            0xE323),
            new KindInfo(DeviceKind.Keyboard,      "Клавіатура",       0xE312),
            new KindInfo(DeviceKind.KeyboardMouse, "Клавіатура+миша",  0xE1B1),
            new KindInfo(DeviceKind.Touchpad,      "Тачпад",           0xE913),
            new KindInfo(DeviceKind.Gamepad,       "Геймпад",          0xEA28),
            new KindInfo(DeviceKind.Stylus,        "Стилус",           0xE746),
            new KindInfo(DeviceKind.Phone,         "Телефон",          0xE32C),
            new KindInfo(DeviceKind.Tablet,        "Планшет",          0xE330),
            new KindInfo(DeviceKind.Laptop,        "Ноутбук",          0xE31E),
            new KindInfo(DeviceKind.Monitor,       "Монітор / ТВ",     0xEF5B),
            new KindInfo(DeviceKind.Camera,        "Камера",           0xE412),
            new KindInfo(DeviceKind.Watch,         "Годинник",         0xE334),
            new KindInfo(DeviceKind.FitnessBand,   "Фітнес-браслет",   0xEAA2),
            new KindInfo(DeviceKind.VrHeadset,     "VR / окуляри",     0xE9FE),
            new KindInfo(DeviceKind.Tracker,       "Трекер / мітка",   0xE0C8),
            new KindInfo(DeviceKind.SmartHome,     "Розумний дім",     0xE88A),
            new KindInfo(DeviceKind.Lamp,          "Лампа",            0xE0F0),
            new KindInfo(DeviceKind.Printer,       "Принтер",          0xE8AD),
            new KindInfo(DeviceKind.Car,           "Авто",             0xE531),
            new KindInfo(DeviceKind.PowerBank,     "Павербанк",        0xE1A3),
            new KindInfo(DeviceKind.Ups,           "ДБЖ / UPS",        0xE63C),
            new KindInfo(DeviceKind.Usb,           "USB-пристрій",     0xE1E0),
            new KindInfo(DeviceKind.Other,         "Інше",             0xE337),
        };

        public static KindInfo Get(DeviceKind k)
        {
            foreach (var i in All) if (i.Kind == k) return i;
            return All[0];
        }
    }

    /// <summary>A device found during a scan (runtime only).</summary>
    public sealed class DeviceInfo
    {
        public string Id;            // stable key, e.g. "bt:001A7DDA7113"
        public string Name;
        public string Source;        // "Bluetooth", "Bluetooth LE", "Система", "Xbox"
        public int? Level;           // 0..100
        public bool Connected;
        public bool Charging;
        public bool Approximate;     // XInput gives only 4 steps
        public DeviceKind AutoKind = DeviceKind.Bluetooth;
        public DateTime? LastSeen;
        public bool FromCache;       // level is the last known value
        public double? HoursLeft;    // estimated runtime, when the source knows it (Logitech G HUB)
    }

    [DataContract]
    public sealed class DeviceSettings
    {
        [DataMember] public string Id;
        [DataMember] public string CustomName;
        [DataMember] public DeviceKind Kind;          // Auto = detect
        [DataMember] public bool PinToTray;       // keep an icon in the tray even when offline
        [DataMember] public bool TrayHidden;      // per-device mode: no tray icon for this device
        [DataMember] public int TrayUid;          // stable icon id, so Windows remembers "show on taskbar"
        [DataMember] public bool Hidden;
        [DataMember] public bool NotifyLow;
        // cache of last known state, so offline devices keep showing a value
        [DataMember] public string LastName;
        [DataMember] public string LastSource;
        [DataMember] public int LastLevel;
        [DataMember] public DeviceKind LastAutoKind;
        [DataMember] public DateTime? LastSeen;
        [DataMember] public bool LastApprox;

        // the JSON reader does not run constructors, so defaults are set here for both paths
        public DeviceSettings() { Init(); }
        [OnDeserializing] void OnDeserializing(StreamingContext c) { Init(); }
        void Init() { NotifyLow = true; LastLevel = -1; }
    }

    public enum TrayStyle { Percent = 0, Ring = 1, IconBar = 2, Overlay = 3, Badge = 4 }
    public enum PanelStyle { Rings = 0, Bars = 1, Plain = 2 }

    [DataContract]
    public sealed class AppSettings
    {
        const int CurrentVersion = 3;
        [DataMember] public int Version;
        [DataMember] public int RefreshSeconds;
        [DataMember] public int LowThreshold;
        [DataMember] public bool Notifications;
        [DataMember] public bool ShowOffline;
        [DataMember] public bool PerDeviceIcons;       // one tray icon per device (default) or one shared icon
        [DataMember] public bool KeepVisible;          // show our icons on the taskbar, not under the ^ arrow
        [DataMember] public TrayStyle MainStyle;       // shared icon
        [DataMember] public TrayStyle PinnedStyle;     // per-device icons
        [DataMember] public bool ColoredTrayText;
        [DataMember] public string PrimaryId;          // null = device with lowest charge
        [DataMember] public bool TaskbarPanel;         // one panel on the taskbar with every active device
        [DataMember] public PanelStyle PanelStyle;
        [DataMember] public bool TrayIconWithPanel;    // keep the app icon in the tray while the panel is shown
        [DataMember] public bool AutoUpdate;           // look for a new GitHub release and offer it
        [DataMember] public string SkipVersion;        // release tag the user chose to skip
        [DataMember] public List<DeviceSettings> Devices;

        public AppSettings() { Init(); Version = CurrentVersion; }
        [OnDeserializing] void OnDeserializing(StreamingContext c) { Init(); Version = 0; }
        void Init()
        {
            RefreshSeconds = 60; LowThreshold = 20; Notifications = true; ShowOffline = true;
            PerDeviceIcons = true; KeepVisible = true;
            TaskbarPanel = true; PanelStyle = PanelStyle.Rings;
            AutoUpdate = true;
            MainStyle = TrayStyle.Percent; PinnedStyle = TrayStyle.Overlay;
            Devices = new List<DeviceSettings>();
        }

        public static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChargeTray"); }
        }
        static string FilePath { get { return Path.Combine(Folder, "settings.json"); } }

        public DeviceSettings For(string id, bool create)
        {
            foreach (var d in Devices) if (d.Id == id) return d;
            if (!create) return null;
            var n = new DeviceSettings { Id = id };
            Devices.Add(n);
            return n;
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    using (var fs = File.OpenRead(FilePath))
                    {
                        var s = (AppSettings)new DataContractJsonSerializer(typeof(AppSettings)).ReadObject(fs);
                        if (s.Devices == null) s.Devices = new List<DeviceSettings>();
                        if (s.RefreshSeconds < 5) s.RefreshSeconds = 60;
                        if (s.Version < 2)
                        {
                            // v1 had no per-device mode: move existing installs to the new defaults
                            s.PerDeviceIcons = true; s.KeepVisible = true; s.PinnedStyle = TrayStyle.Overlay;
                        }
                        if (s.Version < 3)
                        {
                            // v3: devices are shown on one taskbar panel instead of separate tray icons
                            s.TaskbarPanel = true; s.PanelStyle = PanelStyle.Rings;
                        }
                        s.Version = CurrentVersion;
                        return s;
                    }
                }
            }
            catch { }
            return new AppSettings();
        }

        public bool NoSave;

        public void Save()
        {
            if (NoSave) return;
            try
            {
                Directory.CreateDirectory(Folder);
                string tmp = FilePath + ".tmp";
                using (var fs = File.Create(tmp))
                    new DataContractJsonSerializer(typeof(AppSettings)).WriteObject(fs, this);
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
            }
            catch { }
        }
    }
}
