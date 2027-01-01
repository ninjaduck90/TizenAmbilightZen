using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Threading;
using TizenAmbilight.Settings;

namespace TizenAmbilight
{
    /// <summary>
    /// The settings menu for the web panel: the Settings app's own <see cref="SettingsModel"/>, so both show
    /// the same pages, ranges and texts and write the same settings.json, which the service applies live.
    /// Every incoming value is checked here again; the page in the browser is never trusted.
    ///
    /// Runs on the web panel's thread. Only <see cref="Beat"/> is called from another one.
    /// </summary>
    public sealed class WebSettings
    {
        const int TestAliveMs = 6000;           // a test pattern ends this long after the page last asked

        readonly string _dir, _defaults;
        readonly Func<Dictionary<string, object>> _status;
        SettingsModel _model;                   // built with the first login, not when the panel starts
        int _testChanges;
        DateTime _lastAsk = DateTime.MinValue;
        volatile string _beat;
        long _beatTicks;

        public WebSettings(string dir, string defaultsPath, Func<Dictionary<string, object>> status)
        {
            _dir = dir; _defaults = defaultsPath; _status = status;
        }

        SettingsModel Model
        {
            get
            {
                if (_model == null) _model = new SettingsModel(_dir, _defaults);
                else _model.Sync();
                return _model;
            }
        }

        /// <summary>Why a row can only be used on the TV, or null.</summary>
        static string TvOnly(string key)
        {
            switch (key)
            {
                case "_settleRetest": return "Only on the TV: the test needs a picture on the screen.";
                case "_restart": return "Only on the TV: the service cannot start itself again.";
                case "_apiNewToken": return "Only on the TV.";
                case "_import": return "Only on the TV.";
                case "_wledFind": return "Only on the TV.";
                case SettingsModel.WebPinKey: return "Shown and changed only on the TV.";
            }
            return null;
        }

        static bool Hidden(string key) { return key == SettingsModel.AdvancedKey || key == "_webInfo"; }

        // ================================================================ out

        /// <summary>Pages and rows, everything that never changes.</summary>
        public string Menu()
        {
            var pages = new List<object>();
            foreach (var c in Model.Categories)
            {
                var items = new List<object>();
                foreach (var it in c.Items)
                {
                    if (Hidden(it.Key)) continue;
                    var d = new Dictionary<string, object>
                    {
                        { "key", it.Key }, { "title", it.Title }, { "help", it.Help ?? "" },
                        { "kind", it.Kind.ToString().ToLowerInvariant() }, { "adv", it.Advanced },
                    };
                    string tv = TvOnly(it.Key);
                    if (tv != null) d["tv"] = tv;
                    if (it.Kind == ItemKind.Number)
                    {
                        d["min"] = it.Min; d["max"] = it.Max; d["step"] = it.Step; d["dec"] = (long)it.Decimals;
                        d["unit"] = it.Unit; d["gap"] = it.MinNonZero;
                        if (it.ZeroLabel != null) d["zero"] = it.ZeroLabel;
                    }
                    if (it.Secret) d["secret"] = true;
                    if (it.Kind == ItemKind.Choice) { d["choices"] = it.Choices; d["labels"] = it.ChoiceLabels; }
                    items.Add(d);
                }
                pages.Add(new Dictionary<string, object> { { "title", c.Title }, { "desc", c.Description ?? "" }, { "items", items } });
            }
            return Json.ToJson(pages);
        }

        string Rev(SettingsModel m) { return m.Revision + "/" + _testChanges; }

        /// <summary>key: [value, text shown, why it has no effect now (null = it has), maximum].</summary>
        public string Values()
        {
            SettingsModel m = Model;
            var v = new Dictionary<string, object>();
            foreach (var c in m.Categories)
                foreach (var it in c.Items)
                {
                    if (Hidden(it.Key) || TvOnly(it.Key) != null || it.Kind == ItemKind.Info || it.Kind == ItemKind.Action) continue;
                    object val = it.Kind == ItemKind.Toggle ? (object)m.GetToggle(it)
                               : it.Kind == ItemKind.Number ? (object)m.Clamp(it, m.GetNumber(it))
                               : it.Secret ? "" : m.GetString(it);        // a password never leaves the TV again
                    v[it.Key] = new object[] { val, m.Format(it), m.BlockOf(it)?.ToString(), m.MaxOf(it) };
                }
            return Json.ToJson(new Dictionary<string, object> { { "rev", Rev(m) }, { "values", v } });
        }

