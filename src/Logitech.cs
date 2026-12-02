using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace ChargeTray
{
    /// <summary>
    /// Logitech LIGHTSPEED / Bluetooth devices managed by Logitech G HUB. Windows does not know their
    /// charge, but G HUB serves it on a local WebSocket (ws://localhost:9010).
    /// </summary>
    public static class LogitechGHub
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };

        public static void Scan(List<DeviceInfo> list)
        {
            if (System.Diagnostics.Process.GetProcessesByName("lghub_agent").Length == 0) return;
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6)))
            using (var ws = new ClientWebSocket())
            {
                ws.Options.AddSubProtocol("json");
                ws.Options.SetRequestHeader("Origin", "file://");
                ws.ConnectAsync(new Uri("ws://localhost:9010"), cts.Token).Wait();

                Send(ws, "/devices/list", cts.Token);
                var devices = new Dictionary<string, Dictionary<string, object>>();
                var batteries = new Dictionary<string, Dictionary<string, object>>();
                int waiting = -1;
                while (waiting != 0 && !cts.IsCancellationRequested)
                {
                    var msg = Receive(ws, cts.Token);
                    if (msg == null) break;
                    string path = Str(msg, "path");
                    var payload = msg.ContainsKey("payload") ? msg["payload"] as Dictionary<string, object> : null;
                    if (path == "/devices/list" && payload != null)
                    {
                        waiting = 0;
                        var infos = payload.ContainsKey("deviceInfos") ? payload["deviceInfos"] as IEnumerable : null;
                        if (infos == null) break;
                        foreach (object o in infos)
                        {
                            var d = o as Dictionary<string, object>;
                            if (d == null) continue;
                            var caps = d.ContainsKey("capabilities") ? d["capabilities"] as Dictionary<string, object> : null;
                            if (caps == null || !(caps.ContainsKey("hasBatteryStatus") && true.Equals(caps["hasBatteryStatus"]))) continue;
                            string id = Str(d, "id");
                            devices[id] = d;
                            Send(ws, "/battery/" + id + "/state", cts.Token);
                            waiting++;
                        }
                    }
                    else if (path != null && path.StartsWith("/battery/") && path.EndsWith("/state"))
                    {
                        waiting--;
                        if (payload != null && payload.ContainsKey("deviceId")) batteries[Str(payload, "deviceId")] = payload;
                    }
                }
                try { ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).Wait(1000); } catch { }

                foreach (var kv in devices)
                {
                    Dictionary<string, object> b;
                    bool has = batteries.TryGetValue(kv.Key, out b) && b.ContainsKey("percentage");
                    if (!has) continue; // switched off: G HUB has no current value
                    var d = kv.Value;
                    string name = Str(d, "displayName") ?? Str(d, "extendedDisplayName") ?? "Logitech";
                    string model = Str(d, "modelId") ?? Str(d, "id");
                    double hours = Num(b, "mileage");
                    list.Add(new DeviceInfo
                    {
                        Id = "logi:" + model + ":" + name,
                        Name = name.StartsWith("Logitech", StringComparison.OrdinalIgnoreCase) ? name : "Logitech " + name,
                        Source = "Logitech",
                        Level = Math.Max(0, Math.Min(100, (int)Math.Round(Num(b, "percentage")))),
                        Charging = true.Equals(b.ContainsKey("charging") ? b["charging"] : null),
                        Connected = true,
                        HoursLeft = hours > 0 ? (double?)hours : null,
                        AutoKind = KindFor(Str(d, "deviceType"), name),
                        LastSeen = DateTime.Now
                    });
                }
            }
        }

        static DeviceKind KindFor(string type, string name)
        {
            switch ((type ?? "").ToUpperInvariant())
            {
                case "HEADSET": return DeviceKind.Headset;
                case "MOUSE": return DeviceKind.Mouse;
                case "KEYBOARD": return DeviceKind.Keyboard;
                case "SPEAKER": return DeviceKind.Speaker;
                case "CONTROLLER": case "GAMEPAD": return DeviceKind.Gamepad;
                case "MICROPHONE": return DeviceKind.Microphone;
                case "WEBCAM": case "CAMERA": return DeviceKind.Camera;
            }
            return KindDetect.Guess(name, null, null);
        }

        static void Send(ClientWebSocket ws, string path, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes(Json.Serialize(new Dictionary<string, object> { { "msgId", "" }, { "verb", "GET" }, { "path", path } }));
            ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct).Wait();
        }

        static Dictionary<string, object> Receive(ClientWebSocket ws, CancellationToken ct)
        {
            var buf = new byte[65536];
            var sb = new StringBuilder();
            WebSocketReceiveResult r;
            do
            {
                var t = ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                try { t.Wait(); } catch { return null; }
                r = t.Result;
                if (r.MessageType == WebSocketMessageType.Close) return null;
                sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
            } while (!r.EndOfMessage);
            try { return Json.DeserializeObject(sb.ToString()) as Dictionary<string, object>; } catch { return new Dictionary<string, object>(); }
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v; return d != null && d.TryGetValue(k, out v) && v != null ? v.ToString() : null;
        }

        static double Num(Dictionary<string, object> d, string k)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || v == null) return 0;
            try { return Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); } catch { return 0; }
        }
    }
}
