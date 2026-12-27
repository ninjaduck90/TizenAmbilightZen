using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using TizenAmbilight.Settings;

namespace TizenAmbilight
{
    /// <summary>
    /// The optional MQTT connection: the TV appears in Home Assistant by itself, as one device with a control for
    /// every light setting (MQTT discovery). Documented in docs/mqtt.md; keep topics and ids stable, or
    /// automations break.
    ///
    /// Built like <see cref="WebPanel"/> so that it cannot cost the light anything: off (the default) means no
    /// object, no thread, no socket. On, ONE thread at a low priority sleeps in the socket. The render
    /// loop and the sampler never call into it or wait for it.
    ///
    /// What the broker may do is what <see cref="WebSettings.MqttItems"/> lists: light settings, each checked
    /// again on the way in. Access (panel, API, MQTT itself, PIN, tokens, passwords) and the WLED address stay on the TV.
    /// </summary>
    public sealed class MqttBridge
    {
        public const int DefaultPort = 1883;
        public const string Root = "tizenambilightzen/";
        const string DiscoveryPrefix = "homeassistant/";
        const int TickMs = 1000;                // settings and status are compared this often
        const int BatchPauseMs = 100;           // after commands: a flood of them costs a fixed, small amount
        const int MaxBatch = 200;
        const int RateMs = 30000;               // the packet rate changes all the time; Home Assistant stores every value
        const int TestMs = 5 * 60000;           // nobody closes a page here, so a test pattern ends by itself
        const int RetryMinMs = 5000, RetryMaxMs = 60000;

        public sealed class Options
        {
            public string Host, User, Password, Id;
            public int Port;
            public bool Same(Options o)
            {
                return o != null && Host == o.Host && Port == o.Port && User == o.User && Password == o.Password && Id == o.Id;
            }
        }

        readonly Options _o;
        readonly WebSettings _settings;         // its own instance: used on this thread only, except Beat
        readonly Func<Dictionary<string, object>> _status;
        readonly Action<bool> _pause;
        readonly Action<string> _log;
        readonly string _base;
        readonly ManualResetEvent _stop = new ManualResetEvent(false);
        readonly Dictionary<string, string> _commands = new Dictionary<string, string>(StringComparer.Ordinal);
        volatile string _state = "Connecting...";
        volatile bool _done;
        DateTime _testUntil = DateTime.MinValue;

        /// <summary>For the row <i>Connection</i> in the Settings app.</summary>
        public string State { get { return _state; } }
        /// <summary>The thread has ended. A successor must wait for that: both would use the same id.</summary>
        public bool Done { get { return _done; } }
        public Options Config { get { return _o; } }

        MqttBridge(Options o, WebSettings settings, Func<Dictionary<string, object>> status, Action<bool> pause, Action<string> log)
        {
            _o = o; _settings = settings; _status = status; _pause = pause; _log = log;
            _base = Root + o.Id + "/";
        }

        /// <summary>What is missing before it can start, or "".</summary>
        public static string Problem(Options o)
        {
            if (!UserSettings.IsIPv4(o.Host)) return "Enter the broker's address first.";
            // user name and password travel unencrypted
            if (!WebPanel.IsLocalNetwork(IPAddress.Parse(o.Host))) return "The broker must be in your home network.";
            return "";
        }

        public static MqttBridge Start(Options o, WebSettings settings, Func<Dictionary<string, object>> status,
                                       Action<bool> pause, Action<string> log)
        {
            var b = new MqttBridge(o, settings, status, pause, log);
            var t = new Thread(b.Loop, 1024 * 1024);
            t.IsBackground = true;
            t.Name = "mqtt";
            t.Start();
            return b;
        }

        /// <summary>Ask the thread to say goodbye and end. Does not wait; see <see cref="Done"/>.</summary>
        public void Stop() { _stop.Set(); }

        public string Beat(DateTime now) { return _settings.Beat(now); }

        [DllImport("libc", EntryPoint = "setpriority")]
        static extern int SetPriority(int which, int who, int prio);

        // ================================================================ connection

        void Loop()
        {
            try { SetPriority(0, 0, 10); } catch { }    // see WebPanel.Loop
            int retry = RetryMinMs;
            string logged = null;
            while (!_stop.WaitOne(0))
            {
                bool refused = false;
                try
                {
                    using (MqttClient c = MqttClient.Connect(IPAddress.Parse(_o.Host), _o.Port, "ambzen-" + _o.Id, _o.User, _o.Password,
                                                             _base + "availability", "offline"))
                    {
                        _log("mqtt: connected");
                        logged = null;
                        retry = RetryMinMs;
                        Session(c);
                    }
                    break;
                }
                catch (Exception e)
                {
                    var me = e as MqttException;
                    refused = me != null && me.Refused;
                    _state = me != null ? me.Message : e is IOException || e is SocketException ? "Connection lost." : e.GetType().Name + ": " + e.Message;
                    if (_state != logged) _log("mqtt: " + _state);
                    logged = _state;
                }
                if (_stop.WaitOne(refused ? RetryMaxMs : retry)) break;
                retry = Math.Min(RetryMaxMs, retry * 2);
            }
            _done = true;
        }

