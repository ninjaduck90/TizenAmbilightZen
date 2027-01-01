using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace TizenAmbilight.Settings
{
    public enum ItemKind { Toggle, Number, Choice, Ip, Pin, Text, Action, Info }

    /// <summary>One row of the settings menu. Numbers are shown in display units; <see cref="Scale"/>
    /// converts to the stored unit (staleMs is shown in seconds and stored in milliseconds).</summary>
    public sealed class SettingItem
    {
        public string Key, Title, Help;
        public ItemKind Kind;
        public double Min, Max, Step = 1, BigStep = 10, Default, Scale = 1;
        public int Decimals;
        public string Unit = "";
        public double MinNonZero;                   // values between 0 and this do not exist (0 = no such gap)
        public string ZeroLabel;                    // shown instead of 0 ("Auto", "Off", ...)
        public string[] Choices, ChoiceLabels;
        public string DefaultChoice;
        public bool Secret;                         // never shown again, only whether it is set
        public bool Transient;                      // never written to settings.json
        public Func<SettingsModel, string> Info;    // Info rows: computed text
        public Func<SettingsModel, double> DynamicMax;
        public Func<SettingsModel, Block> BlockedBy; // greyed out (no effect now): why; null = in use
        public bool Advanced;                       // only shown while the page's "Show Advanced Settings" is on
    }

    /// <summary>Why a setting has no effect right now, and what to do to use it.</summary>
    public sealed class Block
    {
        public readonly string Why, Fix;
        public Block(string why, string fix) { Why = why; Fix = fix; }
        public override string ToString() { return Why + ". " + Fix; }
    }

    public sealed class Category
    {
        public string Title, Description;
        public List<SettingItem> Items = new List<SettingItem>();
    }

    /// <summary>
    /// The settings menu and its values. Reads the same layers the service reads (bundled
    /// <c>res/config.json</c>, then the user layer <c>settings.json</c>) through the shared
    /// <see cref="ConfigFile"/>, and writes every change straight to <c>settings.json</c> with an atomic
    /// replace, so a value is stored the moment it is changed, as on the TV's own settings menu.
    ///
    /// Defaults here MUST match <c>Ambilight.ReadConfig</c>; they are only shown when neither file sets
    /// the key, and the harness checks the important ones.
    /// </summary>
    public sealed class SettingsModel
    {
        public const string TestKey = "_edgeTest";
        public const string SmoothTestKey = "_smoothTest";
        public const string WebPanelKey = "webPanel", WebPinKey = "webPin";
        public const string LocalApiKey = "apiEnabled", ApiTokenKey = "apiToken";
        public const string MqttKey = "mqttEnabled", MqttIdKey = "mqttId";
        public const int MaxLeds = 490;             // WledOutput.MaxDrgbLeds
        public const int DefaultZones = 73;         // Ambilight.DefaultZoneCount

        public readonly string SettingsPath, ConfigPath;
        public readonly List<Category> Categories;
        readonly ConfigLayers _cfg = new ConfigLayers();
        Dictionary<string, object> _user;
        readonly Dictionary<string, double> _transient = new Dictionary<string, double>(StringComparer.Ordinal);
        readonly Dictionary<string, string> _transientText = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Last save error, or null. Shown to the user; a failed save must not be silent.</summary>
        public string SaveError;

        /// <summary>Status snapshot from the service (status.json), refreshed by the app.</summary>
        public Dictionary<string, object> Status = new Dictionary<string, object>(StringComparer.Ordinal);
        public bool StatusFresh;
        /// <summary>The service's last startup error (service-error.txt) while it is not reporting.</summary>
        public string ServiceError;
        public DateTime OpenedUtc = DateTime.UtcNow;
        /// <summary>Set by the app when it asked the service to restart: the status says so meanwhile.</summary>
        public DateTime RestartingUntilUtc = DateTime.MinValue;

        /// <param name="dataDir">Directory holding settings.json (shared with the service).</param>
        /// <param name="defaultsPath">The service's bundled config (defaults.json, published by the
        /// service): the values shown when the user has not set one, and what Reset returns to.</param>
        public SettingsModel(string dataDir, string defaultsPath)
        {
            SettingsPath = Path.Combine(dataDir ?? "", UserSettings.FileName);
            ConfigPath = defaultsPath;
            Reload();
            Categories = Build();
        }

        public void Reload()
        {
            _cfg.Values = UserSettings.Read(ConfigPath);
            Revision = Signature();
            _user = UserSettings.Read(SettingsPath);
            _cfg.User = _user;
        }

        /// <summary>Changes whenever settings.json does.</summary>
        public string Revision { get; private set; }

        string Signature()
        {
            var fi = new FileInfo(SettingsPath);
            return fi.Exists ? fi.LastWriteTimeUtc.Ticks + ":" + fi.Length : "";
        }

        /// <summary>Take over what the other side (TV app or web panel) saved meanwhile. Called before every
        /// change too, so that saving one value never brings back old values of the others. An unreadable
        /// file changes nothing here.</summary>
        public bool Sync()
        {
            try
            {
                string sig = Signature();
                if (sig == Revision) return false;
                _user = sig.Length == 0 ? new Dictionary<string, object>(StringComparer.Ordinal)
                                        : ConfigFile.Parse(File.ReadAllText(SettingsPath));
                _cfg.User = _user;
                Revision = sig;
                return true;
            }
            catch { return false; }
        }

        public bool HasUserValues { get { return _user.Count > 0; } }

        /// <summary>settings.json of the original TizenAmbilight (package dev.ritwickverma.TizenAmbilight),
        /// set by the app. Readable when both packages are signed with the same author certificate.</summary>
        public string LegacySettingsPath;

        public bool HasLegacySettings
        {
            get
            {
                try { return !string.IsNullOrEmpty(LegacySettingsPath) && File.Exists(LegacySettingsPath); }
                catch { return false; }
            }
        }

        /// <summary>No valid WLED address yet: the first start of a fresh install.</summary>
        public bool NeedsSetup
        {
            get { var ip = Find("wledIp"); return ip != null && !UserSettings.IsIPv4(GetString(ip)); }
        }

        /// <summary>Copy every value from the original app's settings.json over the current ones.
        /// Returns how many values were taken, or -1 if nothing could be read or saved.</summary>
        public int ImportLegacy()
        {
            Dictionary<string, object> old;
            try { old = HasLegacySettings ? UserSettings.Read(LegacySettingsPath) : null; }
            catch (Exception e) { SaveError = e.Message; return -1; }
            if (old == null || old.Count == 0) return -1;
            int n = 0;
            foreach (var kv in old)
            {
                if (kv.Key == TestKey || kv.Key == SmoothTestKey) continue;
                _user[kv.Key] = kv.Value;
                n++;
            }
            return Save() ? n : -1;
        }

        // ================================================================ values

        // Values a preset puts in force; MUST match the presets in Ambilight.ReadConfig. Shown in
        // place of the stored value while that preset is selected, so the rows tell the truth.
        static readonly Dictionary<string, Dictionary<string, double>> PresetValues =
            new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal)
        {
            { "ppiPreset:1", new Dictionary<string, double> { { "ppiAlpha", 0.07 }, { "ppiAlphaCut", 70 }, { "ppiCutAlpha", 0.15 }, { "ppiDeadband", 6 }, { "ppiDespike", 1 }, { "ppiPunch", 0 } } },
            { "ppiPreset:2", new Dictionary<string, double> { { "ppiAlpha", 0.09 }, { "ppiAlphaCut", 55 }, { "ppiCutAlpha", 0.22 }, { "ppiDeadband", 5 }, { "ppiDespike", 1 }, { "ppiPunch", 0 } } },
            { "ppiPreset:3", new Dictionary<string, double> { { "ppiAlpha", 0.12 }, { "ppiAlphaCut", 45 }, { "ppiCutAlpha", 0.30 }, { "ppiDeadband", 3 }, { "ppiDespike", 1 }, { "ppiPunch", 0 } } },
            { "ppiPreset:4", new Dictionary<string, double> { { "ppiAlpha", 0.16 }, { "ppiAlphaCut", 35 }, { "ppiCutAlpha", 0.45 }, { "ppiDeadband", 2 }, { "ppiDespike", 0 }, { "ppiPunch", 0 } } },
            { "colourPreset:1", new Dictionary<string, double> { { "spatial", 0.50 }, { "saturation", 1.00 }, { "adaptiveGamma", 1 }, { "gamma", 1.5 }, { "black", 12 } } },
            { "colourPreset:2", new Dictionary<string, double> { { "spatial", 0.20 }, { "saturation", 1.40 }, { "adaptiveGamma", 0 }, { "gamma", 1.3 }, { "black", 8 } } },
            { "colourPreset:3", new Dictionary<string, double> { { "spatial", 0.10 }, { "saturation", 1.70 }, { "adaptiveGamma", 0 }, { "gamma", 1.2 }, { "black", 6 } } },
            { "videoPreset:1", new Dictionary<string, double> { { "alpha", 0.12 }, { "videoCut", 70 }, { "videoCalm", 5 } } },
            { "videoPreset:2", new Dictionary<string, double> { { "alpha", 0.18 }, { "videoCut", 55 }, { "videoCalm", 4 } } },
            { "videoPreset:3", new Dictionary<string, double> { { "alpha", 0.30 }, { "videoCut", 40 }, { "videoCalm", 3 } } },
            { "videoPreset:4", new Dictionary<string, double> { { "alpha", 0.45 }, { "videoCut", 30 }, { "videoCalm", 2 } } },
        };

        bool TryPresetValue(string key, out double v)
        {
            v = 0;
            foreach (string p in new[] { "ppiPreset", "videoPreset", "colourPreset" })
            {
                SettingItem pi = Find(p);
                if (pi == null) continue;
                Dictionary<string, double> table;
                if (PresetValues.TryGetValue(p + ":" + GetString(pi), out table) && table.TryGetValue(key, out v))
                    return true;
            }
            return false;
        }

        public double GetNumber(SettingItem it)
        {
            double v;
            if (it.Transient) return _transient.TryGetValue(it.Key, out v) ? v : it.Default;
            if (Categories != null && TryPresetValue(it.Key, out v)) return v / it.Scale;
            return _cfg.TryGetDouble(it.Key, out v) ? v / it.Scale : it.Default;
        }

        public bool GetToggle(SettingItem it) { return GetNumber(it) != 0; }

        public string GetString(SettingItem it)
        {
            string s;
            if (it.Transient) return _transientText.TryGetValue(it.Key, out s) ? s : (it.DefaultChoice ?? "");
            if (_cfg.TryGetString(it.Key, out s))
            {
                s = s.Trim();
                // like the service: a source that is not offered (up to 1.4.0 there was also "file") is Video
                return it.Key == "captureBackend" && Array.IndexOf(it.Choices, s) < 0 ? it.DefaultChoice : s;
            }
            return it.Kind == ItemKind.Choice ? it.DefaultChoice : "";
        }

        public double MaxOf(SettingItem it)
        {
            // Toggles declare no range; their Max field defaults to 0, which once clamped "on" back to off.
            if (it.Kind == ItemKind.Toggle) return 1;
            return it.DynamicMax != null ? it.DynamicMax(this) : it.Max;
        }

        /// <summary>Snap to the item's step and range, as the editor shows it.</summary>
        public double Clamp(SettingItem it, double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) v = it.Default;
            if (it.Step > 0) v = Math.Round(v / it.Step) * it.Step;
            v = Math.Round(v, it.Decimals);
            double max = MaxOf(it);
            if (v < it.Min) v = it.Min;
            if (v > max) v = max;
            if (it.MinNonZero > 0 && v < it.MinNonZero) v = 0;           // the service treats it as 0 too
            return v;
        }

        /// <summary>One step in the editor. Jumps over the values below MinNonZero in both directions.</summary>
        public double Stepped(SettingItem it, double from, double delta)
        {
            double v = from + delta;
            if (delta > 0 && v < it.MinNonZero) v = it.MinNonZero;
            return Clamp(it, v);
        }

        // Web panel and MQTT each have a model of their own, on a thread of their own, for the same file: from
        // reading it to writing it back, only one at a time, or one of two changes is lost.
        static readonly object FileLock = new object();

        public bool SetNumber(SettingItem it, double shown)
        {
            double v = Clamp(it, shown);
            if (it.Transient) { _transient[it.Key] = v; return true; }
            lock (FileLock)
            {
                Sync();
                _user[it.Key] = Math.Round(v * it.Scale, Math.Max(it.Decimals, 0) + 3);
                return Save();
            }
        }

        public bool SetToggle(SettingItem it, bool on)
        {
            // The web panel never runs without a PIN: the first switch-on makes a random one.
            if (it.Transient) return SetNumber(it, on ? 1 : 0);
            lock (FileLock)
            {
                Sync();
                if (it.Key == WebPanelKey && on && !UserSettings.IsPin(GetString(Find(WebPinKey)))) _user[WebPinKey] = NewPin();
                if (it.Key == LocalApiKey && on && !UserSettings.IsToken(ApiToken())) _user[ApiTokenKey] = NewToken();
                // tells two TVs on one broker apart, and stays the same so that Home Assistant knows this one again
                string id;
                if (it.Key == MqttKey && on && !(_cfg.TryGetString(MqttIdKey, out id) && UserSettings.IsMqttId(id))) _user[MqttIdKey] = NewToken().Substring(0, 8);
                _user[it.Key] = on ? 1.0 : 0.0;
                return Save();
            }
        }

        string ApiToken() { string s; return _cfg.TryGetString(ApiTokenKey, out s) ? s.Trim() : ""; }

        /// <summary>Replace the API token; whoever has the old one is locked out.</summary>
        public bool RenewApiToken()
        {
            lock (FileLock)
            {
                Sync();
                _user[ApiTokenKey] = NewToken();
                return Save();
            }
        }

        static string NewToken()
        {
            var b = new byte[16];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(b);
            return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
        }

        static string NewPin()
        {
            var b = new byte[UserSettings.PinLength];
            var sb = new System.Text.StringBuilder();
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
                while (sb.Length < b.Length)
                {
                    rng.GetBytes(b);
                    foreach (byte x in b) if (x < 250 && sb.Length < b.Length) sb.Append((char)('0' + x % 10));
                }
            return sb.ToString();
        }

        public bool SetString(SettingItem it, string s)
        {
            if (it.Kind == ItemKind.Ip && !(s.Length == 0 || UserSettings.IsIPv4(s))) return false;
            if (it.Kind == ItemKind.Pin && !UserSettings.IsPin(s)) return false;
            if (it.Kind == ItemKind.Text && !UserSettings.IsText(s)) return false;
            if (it.Kind == ItemKind.Choice && Array.IndexOf(it.Choices, s) < 0) return false;
            if (it.Transient) { _transientText[it.Key] = s; return true; }
            lock (FileLock)
            {
                Sync();
                _user[it.Key] = s;
                return Save();
            }
        }

        bool Save()
        {
            _cfg.User = _user;
            try
            {
                UserSettings.Write(SettingsPath, _user);
                Revision = Signature();
                SaveError = null;
                return true;
            }
            catch (Exception e)
            {
                SaveError = e.Message;
                return false;
            }
        }

        // ================================================================ profiles
        // A profile writes a complete set of values into settings.json in one save, and switches the
        // streaming and colour presets to Custom so the loaded values are the ones in force. Everything
        // stays editable afterwards.
        public sealed class Profile
        {
            public string Id, Title, Help;
            public Dictionary<string, object> Values;
        }

        // streaming: points, still smoothing, scene glide, per-zone threshold, still calm, glitch filter
        // colour: blend, colour, auto brightness, gamma, black level
        // video: still smoothing, scene glide, per-zone threshold, still calm
        // streaming colour: blend, colour (the sampler has few points, so it gets its own blend)
        static Dictionary<string, object> P(int points, double still, double glide, double cut, int calm, int glitch,
                                            double blend, double colour, int autoBright, double gamma, double black,
                                            double vStill, double vGlide, double vCut, int vCalm,
                                            double sBlend, double sColour)
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "ppiPreset", "0" }, { "colourPreset", "0" }, { "videoPreset", "0" },
                { "ppiGlide", 1.0 }, { "videoGlide", 1.0 },
                { "ppiZones", (double)points }, { "ppiAlpha", still }, { "ppiCutAlpha", glide }, { "ppiAlphaCut", cut },
                { "ppiDeadband", (double)calm }, { "ppiDespike", (double)glitch }, { "ppiPunch", 0.0 },
                { "spatial", blend }, { "saturation", colour }, { "adaptiveGamma", (double)autoBright },
                { "gamma", gamma }, { "black", black },
                { "alpha", vStill }, { "alphaFast", vGlide }, { "videoCut", vCut }, { "videoCalm", (double)vCalm },
                { "alphaCut", 30.0 }, { "punch", 0.0 }, { "staleMs", 0.0 },
                { "ppiSpatial", sBlend }, { "ppiSaturation", sColour },
            };
        }

        public static readonly Profile[] Profiles =
        {
            new Profile { Id = "original", Title = "Original (unchanged)",
                Help = "Behaves like the unmodified app: original smoothing, no glitch filter, no still-picture calm, 24 points, natural colours.",
                Values = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "ppiPreset", "0" }, { "colourPreset", "1" }, { "videoPreset", "0" },
                    { "alpha", 0.25 }, { "alphaCut", 18.0 }, { "alphaFast", 0.75 }, { "punch", 0.15 },
                    { "ppiGlide", 0.0 }, { "videoGlide", 0.0 },
                    { "ppiZones", 24.0 }, { "ppiAlpha", 0.25 }, { "ppiCutAlpha", 0.75 }, { "ppiAlphaCut", 18.0 },
                    { "ppiDeadband", 0.0 }, { "ppiDespike", 0.0 }, { "ppiPunch", 1.0 },
                    { "videoCalm", 0.0 }, { "staleMs", 6000.0 },
                    { "ppiSpatial", 0.50 }, { "ppiSaturation", 1.0 },
                } },
            new Profile { Id = "ruhig", Title = "Calm",
                Help = "Very calm, soft colours. Streaming: 12 points, smoothing 0.07. Picture: smoothing 0.10, calm 6. Blend 0.50, colour 1.10.",
                Values = P(12, 0.07, 0.15, 70, 6, 1, 0.50, 1.10, 1, 1.5, 12, 0.10, 0.22, 75, 6, 0.60, 1.10) },
            new Profile { Id = "ausgewogen", Title = "Balanced",
                Help = "Calm with stronger colours. 16 points, smoothing 0.09, scene change 0.25, blend 0.35, colour 1.30.",
                Values = P(16, 0.09, 0.22, 55, 5, 1, 0.35, 1.30, 0, 1.3, 8, 0.12, 0.28, 65, 5, 0.50, 1.30) },
            new Profile { Id = "lebendig-ruhig", Title = "Lively, calmed",
                Help = "Reacts like Lively, but without jitter. 16 points, smoothing 0.12, scene change 0.30, threshold 28, calm 6, blend 0.35, colour 1.40.",
                Values = P(16, 0.12, 0.28, 50, 6, 1, 0.35, 1.40, 0, 1.3, 8, 0.15, 0.32, 60, 5, 0.45, 1.40) },
            new Profile { Id = "lebendig", Title = "Lively",
                Help = "Fast and detailed. 20 points, smoothing 0.12, scene change 0.35, threshold 22, calm 3, blend 0.20, colour 1.40.",
                Values = P(20, 0.12, 0.33, 40, 3, 1, 0.20, 1.40, 0, 1.3, 8, 0.20, 0.40, 50, 3, 0.35, 1.40) },
            new Profile { Id = "kraeftig", Title = "Vivid",
                Help = "Very strong, separate colours with calm movement. 20 points, smoothing 0.12, calm 6, blend 0.15, colour 1.70.",
                Values = P(20, 0.12, 0.28, 50, 6, 1, 0.15, 1.70, 0, 1.2, 6, 0.15, 0.32, 60, 5, 0.30, 1.60) },
            new Profile { Id = "maximal", Title = "Maximal",
                Help = "As fast and colourful as possible, short effects too. 24 points, no glitch filter, blend 0.10, colour 1.70.",
                Values = P(24, 0.16, 0.45, 30, 2, 0, 0.10, 1.70, 0, 1.2, 6, 0.30, 0.55, 40, 2, 0.25, 1.60) },
        };

        public bool LoadProfile(string id)
        {
            foreach (var p in Profiles)
            {
                if (p.Id != id) continue;
                foreach (var kv in p.Values) _user[kv.Key] = kv.Value;
                return Save();
            }
            return false;
        }

        /// <summary>Forget every value changed on the TV; the bundled config.json applies again.</summary>
        /// <param name="keepWebPanel">True from the web panel itself, which would lock the visitor out.</param>
        public bool Reset(bool keepWebPanel = false)
        {
            if (keepWebPanel) lock (FileLock)
            {
                Sync();
                var kept = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (string k in new[] { WebPanelKey, WebPinKey, "webPort", MqttIdKey })
                {
                    object v;
                    if (_user.TryGetValue(k, out v)) kept[k] = v;
                }
                _user = kept;
                _transient.Clear();
                _transientText.Clear();
                return Save();
            }
            try
            {
                if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
                _user.Clear();
                Revision = "";
                _transient.Clear();
                _cfg.User = _user;
                SaveError = null;
                return true;
            }
            catch (Exception e)
            {
                SaveError = e.Message;
                return false;
            }
        }

        public SettingItem Find(string key)
        {
            foreach (var c in Categories)
                foreach (var it in c.Items)
                    if (it.Key == key) return it;
            return null;
        }

        // ================================================================ derived values

        int Edge(string key) { double v; return _cfg.TryGetDouble(key, out v) ? (int)Math.Round(v) : 0; }

        /// <summary>{top, right, bottom, left} when all four are set, else null.</summary>
        public int[] ExplicitEdges()
        {
            int t = Edge("ledsTop"), r = Edge("ledsRight"), b = Edge("ledsBottom"), l = Edge("ledsLeft");
            if (t < 1 || r < 1 || b < 1 || l < 1 || t + r + b + l > MaxLeds) return null;
            return new[] { t, r, b, l };
        }

        /// <summary>Zone total exactly as ReadConfig resolves it.</summary>
        public int ZoneTotal()
        {
            int[] e = ExplicitEdges();
            if (e != null) return e[0] + e[1] + e[2] + e[3];
            int leds = Edge("ledCount"), zones = Edge("zoneCount");
            if (leds <= 0 && zones <= 0) return DefaultZones;
            if (zones <= 0) zones = leds;
            return Math.Max(4, Math.Min(MaxLeds, zones));
        }

        /// <summary>Effective {top, right, bottom, left}: the explicit split or the proportional one.</summary>
        public int[] EffectiveEdges()
        {
            int[] e = ExplicitEdges();
            if (e != null) return e;
            var l = new ZoneLayout(960, 540, ZoneTotal(), 0.08);
            return new[] { l.TopCount, l.RightCount, l.BottomCount, l.LeftCount };
        }

        static readonly string[] EdgeKeys = { "ledsTop", "ledsRight", "ledsBottom", "ledsLeft" };

        /// <summary>Settings whose 0 is shown as "Auto (n)" by <see cref="Format"/>.</summary>
        public bool ZeroIsAuto(SettingItem it) { return it.Key == "ledCount" || Array.IndexOf(EdgeKeys, it.Key) >= 0; }

        /// <summary>Null while the setting has an effect.</summary>
        public Block BlockOf(SettingItem it) { return it.BlockedBy != null ? it.BlockedBy(this) : null; }

        /// <summary>Blocked while the style <paramref name="key"/> brings its own values (anything but Custom).</summary>
        Block ByStyle(string key)
        {
            SettingItem style = Find(key);
            return GetString(style) == "0" ? null
                 : new Block("Set by " + style.Title + ": " + Format(style), "Choose Custom there to set it yourself.");
        }

        Block ByOff(string key)
        {
            SettingItem sw = Find(key);
            return GetToggle(sw) ? null : new Block(sw.Title + " is off", "Turn it on first.");
        }

        public string Format(SettingItem it)
        {
            switch (it.Kind)
            {
                case ItemKind.Toggle: return GetToggle(it) ? "On" : "Off";
                case ItemKind.Info: return it.Info != null ? it.Info(this) : "";
                case ItemKind.Action: return "";
                case ItemKind.Pin:
                case ItemKind.Ip:
                case ItemKind.Text:
                {
                    string s = GetString(it);
                    if (it.Secret && s.Length > 0) return "Set";
                    return s.Length == 0 ? "Not set" : s;
                }
                case ItemKind.Choice:
                {
                    string s = GetString(it);
                    int i = Array.IndexOf(it.Choices, s);
                    return i >= 0 ? it.ChoiceLabels[i] : s;
                }
            }
            double v = GetNumber(it);
            if (it.MinNonZero > 0 && v < it.MinNonZero) v = 0;
            int edge = Array.IndexOf(EdgeKeys, it.Key);
            if (v == 0 && edge >= 0) return "Auto (" + EffectiveEdges()[edge] + ")";
            if (v == 0 && it.Key == "ledCount") return "Auto (" + ZoneTotal() + ")";
            if (v == 0 && it.ZeroLabel != null) return it.ZeroLabel;
            return FormatNumber(it, v);
        }

        public static string FormatNumber(SettingItem it, double v)
        {
            string s = v.ToString("F" + it.Decimals, CultureInfo.InvariantCulture);
            return it.Unit.Length > 0 ? s + " " + it.Unit : s;
        }

        string LayoutSummary()
        {
            int[] e = EffectiveEdges();
            return (ExplicitEdges() == null ? "Automatic: " : "") + "top " + e[0] + ", right " + e[1] +
                   ", bottom " + e[2] + ", left " + e[3] + " = " + (e[0] + e[1] + e[2] + e[3]) + " zones";
        }

        internal string SettleText()
        {
            if (!StatusFresh) return "Shown while the service runs.";
            object o;
            string s = Status.TryGetValue("settle_auto", out o) ? o as string : null;
            return string.IsNullOrEmpty(s) ? "No result yet." : s;
        }

        string WebText()
        {
            return UrlText(Find(WebPanelKey), "");
        }

        string UrlText(SettingItem onOff, string path)
        {
            if (!GetToggle(onOff)) return "Off";
            if (!StatusFresh) return "Shown while the service runs.";
            object o;
            string err = Status.TryGetValue("web_error", out o) ? o as string : null;
            if (!string.IsNullOrEmpty(err)) return err;
            string url = Status.TryGetValue("web_url", out o) ? o as string : null;
            return string.IsNullOrEmpty(url) ? "Starting..." : url + path;
        }

        string LastStopText()
        {
            if (!StatusFresh) return "Shown while the service runs.";
            object o;
            string s = Status.TryGetValue("last_stop", out o) ? o as string : null;
            return string.IsNullOrEmpty(s) ? "None" : s;
        }

        string MqttText()
        {
            if (!GetToggle(Find(MqttKey))) return "Off";
            if (!StatusFresh) return "Shown while the service runs.";
            object o;
            string s = Status.TryGetValue("mqtt_state", out o) ? o as string : null;
            return string.IsNullOrEmpty(s) ? "Starting..." : s;
        }

        string StatusText()
        {
            if (DateTime.UtcNow < RestartingUntilUtc) return "Restarting the Ambilight service...";
            if (!StatusFresh && !string.IsNullOrEmpty(ServiceError))
                return "The Ambilight service failed to start: " + ServiceError +
                       ". Try Reset Settings, then turn the TV off and on.";
            if (!StatusFresh)
                return (DateTime.UtcNow - OpenedUtc).TotalSeconds < 10
                    ? "Connecting to the Ambilight service..."
                    : "The Ambilight service is not running. Turn the TV off and on to start it.";
            object o;
            bool wled = Status.TryGetValue("wled_configured", out o) && o is bool && (bool)o;
            bool on = Status.TryGetValue("output_enabled", out o) && o is bool && (bool)o;
            string power = Status.TryGetValue("power", out o) ? o as string ?? "" : "";
            if (!wled) return "Running. Search for your WLED on the LED Strip page to start.";
            if (!on) return "Running. LEDs turned off.";
            if (Status.TryGetValue("paused", out o) && o is bool && (bool)o)
                return "Paused by Home Assistant or a script. Restart Service ends the pause.";
            if (power == "standby") return "Running. TV screen off.";
            // The service reports the address it really uses; until it has taken a new one, say so
            // rather than show the old address's result.
            string used = Status.TryGetValue("wled_ip", out o) ? o as string : null;
            var ipItem = Find("wledIp");
            string saved = ipItem != null ? GetString(ipItem) : null;
            if (used != null && !string.IsNullOrEmpty(saved) && used != saved)
                return "Applying the new WLED address " + saved + "...";
            if (Status.TryGetValue("wled_missing", out o) && o is bool && (bool)o)
                return "WLED does not answer at " + used + ". Looking for it in your network...";
            string err = Status.TryGetValue("send_error", out o) ? o as string ?? "" : "";
            if (err.Length > 0)
                return "Cannot reach WLED" + (string.IsNullOrEmpty(used) ? "" : " at " + used) + ": " + err;
            if (!Status.ContainsKey("send_fps")) return "Running.";
            double fps = Status.TryGetValue("send_fps", out o) && o is double ? (double)o : 0;
            return "Running, " + fps.ToString("0", CultureInfo.InvariantCulture) + " updates per second";
        }

        // ================================================================ the menu

        List<Category> Build()
        {
            var cats = new List<Category>();

            var general = new Category { Title = "General", Description = "Ambilight Controls." };
            general.Items.Add(new SettingItem
            {
                Key = "outputEnabled", Title = "Ambilight", Kind = ItemKind.Toggle, Default = 1,
                Help = "Turn the LED strip on or off. When off, WLED goes back to its own lighting after a second."
            });
            general.Items.Add(new SettingItem
            {
                Key = "_status", Title = "Status", Kind = ItemKind.Info, Info = m => m.StatusText(),
                Help = "What the Ambilight service is doing right now."
            });
            general.Items.Add(new SettingItem
            {
                Key = "_lastStop", Title = "Last Stop", Kind = ItemKind.Info, Info = m => m.LastStopText(),
                Help = "When the Ambilight service last ended without being asked to, and why, as far as it is known. The TV is asked to start it again by itself."
            });
            general.Items.Add(new SettingItem
            {
                Key = "_restart", Title = "Restart Service", Kind = ItemKind.Action,
                Help = "Stops the Ambilight service and starts it again, so it reads every setting fresh. " +
                       "Happens by itself when you change the WLED IP address."
            });
            general.Items.Add(new SettingItem
            {
                Key = "captureBackend", Title = "Picture Source", Kind = ItemKind.Choice,
                Choices = new[] { "video_plane", "ppi" },
                ChoiceLabels = new[] { "Video (recommended)", "Hardware Sampler" },
                DefaultChoice = "video_plane",
                Help = "Video reads the decoded picture and switches to the hardware sampler by itself for protected " +
                       "content. Choose Hardware Sampler on older TVs where Video stays dark."
            });
            cats.Add(general);

            var strip = new Category { Title = "LED Strip", Description = "Where to send the colours: your WLED controller and its LEDs." };
            strip.Items.Add(new SettingItem
            {
                Key = "wledIp", Title = "WLED IP Address", Kind = ItemKind.Ip,
                Help = "The IPv4 address of your WLED controller, as shown in the WLED app (for example 192.168.1.50). " +
                       "If it changes later, the app finds the same controller again by itself."
            });
            strip.Items.Add(new SettingItem
            {
                Key = "_wledFind", Title = "Search for WLED", Kind = ItemKind.Action,
                Help = "Lists the WLED controllers in your network, so you can pick yours. Takes about 10 s."
            });
            strip.Items.Add(new SettingItem
            {
                Key = "ledCount", Title = "Number of LEDs", Kind = ItemKind.Number, Min = 0, Max = MaxLeds,
                Step = 1, BigStep = 10,
                Help = "LEDs on the strip. Auto uses the edge counts, or 73. LEDs beyond the picture zones stay black."
            });
            strip.Items.Add(new SettingItem
            {
                Key = "wledPort", Title = "WLED Port", Kind = ItemKind.Number, Min = 1, Max = 65535,
                Default = 21324, Step = 1, BigStep = 100,
                Help = "UDP realtime port of WLED. Leave at 21324 unless you changed it in WLED's Sync settings."
            });
            cats.Add(strip);

            var layout = new Category { Title = "LED Layout", Description = "How the LEDs run round the screen. Use the Edge Colour Test to line them up." };
            layout.Items.Add(new SettingItem
            {
                Key = TestKey, Title = "Edge Colour Test", Kind = ItemKind.Toggle, Transient = true,
                Help = "Shows red on the top edge, green right, blue bottom and yellow left while this page is open. " +
                       "Adjust the settings below until each colour sits on its edge."
            });
            string[] names = { "Top", "Right", "Bottom", "Left" };
            for (int i = 0; i < 4; i++)
            {
                layout.Items.Add(new SettingItem
                {
                    Key = EdgeKeys[i], Title = names[i] + " LEDs", Kind = ItemKind.Number, Min = 0, Max = MaxLeds,
                    Step = 1, BigStep = 10,
                    Help = "LEDs along the " + names[i].ToLowerInvariant() + " edge. Set all four to match your strip " +
                           "(for example a gap for the stand); any edge on Auto spreads the LEDs evenly by screen shape."
                });
            }
            layout.Items.Add(new SettingItem
            {
                Key = "mapOffset", Title = "Start Position", Kind = ItemKind.Number, Min = 0, Step = 1, BigStep = 10,
                DynamicMax = m => m.ZoneTotal() - 1,
                Help = "Moves the picture along the strip. Change it until the red top edge starts at the top-left corner."
            });
            layout.Items.Add(new SettingItem
            {
                Key = "mapReverse", Title = "Direction", Kind = ItemKind.Choice,
                Choices = new[] { "0", "1" }, ChoiceLabels = new[] { "Normal", "Reversed" }, DefaultChoice = "0",
                Help = "Reverse it if the colours run the wrong way round the screen."
            });
            layout.Items.Add(new SettingItem
            {
                Key = "_layout", Title = "Layout", Kind = ItemKind.Info, Info = m => m.LayoutSummary(),
                Help = "Zones per edge, clockwise from the top-left corner."
            });
            cats.Add(layout);

            var picture = new Category { Title = "Picture", Description = "HDMI sources (PS5, consoles, set-top boxes) and unprotected apps. Gamma, black level, white balance and yellow correction apply to streaming too." };
            Func<SettingsModel, Block> colByPreset = m => m.ByStyle("colourPreset"), videoByPreset = m => m.ByStyle("videoPreset");
            picture.Items.Add(new SettingItem
            {
                Key = "colourPreset", Title = "Colour Style", Kind = ItemKind.Choice,
                Choices = new[] { "1", "2", "3", "0" }, ChoiceLabels = new[] { "Natural", "Vivid", "Intense", "Custom" },
                DefaultChoice = "0",
                Help = "Natural is the original look. Vivid keeps colours apart and stronger, Intense goes further. Custom uses the values below."
            });
            picture.Items.Add(new SettingItem
            {
                BlockedBy = colByPreset,
                Key = "adaptiveGamma", Title = "Auto Brightness", Kind = ItemKind.Toggle, Default = 1,
                Help = "Follows the brightness of the scene: dark films stay subtle, bright scenes glow. Turn off to use Gamma."
            });
            picture.Items.Add(new SettingItem
            {
                Key = "gamma", Title = "Gamma", Kind = ItemKind.Number, Min = 1.0, Max = 4.0, Default = 1.5,
                Step = 0.05, BigStep = 0.5, Decimals = 2,
                BlockedBy = m => m.ByStyle("colourPreset") ?? (m.GetToggle(m.Find("adaptiveGamma"))
                    ? new Block("Auto Brightness is on", "Turn it off to use this setting.") : null),
                Help = "Brightness curve when Auto Brightness is off. Lower is brighter in dark scenes."
            });
            picture.Items.Add(new SettingItem
            {
                BlockedBy = colByPreset, Key = "saturation", Title = "Colour", Kind = ItemKind.Number, Min = 0, Max = 2.0, Default = 1.0,
                Step = 0.05, BigStep = 0.25, Decimals = 2,
                Help = "HDMI only (PS5 and other unprotected sources). Colour intensity of the LEDs. 1.00 matches the picture; up to about 1.40 for a more vivid look. Streaming has its own Streaming Colour."
            });
            picture.Items.Add(new SettingItem
            {
                Key = "yellowFix", Title = "Yellow Correction", Kind = ItemKind.Number, Min = 0, Max = 0.70, Default = 0,
                Step = 0.05, BigStep = 0.10, Decimals = 2, ZeroLabel = "Off",
                Help = "Takes green back in yellow and orange only, where the strip looks greenish. " +
                       "Pure green, red, blue and white stay unchanged. Typical 0.20-0.40. Start the test pattern 'White / Yellow / Orange' and adjust here."
            });
            foreach (var wb in new[] { new[] { "whiteR", "White Balance Red" }, new[] { "whiteG", "White Balance Green" }, new[] { "whiteB", "White Balance Blue" } })
            {
                picture.Items.Add(new SettingItem
                {
                    Key = wb[0], Title = wb[1], Kind = ItemKind.Number, Min = 0.30, Max = 1.50, Default = 1.0,
                    Step = 0.02, BigStep = 0.10, Decimals = 2,
                    Help = "Brightness of this LED channel. Yellow too green: lower green (about 0.70-0.85). White too blue: lower blue. " +
                           "Applies to HDMI and streaming. To adjust it, start the pattern 'White / Yellow / Orange' on the Tests page, then come back here."
                });
            }
            picture.Items.Add(new SettingItem
            {
                Key = "videoPreset", Title = "Style", Kind = ItemKind.Choice,
                Choices = new[] { "1", "2", "3", "4", "0" }, ChoiceLabels = new[] { "Calm", "Balanced", "Lively", "Responsive", "Custom" },
                DefaultChoice = "0",
                Help = "How the light moves for HDMI and the PS5. Calm suits films, Responsive suits fast games. Custom uses the advanced values. " +
                       "Also used in Game Mode on TVs that hide the picture there (the console is then measured at a few points like streaming)."
            });
            picture.Items.Add(new SettingItem
            {
                Key = "colourAreas", Title = "Colour Areas", Kind = ItemKind.Choice,
                Choices = new[] { "0", "1", "2" }, ChoiceLabels = new[] { "Detailed", "Grouped", "Dominant" }, DefaultChoice = "0",
                Help = "HDMI and PS5. Detailed: every area of the strip shows its own colour. Grouped: neighbouring areas " +
                       "with similar colours light up as one block, strong colour edges stay. Dominant: the strip is cut " +
                       "into blocks of about five areas and each shows its strongest colour instead of the average. " +
                       "In Game Mode on TVs that hide the picture, Dominant works like Grouped."
            });
            picture.Items.Add(new SettingItem
            {
                BlockedBy = videoByPreset,
                Key = "alpha", Title = "Response Speed", Kind = ItemKind.Number, Min = 0.02, Max = 1.0, Default = 0.25,
                Step = 0.01, BigStep = 0.1, Decimals = 2,
                Help = "HDMI only (PS5 and other unprotected sources). How quickly the LEDs follow the picture. Lower is smoother; scene cuts always react fast."
            });
            picture.Items.Add(new SettingItem
            {
                BlockedBy = colByPreset, Key = "spatial", Title = "Colour Blend", Kind = ItemKind.Number, Min = 0, Max = 1.0, Default = 0.5,
                Step = 0.05, BigStep = 0.25, Decimals = 2, ZeroLabel = "Off",
                Help = "HDMI only (one zone per LED). Blends neighbouring zones into one soft halo. Lower keeps separate colours (red left, blue right) apart and more vivid. Streaming has its own Streaming Colour Blend."
            });
            picture.Items.Add(new SettingItem
            {
                BlockedBy = colByPreset, Key = "black", Title = "Black Level", Kind = ItemKind.Number, Min = 0, Max = 60, Default = 12,
                Step = 1, BigStep = 5,
                Help = "Values below this stay off. Lower shows more of dark, coloured scenes; raise it only if black scenes glow."
            });
            picture.Items.Add(new SettingItem
            {
                BlockedBy = videoByPreset,
                Key = "videoCalm", Title = "Still Picture Calm", Kind = ItemKind.Number, Min = 0, Max = 40, Default = 3,
                Step = 1, BigStep = 5, ZeroLabel = "Off",
                Help = "HDMI only (PS5 and other unprotected sources): ignores tiny changes up to this size, so a still picture stays still. 3 to 6."
            });
            picture.Items.Add(new SettingItem
            {
                BlockedBy = videoByPreset,
                Key = "videoCut", Title = "Scene Cut Threshold", Kind = ItemKind.Number, Min = 0, Max = 255, Default = 40,
                Step = 2, BigStep = 20,
                Help = "HDMI only (PS5 and other unprotected sources): how much one zone must change to follow quickly. Higher is calmer."
            });
            picture.Items.Add(new SettingItem
            {
                Key = "hdr", Title = "HDR Picture", Kind = ItemKind.Toggle, Default = 1,
                Help = "Keep on: Samsung TVs deliver the picture HDR-encoded. Turn off only if colours look washed out."
            });
            picture.Items.Add(new SettingItem
            {
                Key = "staleMs", Title = "Dim Paused Picture", Kind = ItemKind.Number, Min = 0, Max = 120, Default = 6,
                Scale = 1000, Step = 1, BigStep = 10, Unit = "s", ZeroLabel = "Off",
                Help = "Dims the LEDs when the picture has not moved for this long, for example a paused video."
            });
            picture.Items.Add(new SettingItem
            {
                Key = "stillOffMs", Title = "Light Off on Still Picture", Kind = ItemKind.Number, Min = 0, Max = 60, Default = 2,
                Scale = 60000, Step = 1, BigStep = 5, Unit = "min", ZeroLabel = "Off",
                Help = "Turns the LEDs off when the picture has not moved for this long, and on again when it moves. " +
                       "2 min is when Samsung OLED TVs start their screensaver. Also for paused streaming apps; not for consoles in Game Mode."
            });
            picture.Items.Add(new SettingItem
            {
                Key = "bandFrac", Title = "Edge Depth", Kind = ItemKind.Number, Min = 3, Max = 30, Default = 8,
                Scale = 0.01, Step = 1, BigStep = 5, Unit = "%",
                Help = "How far into the picture each LED looks, as a share of the picture height (top/bottom) or width (sides). " +
                       "8% follows the very edge; 12-15% takes in more of the picture, so thin dark frames matter less. Applies to HDMI and streaming."
            });
            picture.Items.Add(new SettingItem
            {
                Key = "bars", Title = "Ignore Black Bars", Kind = ItemKind.Toggle, Default = 1,
                Help = "Skips the black bars beside 4:3 content so the edges take their colour from the picture."
            });
            picture.Items.Add(new SettingItem
            {
                Key = "targetFps", Title = "Update Rate", Kind = ItemKind.Number, Min = 0, Max = 60, Default = 25,
                Step = 1, BigStep = 5, Unit = "per second", ZeroLabel = "Unlimited",
                Help = "Higher is more fluid but uses more of the TV's processor. 25 looks continuous. Unlimited stops at about 60, more would overload WLED."
            });
            cats.Add(picture);

            var stream = new Category { Title = "Streaming", Description = "Only protected (DRM) apps like Netflix and Disney+, where the TV allows just a few measuring points. No effect on HDMI or the PS5." };
            Func<SettingsModel, Block> ppiByPreset = m => m.ByStyle("ppiPreset");
            stream.Items.Add(new SettingItem
            {
                Key = "ppiPreset", Title = "Style", Kind = ItemKind.Choice,
                Choices = new[] { "1", "2", "3", "4", "0" }, ChoiceLabels = new[] { "Calm", "Balanced", "Lively", "Responsive", "Custom" },
                DefaultChoice = "2",
                Help = "Calm is the most restful, Responsive follows quickest; every preset glides smoothly into a new scene. Custom uses the values below."
            });
            stream.Items.Add(new SettingItem
            {
                BlockedBy = ppiByPreset, Key = "ppiAlpha", Title = "Streaming Smoothness", Kind = ItemKind.Number, Min = 0.02, Max = 1.0, Default = 0.12,
                Step = 0.01, BigStep = 0.1, Decimals = 2,
                Help = "How quickly the LEDs follow protected streaming apps. Lower is calmer: 0.12 glides over about a third of a second, 0.06 over half a second."
            });
            stream.Items.Add(new SettingItem
            {
                BlockedBy = ppiByPreset, Key = "ppiDespike", Title = "Ignore Single Glitches", Kind = ItemKind.Toggle, Default = 1,
                Help = "Uses the middle of the last three measurements, so one wrong reading never reaches the LEDs. Adds one measurement of delay."
            });
            stream.Items.Add(new SettingItem
            {
                BlockedBy = ppiByPreset, Key = "ppiDeadband", Title = "Still Picture Calm", Kind = ItemKind.Number, Min = 0, Max = 40, Default = 3,
                Step = 1, BigStep = 5, ZeroLabel = "Off",
                Help = "Ignores tiny changes up to this size, so measurement noise on a still picture does not flicker. 3 to 6 is enough."
            });
            stream.Items.Add(new SettingItem
            {
                BlockedBy = ppiByPreset, Key = "ppiPunch", Title = "Flash on Scene Cuts", Kind = ItemKind.Toggle, Default = 0,
                Help = "A short brightness boost on hard cuts. Off keeps streaming calm."
            });
            stream.Items.Add(new SettingItem
            {
                BlockedBy = ppiByPreset, Key = "ppiCutAlpha", Title = "Scene Change Speed", Kind = ItemKind.Number, Min = 0.02, Max = 1.0, Default = 0.25,
                Step = 0.01, BigStep = 0.1, Decimals = 2,
                Help = "How fast the LEDs glide into a new scene. 0.25 crossfades in about a fifth of a second; lower is softer."
            });
            stream.Items.Add(new SettingItem
            {
                BlockedBy = ppiByPreset, Key = "ppiAlphaCut", Title = "Scene Cut Threshold", Kind = ItemKind.Number, Min = 0, Max = 200, Default = 60,
                Step = 2, BigStep = 20, Unit = "", 
                Help = "How much one spot must change to count as new (a scene cut or a streak along the edge); it then glides in at Scene Change Speed. Lower catches more; 200 means never."
            });
            stream.Items.Add(new SettingItem
            {
                Key = "ppiFocusMotion", Title = "Focus on Motion", Kind = ItemKind.Toggle, Default = 0,
                Help = "One of the TV's two measuring slots goes to the spot that is changing most, so moving edges are measured several times as often. " +
                       "Calm spots are then read half as often. Streaming, and Game Mode where it is always on."
            });
            stream.Items.Add(new SettingItem
            {
                Key = "ppiColourAreas", Title = "Colour Areas", Kind = ItemKind.Choice,
                Choices = new[] { "0", "1" }, ChoiceLabels = new[] { "Detailed", "Grouped" }, DefaultChoice = "0",
                Help = "Streaming only. Detailed: every area of the strip shows its own colour. Grouped: neighbouring areas " +
                       "with similar colours light up as one block and a single stray area takes its neighbours' colour; " +
                       "strong colour edges stay. Colour Blend then decides how soft the borders look."
            });
            stream.Items.Add(new SettingItem
            {
                Key = "ppiNotReadyFallback", Title = "Light in App Menus", Kind = ItemKind.Toggle, Default = 0,
                Help = "Streaming only. On: the light also follows the menus of apps like Netflix (browse pages, " +
                       "previews). Off: the light goes out a few seconds after a film ends and you are back in the menu. " +
                       "Films and paused films keep their light either way. Console menus in Game Mode cannot be told apart from the game, so they stay lit."
            });
            stream.Items.Add(new SettingItem
            {
                Key = "ppiBars", Title = "Detect Black Bars", Kind = ItemKind.Toggle, Default = 1,
                Help = "Streaming only. Finds fixed black bars (wide films like Star Trek, 4:3 shows) and moves the measure " +
                       "points onto the picture. Checks again every few seconds, so a format change is followed. A dark " +
                       "scene is not taken for a bar: bars must be pure black and confirmed several times."
            });
            stream.Items.Add(new SettingItem
            {
                Key = "ppiDarkDetail", Title = "Dark Detail", Kind = ItemKind.Toggle, Default = 0,
                Help = "Streaming, and Game Mode on TVs that hide the picture. In dark areas (star fields, night skies) each point also measures two spots " +
                       "beside it and shows the average, so faint nebulae and lights glow steadily instead of being " +
                       "missed. Same number of readings; dark areas react about half a second slower."
            });
            stream.Items.Add(new SettingItem
            {
                Key = "ppiSettleMs", Title = "Measure Wait", Kind = ItemKind.Number, Min = 0, Max = 40, Default = 0,
                Step = 1, BigStep = 5, Unit = "ms", ZeroLabel = "Auto",
                Help = "How long the sampler waits before reading a spot. Auto starts with the TV's own value and, while a " +
                       "picture is paused, tests how short this TV can go without old values and uses that. Later checks add 1 ms " +
                       "if old values show up, 2 ms if unsure. Shorter means more readings per second. Game Mode has its own " +
                       "Measure Wait on the HDMI / PS5 page."
            });
            stream.Items.Add(new SettingItem
            {
                Key = "ppiGameSettleMs", Title = "Game Mode Measure Wait", Kind = ItemKind.Number, Min = 0, Max = 60, Default = 0, MinNonZero = 10,
                Step = 1, BigStep = 5, Unit = "ms", ZeroLabel = "Auto",
                Help = "Only for consoles in Game Mode on TVs that hide the picture there (measured at a few points). In Game Mode, " +
                       "the TV needs a longer wait than for films. Auto uses a safe 40 ms, or a value measured " +
                       "on your TV model (S90H: 34 ms with no errors at 60 and 120 Hz), and adds 1-2 ms if errors show up. " +
                       "Too low gives flicker or wrong colours: then set it higher. By hand: 10 to 60 ms."
            });
            stream.Items.Add(new SettingItem
            {
                Key = "_settleRetest", Title = "Test Measure Wait", Kind = ItemKind.Action,
                Help = "Shows a black and white test picture and measures how short this TV's Measure Wait can be " +
                       "(about 15 s). The result is used straight away when Measure Wait is on Auto."
            });
            stream.Items.Add(new SettingItem
            {
                Key = "_settleInfo", Title = "Measure Wait Test", Kind = ItemKind.Info, Info = m => m.SettleText()
            });
            stream.Items.Add(new SettingItem
            {
                Key = "ppiSaturation", Title = "Streaming Colour", Kind = ItemKind.Number, Min = 0, Max = 2.0, Default = 1.0,
                Step = 0.05, BigStep = 0.25, Decimals = 2,
                Help = "Colour intensity for protected apps only. 1.00 shows the measured colours as they are; up to about 1.40 for a more vivid look. " +
                       "The setting Colour on this page is for HDMI and Game Mode."
            });
            stream.Items.Add(new SettingItem
            {
                Key = "ppiSpatial", Title = "Streaming Colour Blend", Kind = ItemKind.Number, Min = 0, Max = 1.0, Default = 0.5,
                Step = 0.05, BigStep = 0.25, Decimals = 2, ZeroLabel = "Off",
                Help = "Blends neighbouring points into one soft halo, for protected apps only. With few Sampler Points (12-16) 0.50-0.60 hides the steps between them; " +
                       "lower keeps colours apart."
            });
            cats.Add(stream);

            var profiles = new Category { Title = "Profiles", Description = "Loads a complete set of values at once. You can fine-tune everything afterwards." };
            foreach (var p in Profiles)
                profiles.Items.Add(new SettingItem { Key = "_profile:" + p.Id, Title = p.Title, Kind = ItemKind.Action, Help = p.Help });
            cats.Insert(1, profiles);

            var smooth = new Category { Title = "Smoothing Test", Description = "Test patterns on the LED strip. They keep running while you change values on other pages, until you set them to Off." };
            smooth.Items.Add(new SettingItem
            {
                Key = SmoothTestKey, Title = "Test Pattern", Kind = ItemKind.Choice, Transient = true, DefaultChoice = "0",
                Choices = new[] { "0", "1", "2", "3", "4", "5", "6", "7" },
                ChoiceLabels = new[] { "Off", "Chaser (HDMI / PS5)", "Chaser (Streaming)",
                                       "Colour Change + Noise (HDMI / PS5)", "Colour Change + Noise (Streaming)", "Chaser, unsmoothed",
                                       "White / Yellow / Orange (White Balance)", "All Main Colours (2 s each)" },
                Help = "Chaser: a dot circles the TV; good smoothing pulls a soft tail behind it. " +
                       "Colour Change + Noise: a new colour every 3 s, and the light should stay calm in between. " +
                       "'Streaming' measures like the TV's sampler does (your Sampler Points, two at a time). The pattern keeps running on every page until you choose Off here."
            });
            smooth.Items.Add(new SettingItem
            {
                Key = "_smoothInfo", Title = "Applies instantly", Kind = ItemKind.Info,
                Info = m => "Pick a test pattern, then change values on the HDMI / PS5, Streaming or Colours page"
            });
            cats.Insert(2, smooth);

            var support = new Category { Title = "Support", Description = "Advanced options, reset and version information." };
            support.Items.Add(new SettingItem
            {
                Key = "ppiZones", Title = "Sampler Points", Kind = ItemKind.Number, Min = 4, Max = 73, Default = 24,
                Step = 1, BigStep = 4,
                Help = "Streaming (protected apps) only. Points the hardware sampler measures round the screen. More is finer but each updates more slowly. HDMI outside Game Mode uses one zone per LED; Game Mode (e.g. PS5) uses its own fixed 10 points."
            });
            support.Items.Add(new SettingItem
            {
                Key = "_import", Title = "Import from TizenAmbilight", Kind = ItemKind.Action,
                Help = "Takes over every setting from the original TizenAmbilight app, if it is still installed " +
                       "and signed with the same certificate. Install TizenAmbilightZen first, import, then uninstall the original."
            });
            support.Items.Add(new SettingItem
            {
                Key = "_reset", Title = "Reset Settings", Kind = ItemKind.Action,
                Help = "Forget everything changed here and go back to the values from the installation."
            });
            support.Items.Add(new SettingItem
            {
                Key = "_about", Title = "About", Kind = ItemKind.Info,
                Info = m =>
                {
                    object v;
                    string ver = m.Status.TryGetValue("version", out v) ? v as string : null;
                    return "TizenAmbilightZen" + (ver != null ? " " + ver : "") + " - github.com/ninjaduck90/TizenAmbilightZen (fork of dulfer/TizenAmbilight, original by Ritwick Verma)";
                },
                Help = "Open source, MIT licensed."
            });
            cats.Add(support);

            var web = new Category { Title = "Web Panel" };
            web.Items.Add(new SettingItem
            {
                Key = WebPanelKey, Title = "Web Panel", Kind = ItemKind.Toggle, Default = 0,
                Help = "Opens these settings in the browser of a phone or PC in your home network. " +
                       "Off: nothing runs and no port is open. Do not forward the port to the internet."
            });
            web.Items.Add(new SettingItem
            {
                Key = WebPinKey, Title = "PIN", Kind = ItemKind.Pin,
                BlockedBy = m => m.ByOff(WebPanelKey),
                Help = "Six digits the browser asks for. A random PIN is made when you first turn the panel on. " +
                       "A new PIN logs every browser out."
            });
            web.Items.Add(new SettingItem
            {
                Key = "_webInfo", Title = "Address", Kind = ItemKind.Info, Info = m => m.WebText(),
                Help = "Type this address into the browser. The Ambilight service must be running; with the screen off it depends on the TV."
            });
            cats.Add(web);

            var api = new Category { Title = "Home Assistant" };
            api.Items.Add(new SettingItem
            {
                Key = LocalApiKey, Title = "Local API", Kind = ItemKind.Toggle, Default = 0,
                Help = "Home Assistant or a script in your home network can switch and pause the light and read its status. " +
                       "Off: no access. Works with or without the Web Panel. Do not forward the port to the internet."
            });
            api.Items.Add(new SettingItem
            {
                Key = "_apiInfo", Title = "Address", Kind = ItemKind.Info, Info = m => m.UrlText(m.Find(LocalApiKey), "/api/status"),
                Help = "Give the TV a fixed address in your router, or Home Assistant loses it."
            });
            api.Items.Add(new SettingItem
            {
                Key = "_apiToken", Title = "Token", Kind = ItemKind.Info,
                Info = m => !m.GetToggle(m.Find(LocalApiKey)) ? "Shown when the API is on" : m.ApiToken(),
                Help = "The password for the API; it opens nothing else. Easiest to copy from the Web Panel in a browser."
            });
            api.Items.Add(new SettingItem
            {
                Key = "_apiNewToken", Title = "New Token", Kind = ItemKind.Action,
                BlockedBy = m => m.ByOff(LocalApiKey),
                Help = "Makes a new random token. The old one stops working at once."
            });
            cats.Add(api);

            var mqtt = new Category { Title = "MQTT" };
            mqtt.Items.Add(new SettingItem
            {
                Key = MqttKey, Title = "MQTT", Kind = ItemKind.Toggle, Default = 0,
                Help = "The TV appears in Home Assistant by itself, with a control for every light setting. " +
                       "Needs an MQTT broker, for example the Mosquitto app of Home Assistant. Off: no connection."
            });
            mqtt.Items.Add(new SettingItem
            {
                Key = "_mqttInfo", Title = "Connection", Kind = ItemKind.Info, Info = m => m.MqttText(),
                Help = "Whether the broker answers, and if not, why."
            });
            mqtt.Items.Add(new SettingItem
            {
                Key = "mqttHost", Title = "Broker Address", Kind = ItemKind.Ip,
                Help = "The IPv4 address of the broker in your home network. With the Mosquitto app it is the address of Home Assistant."
            });
            mqtt.Items.Add(new SettingItem
            {
                Key = "mqttUser", Title = "User Name", Kind = ItemKind.Text,
                Help = "The user name for the broker. Easier to type in the Web Panel."
            });
            mqtt.Items.Add(new SettingItem
            {
                Key = "mqttPassword", Title = "Password", Kind = ItemKind.Text, Secret = true,
                Help = "Sent unencrypted in your home network, so use one you use nowhere else. Easier to type in the Web Panel; never shown again."
            });
            mqtt.Items.Add(new SettingItem
            {
                Key = "mqttPort", Title = "Broker Port", Kind = ItemKind.Number, Min = 1, Max = 65535, Default = 1883,
                Step = 1, BigStep = 100, Help = "1883 unless you changed it in the broker. Encrypted connections (8883) are not supported."
            });
            cats.Add(mqtt);
            return Regroup(cats);
        }

        public const string AdvancedKey = "_advanced";

        /// <summary>Visible on its page: not advanced, or that page's "Show Advanced Settings" is on.</summary>
        public bool IsVisible(SettingItem it)
        {
            if (!it.Advanced) return true;
            double v;
            return _transient.TryGetValue(AdvancedKey, out v) && v != 0;
        }

        /// <summary>Pages by what the user wants to change (2026-12 redesign): one page per source with the
        /// same style choice, one shared colour page, details under "Show Advanced Settings". The items
        /// and their keys are unchanged, so every stored value keeps working.</summary>
        static List<Category> Regroup(List<Category> old)
        {
            var all = new Dictionary<string, SettingItem>(StringComparer.Ordinal);
            foreach (var c in old) foreach (var it in c.Items) if (!all.ContainsKey(it.Key)) all[it.Key] = it;
            var cats = new List<Category>();
            Action<string, string, string[], string[]> page = (title, desc, main, adv) =>
            {
                var c = new Category { Title = title, Description = desc };
                foreach (string k in main) { SettingItem it; if (all.TryGetValue(k, out it)) c.Items.Add(it); }
                if (adv != null && adv.Length > 0)
                {
                    c.Items.Add(new SettingItem
                    {
                        Key = AdvancedKey, Title = "Show Advanced Settings", Kind = ItemKind.Toggle, Transient = true,
                        Help = "Shows the detail values behind the style on every page. A style other than Custom sets them for you."
                    });
                    foreach (string k in adv) { SettingItem it; if (all.TryGetValue(k, out it)) { it.Advanced = true; c.Items.Add(it); } }
                }
                cats.Add(c);
            };
            page("Ambilight", "Switch the light on or off and see what it is doing.",
                 new[] { "outputEnabled", "_status", "captureBackend", "_restart", "_lastStop" }, null);
            page("LED Strip", "Your WLED controller and how the LEDs run round the screen. Use the Edge Colour Test to line them up.",
                 new[] { "wledIp", "_wledFind", "ledCount", "ledsTop", "ledsRight", "ledsBottom", "ledsLeft", "mapOffset", "mapReverse", "_layout", TestKey },
                 new[] { "wledPort" });
            page("Colours", "How the colours look, for every source: HDMI, the PS5 and streaming.",
                 new[] { "colourPreset", "yellowFix", "whiteR", "whiteG", "whiteB" },
                 new[] { "adaptiveGamma", "gamma", "saturation", "spatial", "black", "ppiSaturation", "ppiSpatial" });
            page("HDMI / PS5", "Consoles, set-top boxes and unprotected apps: the TV gives the whole picture.",
                 new[] { "videoPreset", "colourAreas", "bandFrac", "bars", "hdr", "staleMs", "stillOffMs", "ppiGameSettleMs" },
                 new[] { "alpha", "videoCut", "videoCalm", "targetFps" });
            page("Streaming", "Protected apps like Netflix and Disney+, and consoles in Game Mode on TVs that hide the picture there: the TV allows only a few measuring points.",
                 new[] { "ppiPreset", "ppiColourAreas", "ppiNotReadyFallback", "ppiBars", "ppiDarkDetail", "ppiSettleMs", "_settleRetest", "_settleInfo", "bandFrac" },
                 new[] { "ppiFocusMotion", "ppiZones", "ppiAlpha", "ppiCutAlpha", "ppiAlphaCut", "ppiDeadband", "ppiDespike", "ppiPunch" });
            page("Tests", "Test patterns on the LED strip. They keep running while you change values on other pages, until you set them to Off.",
                 new[] { SmoothTestKey, "_smoothInfo" }, null);
            page("Web Panel", "These settings in the browser of a phone or PC in your home network.",
                 new[] { WebPanelKey, WebPinKey, "_webInfo" }, null);
            page("Home Assistant", "Let Home Assistant or a script switch the light and read its status. Set-up guide: docs/home-assistant.md on GitHub.",
                 new[] { LocalApiKey, "_apiInfo", "_apiToken", "_apiNewToken" }, null);
            page("MQTT", "Every light setting in Home Assistant, through your MQTT broker. Set-up guide: docs/mqtt.md on GitHub.",
                 new[] { MqttKey, "_mqttInfo", "mqttHost", "mqttPort", "mqttUser", "mqttPassword" }, null);
            page("More", "Import, reset and version information.",
                 new[] { "_import", "_reset", "_about" }, null);
            return cats;
        }
    }
}