        /// <summary>What the page asks for every 2 s: the changing texts, and a revision that tells it when to
        /// fetch the values again. Also keeps a running test pattern alive.</summary>
        public string Status(DateTime now)
        {
            SettingsModel m = Model;
            // nobody was watching for a while: a test left on must not come back by itself
            if ((now - _lastAsk).TotalMilliseconds > TestAliveMs && TestBeat(m) != null) ClearTests(m);
            _lastAsk = now;
            KeepBeat(m, now);

            m.Status = _status();
            m.StatusFresh = true;
            var info = new Dictionary<string, object>();
            foreach (var c in m.Categories)
                foreach (var it in c.Items)
                    if (it.Kind == ItemKind.Info && !Hidden(it.Key)) info[it.Key] = m.Format(it);
            return Json.ToJson(new Dictionary<string, object> { { "rev", Rev(m) }, { "info", info }, { "test", TestBeat(m) != null } });
        }

        // ================================================================ in

        /// <summary>Check and store one value. Returns null, or what is wrong with it.</summary>
        public string Set(string key, string value)
        {
            SettingsModel m = Model;
            if (key == "_stopTests") { ClearTests(m); return null; }
            SettingItem it = m.Find(key);
            if (it == null || Hidden(key) || it.Kind == ItemKind.Info) return "Unknown setting";
            string tv = TvOnly(key);
            if (tv != null) return tv;
            m.SaveError = null;
            bool ok;
            switch (it.Kind)
            {
                case ItemKind.Toggle:
                    if (value != "0" && value != "1") return "Not a valid value";
                    ok = m.SetToggle(it, value == "1");
                    break;
                case ItemKind.Number:
                    double d;
                    if (!double.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out d) ||
                        double.IsNaN(d) || d < it.Min - 1e-9 || d > m.MaxOf(it) + 1e-9)
                        return "Allowed: " + SettingsModel.FormatNumber(it, it.Min) + " to " + SettingsModel.FormatNumber(it, m.MaxOf(it));
                    ok = m.SetNumber(it, d);
                    break;
                case ItemKind.Choice:
                    if (Array.IndexOf(it.Choices, value) < 0) return "Not a valid value";
                    ok = m.SetString(it, value);
                    break;
                case ItemKind.Ip:
                    // about 25 packets a second go there: never let a visitor aim them at the internet
                    if (!UserSettings.IsIPv4(value) || value.StartsWith("127.", StringComparison.Ordinal) ||
                        !WebPanel.IsLocalNetwork(IPAddress.Parse(value)))
                        return "Enter an address in your home network, for example 192.168.1.50";
                    ok = m.SetString(it, value);
                    break;
                case ItemKind.Text:
                    if (!UserSettings.IsText(value)) return "At most " + UserSettings.MaxText + " characters, no space at the start or end";
                    ok = m.SetString(it, value);
                    break;
                case ItemKind.Action:
                    if (key != "_reset") return "Unknown setting";
                    ok = m.Reset(true);
                    _testChanges++;
                    _beat = null;
                    break;
                default: return "Unknown setting";
            }
            if (!ok) return "Could not save: " + (m.SaveError ?? "unknown error");
            if (it.Transient)
            {
                // one test at a time: the one just switched on wins
                if (key == SettingsModel.TestKey && value == "1") m.SetString(m.Find(SettingsModel.SmoothTestKey), "0");
                if (key == SettingsModel.SmoothTestKey && value != "0") m.SetToggle(m.Find(SettingsModel.TestKey), false);
                _testChanges++;
                _lastAsk = DateTime.UtcNow;
                KeepBeat(m, _lastAsk);
            }
            return null;
        }

        // ================================================================ for WebApi

        public const string OutputKey = "outputEnabled";

        /// <summary>The Ambilight switch as stored.</summary>
        public bool OutputEnabled() { SettingsModel m = Model; return m.GetToggle(m.Find(OutputKey)); }

        /// <summary>Store the Ambilight switch. Automations repeat themselves: nothing is written when it is
        /// already there. Returns null, or what went wrong.</summary>
        public string SetOutput(bool on)
        {
            return OutputEnabled() == on ? null : Set(OutputKey, on ? "1" : "0");
        }

        // ================================================================ for MqttBridge

        /// <summary>One setting as the broker sees it.</summary>
        public sealed class MqttEntry
        {
            public SettingItem Item;
            public string Name, Title;          // topic and id; the text in Home Assistant
            public double Max;                  // now: the start position depends on the number of LEDs
            public bool Style;                  // one of the few most people want
        }

        /// <summary>Everything that decides who gets in or where the light is sent stays with the TV and the panel.</summary>
        static bool Access(SettingItem it)
        {
            return it.Kind == ItemKind.Ip || it.Kind == ItemKind.Pin || it.Kind == ItemKind.Text || it.Secret ||
                   it.Key == SettingsModel.WebPanelKey || it.Key == SettingsModel.LocalApiKey ||
                   it.Key.StartsWith("mqtt", StringComparison.Ordinal);
        }

        static bool OnMqtt(SettingItem it)
        {
            return (it.Kind == ItemKind.Toggle || it.Kind == ItemKind.Number || it.Kind == ItemKind.Choice) &&
                   !Hidden(it.Key) && TvOnly(it.Key) == null && !Access(it);
        }

        static string MqttName(SettingItem it) { return it.Key.TrimStart('_'); }