        void Session(MqttClient c)
        {
            _commands.Clear();
            _settings.Set("_stopTests", "");            // one from before the connection broke must not come back
            c.Subscribe(_base + "set/+");
            string discovery = null, rev = null, state = null, status = null, shown = null;
            DateTime rateAt = DateTime.MinValue;
            long nextTick = 0;
            bool online = false;
            while (!_stop.WaitOne(0))
            {
                bool changed = Apply(c);
                if (changed || Environment.TickCount64 >= nextTick)
                {
                    nextTick = Environment.TickCount64 + TickMs;
                    DateTime now = DateTime.UtcNow;
                    _settings.HoldTest(now, now < _testUntil);
                    string r = _settings.Revision();
                    if (r != rev)
                    {
                        rev = r;
                        // before the state: a new range must be known when a value from it arrives
                        Publish(c, DiscoveryPrefix + "device/" + Root.TrimEnd('/') + "_" + _o.Id + "/config", Discovery(), ref discovery);
                        Publish(c, _base + "state", _settings.MqttState(), ref state);
                    }
                    // compared without the rate, which alone is worth a message only now and then
                    Dictionary<string, object> s = _status();
                    object fps;
                    s.TryGetValue("send_fps", out fps);
                    s.Remove("send_fps");
                    var d = new Dictionary<string, object>
                    {
                        { "text", _settings.StatusLine(s) }, { "paused", Is(s, "paused") ? 1 : 0 }, { "screen", Screen(s) },
                        { "source", Is(s, "output_enabled") && !Is(s, "paused") ? Text(s, "backend") : "" },
                        { "stop", Text(s, "last_stop").Length > 0 ? Text(s, "last_stop") : "None" },
                    };
                    string key = Json.ToJson(d);
                    d["rate"] = fps is double ? (object)(long)Math.Round((double)fps) : null;
                    d["mem"] = Memory(s, "app_mb");
                    d["free"] = Memory(s, "free_mb");
                    string full = Json.ToJson(d);
                    if (key != shown || (full != status && (now - rateAt).TotalMilliseconds >= RateMs) || now < rateAt)
                    {
                        shown = key;
                        rateAt = now;
                        Publish(c, _base + "status", full, ref status);
                    }
                    if (!online)
                    {
                        online = true;
                        c.Publish(_base + "availability", "online", true);
                        _state = "Connected.";
                    }
                }
                int wait = changed ? BatchPauseMs : (int)Math.Max(0, Math.Min(TickMs, nextTick - Environment.TickCount64));
                if (changed && _stop.WaitOne(wait)) break;
                if (!c.Wait(changed ? 0 : wait, Command)) continue;
                for (int i = 0; i < MaxBatch && c.Wait(0, Command); i++) { }
            }
            _state = "Off";
            c.Publish(_base + "availability", "offline", true);
            c.Disconnect();
            _log("mqtt: stopped");
        }

        static void Publish(MqttClient c, string topic, string payload, ref string last)
        {
            if (payload == last) return;
            c.Publish(topic, payload, true);
            last = payload;
        }

        static bool Is(Dictionary<string, object> s, string key) { object o; return s.TryGetValue(key, out o) && Equals(o, true); }
        static string Text(Dictionary<string, object> s, string key) { object o; return s.TryGetValue(key, out o) ? o as string ?? "" : ""; }
        static object Memory(Dictionary<string, object> s, string key) { object o; return s.TryGetValue(key, out o) && o is long && (long)o >= 0 ? o : null; }
        static string Screen(Dictionary<string, object> s)
        {
            string p = Text(s, "power");
            return p == "on" || p == "standby" ? p : "unknown";
        }

        // ================================================================ commands

        /// <summary>Only remembered here: of several values for one setting, the newest wins.</summary>
        void Command(string topic, string payload, bool retained)
        {
            // A retained command would be carried out again after every connection, maybe weeks later.
            if (retained || !topic.StartsWith(_base + "set/", StringComparison.Ordinal)) return;
            string name = topic.Substring(_base.Length + 4);
            if (name == PausedName || _settings.MqttItem(name) != null) _commands[name] = payload;
        }

        const string PausedName = "paused";

        bool Apply(MqttClient c)
        {
            if (_commands.Count == 0) return false;
            foreach (var kv in _commands)
            {
                string err;
                if (kv.Key == PausedName)
                {
                    err = kv.Value == "1" || kv.Value == "0" ? null : "Not a valid value";
                    if (err == null) _pause(kv.Value == "1");
                }
                else
                {
                    err = _settings.MqttSet(kv.Key, kv.Value);
                    if (err == null && _settings.IsTest(kv.Key)) _testUntil = DateTime.UtcNow.AddMilliseconds(TestMs);
                }
                _log("mqtt: " + kv.Key + (err == null ? " set" : " refused: " + err));
            }
            _commands.Clear();
            return true;
        }

        // ================================================================ discovery

        static Dictionary<string, object> Map(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        /// <summary>One message that describes the device and all its entities.</summary>
        string Discovery()
        {
            var parts = new Dictionary<string, object>();
            string avail = _base + "availability", state = _base + "state", status = _base + "status";
            foreach (WebSettings.MqttEntry e in _settings.MqttItems())
            {
                SettingItem it = e.Item;
                bool main = it.Key == WebSettings.OutputKey;
                string platform = it.Kind == ItemKind.Toggle ? "switch" : it.Kind == ItemKind.Number ? "number" : "select";
                var d = Map("p", platform, "uniq_id", _o.Id + "_" + e.Name, "def_ent_id", platform + ".tv_ambilightzen_" + Snake(e.Name),
                            "name", main ? "Ambilight" : e.Title, "stat_t", state, "val_tpl", "{{ value_json." + e.Name + " }}",
                            "cmd_t", _base + "set/" + e.Name);
                // Greyed out in the Settings app = not available here. Home Assistant takes either one availability for the
                // whole device or one per entity, never both, so every entity brings its own.
                if (it.BlockedBy == null) d["avty_t"] = avail;
                else
                {
                    d["avty"] = new object[] { Map("t", avail), Map("t", state, "val_tpl", "{{ 'offline' if '" + e.Name + "' in value_json.dim else 'online' }}") };
                    d["avty_mode"] = "all";
                }
                if (!main && !e.Style) d["ent_cat"] = "config";
                if (it.Kind == ItemKind.Toggle) { d["pl_on"] = "1"; d["pl_off"] = "0"; }
                else if (it.Kind == ItemKind.Choice) d["ops"] = it.ChoiceLabels;
                else
                {
                    d["min"] = it.Min; d["max"] = e.Max; d["step"] = it.Step;
                    if (it.Unit.Length > 0) d["unit_of_meas"] = it.Unit;
                    if ((e.Max - it.Min) / it.Step > 256) d["mode"] = "box";
                }
                parts[e.Name] = d;
            }
            parts[PausedName] = Map("p", "switch", "uniq_id", _o.Id + "_paused", "def_ent_id", "switch.tv_ambilightzen_paused", "name", "Ambilight Pause",
                "stat_t", status, "val_tpl", "{{ value_json.paused }}", "cmd_t", _base + "set/paused", "pl_on", "1", "pl_off", "0", "avty_t", avail);
            parts["text"] = Sensor("text", "Status", status, "text");
            parts["screen"] = Sensor("screen", "Screen", status, "screen");
            parts["rate"] = Sensor("rate", "Updates", status, "rate");
            ((Dictionary<string, object>)parts["rate"])["unit_of_meas"] = "/s";
            parts["memory"] = Sensor("memory", "Memory of the Service", status, "mem");
            parts["memory_free"] = Sensor("memory_free", "Free Memory of the TV", status, "free");
            foreach (string m in new[] { "memory", "memory_free" })
            {
                var p = (Dictionary<string, object>)parts[m];
                p["unit_of_meas"] = "MB"; p["stat_cla"] = "measurement";      // Home Assistant draws a curve
            }
            parts["last_stop"] = Sensor("last_stop", "Last Stop", status, "stop");
            parts["source"] = Sensor("source", "Picture Source in Use", status, "source");

            var dev = Map("ids", new object[] { Root.TrimEnd('/') + "_" + _o.Id }, "name", "TV AmbilightZen", "mf", "TizenAmbilightZen", "mdl", "Samsung TV");
            Dictionary<string, object> s = _status();
            string version = Text(s, "version"), url = _settings.PanelOn() ? Text(s, "web_url") : "";
            if (version.Length > 0) dev["sw"] = version;
            if (url.Length > 0) dev["cu"] = url;
            return Json.ToJson(Map("dev", dev, "o", Map("name", "TizenAmbilightZen", "sw", version, "url", "https://github.com/ninjaduck90/TizenAmbilightZen"),
                                   "cmps", parts));
        }

        Dictionary<string, object> Sensor(string name, string title, string topic, string field)
        {
            return Map("p", "sensor", "uniq_id", _o.Id + "_" + name, "def_ent_id", "sensor.tv_ambilightzen_" + name, "name", title,
                       "stat_t", topic, "val_tpl", "{{ value_json." + field + " }}", "ent_cat", "diagnostic", "avty_t", _base + "availability");
        }

        static string Snake(string s)
        {
            var b = new System.Text.StringBuilder();
            foreach (char c in s)
            {
                if (c >= 'A' && c <= 'Z') b.Append('_').Append((char)(c + 32));
                else b.Append(c);
            }
            return b.ToString();
        }
    }
}