        /// <summary>Every setting that may be changed through the broker. A new one in the model appears by itself.</summary>
        public List<MqttEntry> MqttItems()
        {
            SettingsModel m = Model;
            var list = new List<MqttEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in m.Categories)
                foreach (var it in c.Items)
                {
                    if (!OnMqtt(it) || !seen.Add(it.Key)) continue;     // Edge Depth is on two pages
                    string zero = it.ZeroLabel ?? (m.ZeroIsAuto(it) ? "Auto" : null);
                    list.Add(new MqttEntry
                    {
                        Item = it, Name = MqttName(it), Max = m.MaxOf(it),
                        Title = c.Title + ": " + it.Title + (it.Kind == ItemKind.Number && zero != null ? " (0 = " + zero + ")" : ""),
                        Style = it.Key == "colourPreset" || it.Key == "videoPreset" || it.Key == "ppiPreset",
                    });
                }
            return list;
        }

        public SettingItem MqttItem(string name)
        {
            foreach (var c in Model.Categories)
                foreach (var it in c.Items)
                    if (MqttName(it) == name && OnMqtt(it)) return it;
            return null;
        }

        /// <summary>All values in one message, and which settings have no effect now.</summary>
        public string MqttState()
        {
            SettingsModel m = Model;
            var v = new Dictionary<string, object>();
            var dim = new List<string>();
            foreach (MqttEntry e in MqttItems())
            {
                SettingItem it = e.Item;
                if (it.Kind == ItemKind.Toggle) v[e.Name] = m.GetToggle(it) ? 1 : 0;
                else if (it.Kind == ItemKind.Number) v[e.Name] = m.Clamp(it, m.GetNumber(it));
                else v[e.Name] = Array.IndexOf(it.Choices, m.GetString(it)) < 0 ? null : m.Format(it);
                if (m.BlockOf(it) != null) dim.Add(e.Name);
            }
            v["dim"] = dim;
            return Json.ToJson(v);
        }

        /// <summary>Store one value; choices go by the text shown. Automations repeat themselves: a value that is
        /// already there is not written again. Returns null, or what is wrong with it.</summary>
        public string MqttSet(string name, string value)
        {
            SettingItem it = MqttItem(name);
            if (it == null) return "Unknown setting";
            SettingsModel m = Model;
            double d;
            if (it.Kind == ItemKind.Choice)
            {
                int i = Array.IndexOf(it.ChoiceLabels, value);
                if (i >= 0) value = it.Choices[i];
                if (value == m.GetString(it)) return null;
            }
            else if (it.Kind == ItemKind.Toggle ? value == (m.GetToggle(it) ? "1" : "0")
                     : double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && Math.Abs(d - m.GetNumber(it)) < 1e-9) return null;
            return Set(it.Key, value);
        }

        public bool IsTest(string name) { SettingItem it = MqttItem(name); return it != null && it.Transient; }

        /// <summary>Changes whenever a value does.</summary>
        public string Revision() { return Rev(Model); }

        public bool PanelOn() { SettingsModel m = Model; return m.GetToggle(m.Find(SettingsModel.WebPanelKey)); }

        /// <summary>The Status row's text for this state.</summary>
        public string StatusLine(Dictionary<string, object> status)
        {
            SettingsModel m = Model;
            m.Status = status;
            m.StatusFresh = true;
            return m.Format(m.Find("_status"));
        }

        /// <summary>Keep a running test pattern alive, or end it.</summary>
        public void HoldTest(DateTime now, bool alive)
        {
            SettingsModel m = Model;
            if (!alive && TestBeat(m) != null) ClearTests(m);
            KeepBeat(m, now);
        }

        // ================================================================ test patterns

        static string TestBeat(SettingsModel m)
        {
            string s = m.GetString(m.Find(SettingsModel.SmoothTestKey));
            if (s != "0") return UserSettings.HeartbeatSmooth + s;
            return m.GetToggle(m.Find(SettingsModel.TestKey)) ? UserSettings.HeartbeatTest : null;
        }

        void ClearTests(SettingsModel m)
        {
            m.SetString(m.Find(SettingsModel.SmoothTestKey), "0");
            m.SetToggle(m.Find(SettingsModel.TestKey), false);
            _testChanges++;
            _beat = null;
        }

        void KeepBeat(SettingsModel m, DateTime now)
        {
            Interlocked.Exchange(ref _beatTicks, now.Ticks);
            _beat = TestBeat(m);
        }

        /// <summary>The test pattern the page wants, in the words of the Settings app's heartbeat file, or null.
        /// Called by the I/O worker; costs nothing while no test runs.</summary>
        public string Beat(DateTime now)
        {
            string b = _beat;
            if (b == null) return null;
            double age = (now.Ticks - Interlocked.Read(ref _beatTicks)) / (double)TimeSpan.TicksPerMillisecond;
            return age >= -TestAliveMs && age <= TestAliveMs ? b : null;
        }
    }
}
