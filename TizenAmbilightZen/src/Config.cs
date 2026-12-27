using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Tizen.Applications;

namespace TizenAmbilight
{
    static partial class Ambilight
    {
        // ================================================================ config

        /// <summary>Every tunable the app reads, resolved once at startup by <see cref="ReadConfig"/>
        /// and then adjusted live by the control channel (<see cref="ApplyControl"/>).</summary>
        sealed class Config
        {
            public bool OutputEnabled;          // master switch for UDP output; gates every send
            public int ZoneCount;
            public double Alpha;
            // ---- output brightness shaping ----
            public double Gain;
            public double Gamma;
            public double Black;        // blacks at/below this go to zero (kills the "milky" haze)
            // ---- adaptive temporal + spatial smoothing ----
            public double AlphaCut;     // mean per-channel frame delta above which we react FAST
            public double AlphaFast;    // alpha used for those frames (scene cuts)
            public double Spatial;      // perimeter neighbour blend, 0 = off (full picture: HDMI, PS5)
            public double PpiSpatial;   // the same blend on sampler frames (streaming / DRM)
            public double PpiSaturation; // colour intensity on sampler frames (streaming / DRM)
            // ---- calm streaming (DRM sampler) mode ----
            public double PpiAlpha;     // smoothing on sampler frames only (lower = calmer)
            public double PpiAlphaCut;  // delta that counts as a scene cut on sampler frames
            public double PpiCutAlpha;  // smoothing used for a scene cut on sampler frames (glide, not snap)
            public bool PpiPunch;       // cut punch on sampler frames
            public bool PpiDespike;     // median of the last three measurements per zone
            public int PpiDeadband;     // ignore per-channel changes up to this size on sampler frames
            public int PpiPreset;       // 0 = individual values, 1 calm, 2 balanced, 3 responsive
            public int VideoPreset;     // 0 = individual values, 1 film, 2 standard, 3 gaming
            public int ColourPreset;    // 0 = individual values, 1 natural, 2 vivid, 3 intense
            public bool VideoGlide;     // per-zone floating-point glide on the full picture too
            public bool PpiGlide;       // per-zone floating-point glide on sampler frames (0 = original whole-frame EMA)
            public int VideoCalm;       // still-picture deadband on the full picture
            public double VideoCut;     // per-zone change that counts as new on the full picture
            // ---- letterbox / pillarbox handling ----
            public bool Bars;           // master switch for black-bar detection
            // the sampler's glide values for HDMI in game mode (PS5): taken from the HDMI / PS5 Style
            public double GameAlpha, GameAlphaCut, GameCutAlpha; public int GameDeadband; public bool GameDespike;
            public int ColourAreas;     // HDMI / PS5: 0 Detailed, 1 Grouped, 2 Dominant (see ColourAreas.cs)
            public int PpiColourAreas;  // streaming: 0 Detailed, 1 Grouped
            public bool BarRows;        // also test ROWS (letterbox); see the ReadConfig note
            public int BarThresh;       // a row/column is bar if >=90% of it is below this
            public int BarHold;         // frames a new bar size must persist before being adopted
            // ---- ambience ----
            public double Punch;        // brief brightness/saturation overshoot on a cut, 0 = off
            public int PunchFrames;     // how many frames the punch decays over
            public double Floor;        // minimum zone level; 0 = true blacks
            // ---- stale content: a frozen picture must not hold the strip lit forever ----
            public double StaleMs;      // fade after the picture has not moved this long (0 = never)
            public double StaleLevel;   // dim factor to fade to (0.35 = 35%)
            // ---- colour handling ----
            public double Saturation;   // chroma expansion about neutral, applied before the matrix
            public bool Hdr;            // decode the plane as PQ-encoded HDR
            public bool Gamut;          // convert BT.2020 primaries -> BT.709 for the strip
            public int ZoneSample;      // pixel stride when averaging zones (1 = every pixel)
            public bool ZoneHexAll;     // report every zone in zone_sample_hex (audit tool)
            // ---- adaptive tone curve (see SceneGammaTarget) ----
            public bool AdaptiveGamma;          // drive gamma from the scene's brightness
            public double GammaMin, GammaMax;   // clamp range for the adapted gamma
            public double AdaptTauS;            // EMA time constant of the adaptation
            public int TargetFps;               // cap on the capture rate; 0 = uncapped
            public double WhiteR, WhiteG, WhiteB;   // per-channel white balance
            public double YellowFix;                // green taken back in yellow/orange only (WledOutput)
            public double BandFrac;
            // ---- endpoints. Empty = that feature is off; nothing is sent anywhere by default. ----
            public string WledIp;
            public int WledPort;
            public int WledTimeout;
            public string Endpoint;     // telemetry collector base URL
            public int StatsIntervalSec;
            public string PowerUrl;     // the TV's own local API (loopback)
            public bool WebPanel;       // web panel (see WebPanel.cs); off = no thread, no socket
            public string WebPin;       // never logged and never part of the telemetry
            public int WebPort;         // web panel and API share it
            public bool Api;            // local API (see WebApi.cs)
            public string ApiToken;     // never logged and never part of the telemetry
            public string ControlUrl;   // live control channel; GET returns the token body
            // ---- legacy file backend request ----
            public int RequestWidth;
            public int RequestHeight;
            // "video_plane" : secvideo_api_capture_video_main -> the VIDEO plane, in memory (no file)
            // "file"        : the legacy dc_request_capture_to_file_sync PNG-file path
            // "ppi"         : the libvideoenhance ppi_ve_* hardware pixel sampler (forced; the plane also
            //                 falls back to it automatically on rc=-4)
            public string CaptureBackend;
            // ---- zone -> LED mapping (see WledOutput.BuildDrgbMapped) ----
            public int MapOffset;
            public bool MapReverse;
            public int LedCount;        // physical LEDs to drive; LEDs past ZoneCount are sent black
            // explicit zones per edge (walk order); all 0 = proportional split (see ZoneLayout.EdgeOverride)
            public int EdgeTop, EdgeRight, EdgeBottom, EdgeLeft;
            public int PpiZones;
            public int PpiSettleMs;     // sampler settle time; -1 = what the TV reports (also 0 from the settings app)
            public bool PpiFocusMotion; // one of the two slots goes to the point that changes most (PpiCapture)
            public int MenuFadeMs;             // fade-out when a film ends in an app menu (0 = hard off)
            public bool PpiNotReadyFallback;   // long rc=-1 right after video frames = protected video (seen on a 2025 S90H)
            public bool TestPattern;    // send the 4-edge colour test instead of the ambilight
            public int CompressType;
            public int JpegQuality;

            public bool HasWled { get { return !string.IsNullOrEmpty(WledIp); } }

            public Config Clone() { return (Config)MemberwiseClone(); }
            public bool HasTelemetry { get { return !string.IsNullOrEmpty(Endpoint); } }
            public bool HasControl { get { return !string.IsNullOrEmpty(ControlUrl); } }

            public Dictionary<string, object> ToJson()
            {
                return new Dictionary<string, object>
                {
                    { "config_source", ConfigFile.Source },
                    { "output_enabled", OutputEnabled },
                    { "zone_count", (long)ZoneCount },
                    { "led_count", (long)LedCount },
                    { "user_settings_source", ConfigFile.UserSource },
                    { "settings_dir", LinkDir },
                    { "settings_app", _uiHeartbeat ?? "closed" },
                    { "edge_counts", EdgeTop + "," + EdgeRight + "," + EdgeBottom + "," + EdgeLeft },
                    { "smoothing_alpha", Alpha },
                    { "border_band_frac", BandFrac },
                    { "wled_ip", WledIp },
                    { "wled_port", (long)WledPort },
                    { "wled_timeout_s", (long)WledTimeout },
                    { "probe_endpoint", Endpoint },
                    { "control_url", ControlUrl },
                    { "stats_interval_s", (long)StatsIntervalSec },
                    { "power_state_url", PowerUrl },
                    { "capture_backend", CaptureBackend },
                    { "request_width", (long)RequestWidth },
                    { "request_height", (long)RequestHeight },
                    { "compress_type", (long)CompressType },
                    { "jpeg_quality", (long)JpegQuality },
                };
            }
        }

        // ---- setting lookup: Tizen Preference (if the app ever set one) > settings.json (on-TV
        //      settings app) > config.json > default ----

        static bool PrefBool(string key, bool dflt)
        {
            try
            {
                if (Preference.Contains(key))
                {
                    object v = Preference.Get<bool>(key);
                    return (v is bool) && (bool)v;
                }
            }
            catch { }
            double d;
            return ConfigFile.TryGetDouble(key, out d) ? d != 0 : dflt;
        }

        static int PrefInt(string key, int dflt)
        {
            try { if (Preference.Contains(key)) return Preference.Get<int>(key); }
            catch { }
            double d;
            if (ConfigFile.TryGetDouble(key, out d) && d >= int.MinValue && d <= int.MaxValue)
                return (int)Math.Round(d);
            return dflt;
        }

        static double PrefDouble(string key, double dflt)
        {
            try
            {
                if (Preference.Contains(key))
                {
                    object v = Preference.Get<double>(key);
                    if (v != null) return Convert.ToDouble(v);
                }
            }
            catch { }
            double d;
            return ConfigFile.TryGetDouble(key, out d) ? d : dflt;
        }

        static string PrefString(string key, string dflt)
        {
            try
            {
                if (Preference.Contains(key))
                {
                    string v = Preference.Get<string>(key);
                    if (!string.IsNullOrEmpty(v)) return v;
                }
            }
            catch { }
            string s;
            return ConfigFile.TryGetString(key, out s) ? s.Trim() : dflt;
        }

        /// <summary>Find and load config.json. The TPK puts it in <c>res/</c>; the app's assembly runs
        /// from <c>bin/</c>, so the sibling path is the fallback if the framework directory API is
        /// unavailable.</summary>
        static void LoadConfigFile()
        {
            string resDir = null;
            try { resDir = Application.Current?.DirectoryInfo?.Resource; } catch { }
            string binDir = AppDomain.CurrentDomain.BaseDirectory ?? "";
            ConfigFile.Load(
                string.IsNullOrEmpty(resDir) ? null : System.IO.Path.Combine(resDir, "config.json"),
                System.IO.Path.Combine(binDir, "..", "res", "config.json"));
            PublishDefaults(resDir, binDir);
            ConfigFile.LoadUser(UserSettingsPath);
        }

        static bool _defaultsPublished;
        /// <summary>The settings app is its own package and cannot read this package's res/, so copy the
        /// bundled config.json next to settings.json as defaults.json (the values Reset returns to).
        /// Once per process, and only when the content differs, so flash is not rewritten each boot.</summary>
        static void PublishDefaults(string resDir, string binDir)
        {
            if (_defaultsPublished) return;
            _defaultsPublished = true;
            try
            {
                string src = string.IsNullOrEmpty(resDir) ? null : System.IO.Path.Combine(resDir, "config.json");
                if (src == null || !System.IO.File.Exists(src)) src = System.IO.Path.Combine(binDir, "..", "res", "config.json");
                if (!System.IO.File.Exists(src)) return;
                string dst = System.IO.Path.Combine(LinkDir, UserSettings.DefaultsFileName);
                string body = System.IO.File.ReadAllText(src);
                if (System.IO.File.Exists(dst) && System.IO.File.ReadAllText(dst) == body) return;
                if (System.IO.File.Exists(dst))
                {
                    // An update from a self-built package (own config.json) to the release build must
                    // not lose the owner's WLED address and layout: see UserSettings.CarryLocalDefaults.
                    var user = UserSettings.Read(UserSettingsPath);
                    int carried = UserSettings.CarryLocalDefaults(UserSettings.Read(dst), ConfigFile.Parse(body), user);
                    if (carried > 0)
                    {
                        UserSettings.Write(UserSettingsPath, user);
                        L("kept " + carried + " local start values from the previous build in settings.json");
                    }
                }
                UserSettings.WriteText(dst, body);
            }
            catch (Exception e) { L("defaults.json publish failed: " + e.GetType().Name + ": " + e.Message); }
        }

        static string _dataDir;
        /// <summary>This package's private data directory (fallback for <see cref="LinkDir"/>).</summary>
        static string DataDir
        {
            get
            {
                if (_dataDir != null) return _dataDir;
                string d = null;
                try { d = Application.Current?.DirectoryInfo?.Data; } catch { }
                if (string.IsNullOrEmpty(d))
                    d = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? "", "..", "data");
                _dataDir = d;
                return d;
            }
        }
        static string _linkDir;
        /// <summary>Where the files shared with the settings app live: this package's shared/trusted
        /// directory, which Tizen opens to packages signed with the same author certificate. The
        /// settings app is a separate package because a package holding both apps left this service
        /// unable to start after every update on the reference TV (only a fresh install recovered it).
        /// Falls back to the private data directory when shared/trusted is unavailable. The first
        /// time it is resolved, a settings.json left in data/ by the earlier one-package build is
        /// moved over so the user's values survive the change.</summary>
        static string LinkDir
        {
            get
            {
                if (_linkDir != null) return _linkDir;
                string d = null;
                try { d = Application.Current?.DirectoryInfo?.SharedTrusted; } catch { }
                if (string.IsNullOrEmpty(d) || !System.IO.Directory.Exists(d)) d = DataDir;
                else
                {
                    try
                    {
                        string oldPath = System.IO.Path.Combine(DataDir, UserSettings.FileName);
                        string newPath = System.IO.Path.Combine(d, UserSettings.FileName);
                        // copy, not move: a renamed file keeps its private-data label, which the
                        // settings package could not read; a new file takes the shared one
                        if (System.IO.File.Exists(oldPath) && !System.IO.File.Exists(newPath))
                        {
                            System.IO.File.WriteAllBytes(newPath, System.IO.File.ReadAllBytes(oldPath));
                            System.IO.File.Delete(oldPath);
                        }
                        foreach (string f in new[] { UserSettings.HeartbeatFileName, UserSettings.StatusFileName, UserSettings.ErrorFileName })
                            System.IO.File.Delete(System.IO.Path.Combine(DataDir, f));
                    }
                    catch { }
                }
                _linkDir = d;
                return d;
            }
        }
        static string UserSettingsPath { get { return System.IO.Path.Combine(LinkDir, UserSettings.FileName); } }
        static string HeartbeatPath { get { return System.IO.Path.Combine(LinkDir, UserSettings.HeartbeatFileName); } }
        static string ErrorPath { get { return System.IO.Path.Combine(LinkDir, UserSettings.ErrorFileName); } }
        static string StatusPath { get { return System.IO.Path.Combine(LinkDir, UserSettings.StatusFileName); } }

        /// <summary>The values last resolved from the files, so a reload can tell which ones the user
        /// actually changed. Only those are copied onto the live config: a value tuned through the
        /// control channel stays as it is unless the same setting was changed on the TV.</summary>
        static Config _resolved;

        /// <summary>Re-read settings.json (and config.json) and apply what changed, live. Returns the
        /// changed field names, empty when nothing changed. Render-loop thread only.</summary>
        static List<string> ApplyUserSettings(Config cfg)
        {
            // ReadConfig also writes these statics; keep their live values unless the file changed them
            double peak = VideoPlaneCapture.HdrPeakNits;
            int settle = PpiCapture.SleepOverrideMs;
            int pz = PpiCapture.PzRequested;
            Config prev = _resolved;
            Config next = ReadConfig();
            _resolved = next;
            var changed = new List<string>();
            if (prev == null) return changed;
            VideoPlaneCapture.HdrPeakNits = peak;
            if (prev.PpiSettleMs == next.PpiSettleMs) PpiCapture.SleepOverrideMs = settle;   // a live psleep token survives
            if (prev.PpiZones == next.PpiZones) PpiCapture.PzRequested = pz;
            foreach (var f in typeof(Config).GetFields())
            {
                object a = f.GetValue(prev), b = f.GetValue(next);
                if (Equals(a, b)) continue;
                f.SetValue(cfg, b);
                changed.Add(f.Name);
            }
            cfg.MapOffset = ((cfg.MapOffset % cfg.ZoneCount) + cfg.ZoneCount) % cfg.ZoneCount;
            if (cfg.AlphaFast < cfg.Alpha) cfg.AlphaFast = cfg.Alpha;
            return changed;
        }

        static Config ReadConfig()
        {
            LoadConfigFile();
            var c = new Config();
            // Gates every UDP send. With no wledIp configured there is nowhere to send anyway, so
            // defaulting to true only means "drive the strip once one is configured".
            c.OutputEnabled = PrefBool("outputEnabled", true);

            // ---- strip size. Set ledCount to the strip's LED count; zones follow it unless set. ----
            // zoneCount < ledCount leaves the extra LEDs black (e.g. LEDs hidden behind a stand).
            int leds = PrefInt("ledCount", 0), zones = PrefInt("zoneCount", 0);
            // Per-edge counts (ledsTop/Right/Bottom/Left) describe the strip exactly; when all four are
            // set they fix the zone total, and ledCount defaults to it.
            int eT = PrefInt("ledsTop", 0), eR = PrefInt("ledsRight", 0), eB = PrefInt("ledsBottom", 0), eL = PrefInt("ledsLeft", 0);
            bool edges = eT >= 1 && eR >= 1 && eB >= 1 && eL >= 1 &&
                         (long)eT + eR + eB + eL <= WledOutput.MaxDrgbLeds;
            if (edges)
            {
                zones = eT + eR + eB + eL;
                c.EdgeTop = eT; c.EdgeRight = eR; c.EdgeBottom = eB; c.EdgeLeft = eL;
                if (leds > 0 && leds < zones) leds = zones;
            }
            ZoneLayout.EdgeOverride = edges ? new[] { eT, eR, eB, eL } : null;
            if (leds <= 0 && zones <= 0) { leds = DefaultZoneCount; zones = DefaultZoneCount; }
            else if (zones <= 0) zones = leds;
            else if (leds <= 0) leds = zones;
            c.ZoneCount = Math.Max(4, Math.Min(WledOutput.MaxDrgbLeds, zones));
            c.LedCount = Math.Max(4, Math.Min(WledOutput.MaxDrgbLeds, leds));

            c.Alpha = PrefDouble("alpha", 0.25);
            if (c.Alpha <= 0.0) c.Alpha = 1.0;
            if (c.Alpha > 1.0) c.Alpha = 1.0;
            c.Gain = PrefDouble("gain", 1.0);
            if (c.Gain < 0.1) c.Gain = 0.1;
            if (c.Gain > 8.0) c.Gain = 8.0;
            // Brightness belongs in GAMMA, not gain: gain multiplies the top of the range and clips it
            // (gain 1.25 flattened everything above a zone average of ~200 to 255), whereas gamma lifts
            // the mid-tones and cannot clip.
            // 1.5 because the plane is PRE-TONE-MAP and the TV brightens it substantially for display,
            // so a faithful mapping reads darker than the screen. Measured on a real film: 96% of its
            // pixels sat at PQ codes 16-31 (0.09-0.28 nits), where gamma 1.2 left the LEDs at 0.2%.
            // This is the manual curve; with adaptiveGamma on it is only the fallback.
            c.Gamma = PrefDouble("gamma", 1.5);
            if (c.Gamma < 1.0) c.Gamma = 1.0;
            if (c.Gamma > 4.0) c.Gamma = 4.0;
            // ADAPTIVE TONE CURVE. One static gamma cannot suit both a film sitting at 0.09-0.28 nits
            // and a bright game. The surround-gamma rule says a darker viewing condition wants a
            // HIGHER gamma; taking the scene itself as the "surround" gives a content-adaptive curve,
            // the same idea as HDR10+ / SMPTE ST 2094 dynamic metadata and madVR's dynamic target nits.
            c.ZoneHexAll = PrefInt("zoneHexAll", 0) != 0;
            c.AdaptiveGamma = PrefInt("adaptiveGamma", 1) != 0;
            c.GammaMin = Math.Max(0.5, Math.Min(3.0, PrefDouble("gammaMin", 1.15)));
            c.GammaMax = Math.Max(c.GammaMin, Math.Min(4.0, PrefDouble("gammaMax", 1.6)));
            // ~2 s: slow enough that the strip never visibly pumps between scenes, which is the failure
            // mode of any content-adaptive tone curve. Game engines use tau ~1.1 s for tonemapping.
            c.AdaptTauS = Math.Max(0.2, Math.Min(60.0, PrefDouble("adaptTau", 2.0)));
            // Black crush. MUST STAY BELOW `floor` when a floor is used: the floor is applied BEFORE
            // this tone map, so a black level above it maps the floored value to 0 and silently turns
            // the floor off. 12 because the content's black level is PQ code 16 (0.087 nits), which the
            // transfer maps to ~10: 12 keeps code 16 at exactly 0 while letting code 24 reach 17. At 20
            // it deleted most of a dark film (66% of its pixels sat at codes 16-23). Raise it only if
            // blacks look lifted; lower it only if a genuinely black frame glows.
            c.Black = PrefDouble("black", 12);
            if (c.Black < 0) c.Black = 0;
            if (c.Black > 200) c.Black = 200;
            c.AlphaCut = PrefDouble("alphaCut", 18);
            if (c.AlphaCut < 0) c.AlphaCut = 0;
            c.AlphaFast = PrefDouble("alphaFast", 0.75);
            if (c.AlphaFast < 0.02) c.AlphaFast = 0.02;
            if (c.AlphaFast > 1.0) c.AlphaFast = 1.0;
            if (c.AlphaFast < c.Alpha) c.AlphaFast = c.Alpha;
            // Calm streaming mode. Applies only while the hardware sampler carries the strip (DRM
            // content); the video-plane path (YouTube, games, TV) keeps alpha/alphaCut/punch.
            c.PpiAlpha = PrefDouble("ppiAlpha", 0.12);
            if (c.PpiAlpha < 0.02) c.PpiAlpha = 0.02;
            if (c.PpiAlpha > 1.0) c.PpiAlpha = 1.0;
            c.PpiAlphaCut = PrefDouble("ppiAlphaCut", 60);
            if (c.PpiAlphaCut < 0) c.PpiAlphaCut = 0;
            c.PpiCutAlpha = PrefDouble("ppiCutAlpha", 0.25);
            if (c.PpiCutAlpha < 0.02) c.PpiCutAlpha = 0.02;
            if (c.PpiCutAlpha > 1.0) c.PpiCutAlpha = 1.0;
            c.PpiPunch = PrefInt("ppiPunch", 0) != 0;
            c.PpiDespike = PrefInt("ppiDespike", 1) != 0;
            c.PpiDeadband = Math.Max(0, Math.Min(40, PrefInt("ppiDeadband", 3)));

            // ---- presets: a preset overrides the individual values; 0 = use the individual values ----
            c.PpiPreset = Math.Max(0, Math.Min(4, PrefInt("ppiPreset", 2)));
            switch (c.PpiPreset)
            {   // still-picture smoothing / scene-cut threshold / scene-cut glide / still-picture calm
                // the threshold is PER ZONE (largest channel change), so it sits higher than the old whole-frame mean
                case 1: c.PpiAlpha = 0.07; c.PpiAlphaCut = 70; c.PpiCutAlpha = 0.15; c.PpiDeadband = 6; break; // calm
                case 2: c.PpiAlpha = 0.09; c.PpiAlphaCut = 55; c.PpiCutAlpha = 0.22; c.PpiDeadband = 5; break; // balanced
                case 3: c.PpiAlpha = 0.12; c.PpiAlphaCut = 45; c.PpiCutAlpha = 0.30; c.PpiDeadband = 3; break; // lively
                case 4: c.PpiAlpha = 0.16; c.PpiAlphaCut = 35; c.PpiCutAlpha = 0.45; c.PpiDeadband = 2; break; // responsive
            }
            if (c.PpiPreset > 0) { c.PpiDespike = c.PpiPreset < 4; c.PpiPunch = false; }
            // HDMI in game mode runs on the sampler too (the TV withholds the picture), but it is the PS5: it
            // follows the HDMI / PS5 Style (Calm..Responsive = the same four sampler styles), Custom = streaming's
            int vp = Math.Max(0, Math.Min(4, PrefInt("videoPreset", 0)));
            c.GameAlpha = c.PpiAlpha; c.GameAlphaCut = c.PpiAlphaCut; c.GameCutAlpha = c.PpiCutAlpha; c.GameDeadband = c.PpiDeadband; c.GameDespike = c.PpiDespike;
            switch (vp)
            {
                case 1: c.GameAlpha = 0.07; c.GameAlphaCut = 70; c.GameCutAlpha = 0.15; c.GameDeadband = 6; c.GameDespike = true; break;
                case 2: c.GameAlpha = 0.09; c.GameAlphaCut = 55; c.GameCutAlpha = 0.22; c.GameDeadband = 5; c.GameDespike = true; break;
                case 3: c.GameAlpha = 0.12; c.GameAlphaCut = 45; c.GameCutAlpha = 0.30; c.GameDeadband = 3; c.GameDespike = true; break;
                case 4: c.GameAlpha = 0.16; c.GameAlphaCut = 35; c.GameCutAlpha = 0.45; c.GameDeadband = 2; c.GameDespike = false; break;
            }
            c.VideoGlide = PrefInt("videoGlide", 1) != 0;
            c.PpiGlide = PrefInt("ppiGlide", 1) != 0;
            c.VideoCalm = Math.Max(0, Math.Min(40, PrefInt("videoCalm", 3)));
            c.VideoCut = Math.Max(0, Math.Min(255, PrefDouble("videoCut", 40)));
            c.VideoPreset = Math.Max(0, Math.Min(4, PrefInt("videoPreset", 0)));
            switch (c.VideoPreset)
            {
                // AlphaFast is the glide speed for a zone that changes by more than VideoCut (per zone)
                case 1: c.Alpha = 0.12; c.AlphaCut = 28; c.AlphaFast = 0.25; c.VideoCut = 70; c.VideoCalm = 5; break; // film (punch off below)
                case 2: c.Alpha = 0.18; c.AlphaCut = 24; c.AlphaFast = 0.35; c.VideoCut = 55; c.VideoCalm = 4; break; // standard (punch off below)
                case 3: c.Alpha = 0.30; c.AlphaCut = 18; c.AlphaFast = 0.50; c.VideoCut = 40; c.VideoCalm = 3; break; // lively (was "gaming")
                case 4: c.Alpha = 0.45; c.AlphaCut = 14; c.AlphaFast = 0.65; c.VideoCut = 30; c.VideoCalm = 2; break; // responsive
            }
            // 0.50 because the blur is applied once per frame to an output copy. It used to be applied
            // in place to the EMA state, so it compounded frame over frame and a smaller number gave
            // a far wider halo than it suggested.
            c.Spatial = PrefDouble("spatial", 0.50);
            if (c.Spatial < 0) c.Spatial = 0;
            if (c.Spatial > 1.0) c.Spatial = 1.0;
            // Streaming has its own blend and colour: the sampler measures only a few points (12-24)
            // where the full picture has one zone per LED, so it usually wants more blend.
            c.PpiSpatial = Math.Max(0.0, Math.Min(1.0, PrefDouble("ppiSpatial", 0.50)));
            c.PpiSaturation = Math.Max(0.0, Math.Min(4.0, PrefDouble("ppiSaturation", 1.0)));
            // Bar detection. Columns (pillarbox) detected real 4:3 content on hardware. Rows
            // (letterbox) default OFF: the video plane is scaled to fill the requested box, so on the
            // reference TV it carried no letterbox rows and the row test only produced false
            // positives (observed cropping 25% of the picture). `barRows=1` re-enables it for a
            // device whose plane does carry them.
            c.Bars = PrefInt("bars", 1) != 0;
            c.BarRows = PrefInt("barRows", 0) != 0;
            // 18, not 24. A genuine bar reads the PQ black level (16, measured); dark PICTURE reads
            // 21-26, so 24 cropped real picture whenever a scene went dark. The detector also
            // requires flatness, so this only has to clear the black level.
            c.BarThresh = PrefInt("barThresh", 18);
            if (c.BarThresh < 17) c.BarThresh = 17;   // bars read exactly 16 and the test is `< thr`,
                                                      // so anything <= 16 matches nothing at all
            if (c.BarThresh > 80) c.BarThresh = 80;
            c.BarHold = PrefInt("barHold", 8);
            if (c.BarHold < 1) c.BarHold = 1;
            if (c.BarHold > 90) c.BarHold = 90;
            c.Punch = PrefDouble("punch", 0.15);
            if (c.Punch < 0) c.Punch = 0;
            if (c.Punch > 1.0) c.Punch = 1.0;
            if (c.VideoPreset == 1 || c.VideoPreset == 2) c.Punch = 0;
            c.PunchFrames = PrefInt("punchFrames", 5);
            if (c.PunchFrames < 0) c.PunchFrames = 0;
            if (c.PunchFrames > 60) c.PunchFrames = 60;
            // Ambient floor, default 0 = true blacks. A floor and true blacks are mutually exclusive:
            // the floor lifts exactly the zones that should be off. Must exceed `black` to have any
            // effect (see the Black note above).
            c.Floor = PrefDouble("floor", 0);
            if (c.Floor < 0) c.Floor = 0;
            if (c.Floor > 255) c.Floor = 255;
            c.StaleMs = PrefDouble("staleMs", 6000);
            if (c.StaleMs < 0) c.StaleMs = 0;
            c.StaleLevel = PrefDouble("staleLevel", 0.35);
            if (c.StaleLevel < 0) c.StaleLevel = 0;
            if (c.StaleLevel > 1.0) c.StaleLevel = 1.0;
            // 1.0 = no chroma exaggeration. Scaling chroma preserves hue and cannot create colour in
            // a grey zone; it compensates for per-zone U/V averaging, which is a vector mean and pulls
            // mixed-hue content toward neutral (measured mean output saturation 0.17 at 1.0 vs 0.31 at
            // 1.8). Raise toward ~1.4 for a deliberately more vivid look; above ~1.5 the soft gamut
            // map starts pulling chroma back.
            c.Saturation = PrefDouble("saturation", 1.0);
            if (c.Saturation < 0.0) c.Saturation = 0.0;
            if (c.Saturation > 4.0) c.Saturation = 4.0;
            // The plane carries PQ-encoded HDR on the reference TV (luma ceiling 148 on two unrelated
            // contents = the PQ code for 203 nits). Set 0 only if your device delivers SDR.
            c.Hdr = PrefInt("hdr", 1) != 0;
            // HDR reference white in nits: what maps to full scale. 203 is the BT.2408 diffuse white.
            VideoPlaneCapture.HdrPeakNits = Math.Max(100.0, Math.Min(4000.0, PrefDouble("peak", 203.0)));
            c.Gamut = PrefInt("gamut", 1) != 0;
            // Stride 3 scans ~9x fewer pixels per zone at 1.4% mean error against every pixel. Zone
            // extraction, not capture, was the frame-rate ceiling.
            c.ZoneSample = Math.Max(1, Math.Min(8, PrefInt("zoneSample", 3)));
            // RESOURCE CAP. Uncapped the loop runs at ~55 fps, but ambient light reads as continuous
            // at ~25. Capping removes whole capture calls (about two thirds of a frame) instead of
            // shaving cheap arithmetic.
            c.TargetFps = Math.Max(0, Math.Min(120, PrefInt("targetFps", 25)));
            c.WhiteR = Math.Max(0.1, Math.Min(4.0, PrefDouble("whiteR", 1.0)));
            c.WhiteG = Math.Max(0.1, Math.Min(4.0, PrefDouble("whiteG", 1.0)));
            c.WhiteB = Math.Max(0.1, Math.Min(4.0, PrefDouble("whiteB", 1.0)));
            WledOutput.WhiteR = c.WhiteR; WledOutput.WhiteG = c.WhiteG; WledOutput.WhiteB = c.WhiteB;
            c.YellowFix = Math.Max(0.0, Math.Min(0.7, PrefDouble("yellowFix", 0.0)));
            WledOutput.YellowFix = c.YellowFix;
            c.BandFrac = PrefDouble("bandFrac", 0.08);
            if (c.BandFrac <= 0.0) c.BandFrac = 0.08;
            if (c.BandFrac < 0.02) c.BandFrac = 0.02;
            if (c.BandFrac > 0.5) c.BandFrac = 0.5;

            // ---- endpoints: all empty by default, so a fresh install sends nothing anywhere ----
            c.WledIp = PrefString("wledIp", "");
            c.WledPort = PrefInt("wledPort", WledOutput.DefaultPort);
            if (c.WledPort < 1 || c.WledPort > 65535) c.WledPort = WledOutput.DefaultPort;
            c.WledTimeout = PrefInt("wledTimeout", WledOutput.DefaultTimeoutSeconds);
            if (c.WledTimeout < 1) c.WledTimeout = 1;
            if (c.WledTimeout > 255) c.WledTimeout = 255;
            c.Endpoint = PrefString("probeEndpoint", "").TrimEnd('/');
            c.StatsIntervalSec = PrefInt("statsIntervalSec", 5);
            if (c.StatsIntervalSec < 1) c.StatsIntervalSec = 1;
            c.PowerUrl = PrefString("powerStateUrl", PowerStateProbe.DefaultUrl);
            c.ControlUrl = PrefString("controlUrl", "");
            c.WebPanel = PrefBool("webPanel", false);
            c.WebPin = PrefString("webPin", "");
            c.Api = PrefBool("apiEnabled", false);
            c.ApiToken = PrefString("apiToken", "");
            c.WebPort = PrefInt("webPort", global::TizenAmbilight.WebPanel.DefaultPort);
            if (c.WebPort < 1024 || c.WebPort > 65535) c.WebPort = global::TizenAmbilight.WebPanel.DefaultPort;

            // ---- mapping: which LED shows zone 0, and which way the ring runs ----
            c.MapOffset = PrefInt("mapOffset", 0);
            c.MapOffset = ((c.MapOffset % c.ZoneCount) + c.ZoneCount) % c.ZoneCount;
            c.MapReverse = PrefInt("mapReverse", 0) != 0;

            c.CaptureBackend = PrefString("captureBackend", VideoPlaneCapture.BackendName);
            if (c.CaptureBackend != VideoPlaneCapture.BackendName && c.CaptureBackend != "file" && c.CaptureBackend != PpiCapture.BackendName)
                c.CaptureBackend = VideoPlaneCapture.BackendName;
            // ppi_ve fallback tunables (only used while the plane is DRM-withheld, or with captureBackend "ppi").
            // pz: positions measured round the ring. More = finer picture, slower per-zone refresh.
            // ppiSettleMs: -1 = the settle time the TV reports (default); >=0 overrides it.
            c.PpiZones = Math.Max(4, Math.Min(73, PrefInt("ppiZones", 24)));
            PpiCapture.PzRequested = c.PpiZones;
            // 0 from the settings app means "the TV's value": a zero wait only ever returns stale reads
            c.PpiSettleMs = Math.Max(-1, Math.Min(200, PrefInt("ppiSettleMs", -1)));
            if (c.PpiSettleMs == 0) c.PpiSettleMs = -1;
            PpiCapture.SleepOverrideMs = c.PpiSettleMs;
            c.PpiFocusMotion = PrefInt("ppiFocusMotion", 0) != 0;
            PpiCapture.FocusMotion = c.PpiFocusMotion;
            // Settings: "Light in App Menus". On the S90H rc=-1 = an app's menu (Netflix browse), rc=-4 = the
            // film itself. Off (default, as in v1.2.4): no light in app menus.
            c.PpiNotReadyFallback = PrefInt("ppiNotReadyFallback", 0) != 0;
            c.MenuFadeMs = Math.Max(0, Math.Min(1000, PrefInt("menuFadeMs", 500)));   // blocks the render loop meanwhile
            // Game Mode Measure Wait (settings app): 0 = Auto, else a fixed wait in game mode
            int gm = PrefInt("ppiGameSettleMs", 0);
            PpiCapture.GameManualMs = gm >= 10 && gm <= 60 ? gm : 0;
            PpiCapture.BarsEnabled = PrefInt("ppiBars", 1) != 0;
            c.ColourAreas = Math.Max(0, Math.Min(2, PrefInt("colourAreas", 0)));
            c.PpiColourAreas = Math.Max(0, Math.Min(1, PrefInt("ppiColourAreas", 0)));   // too few points for Dominant
            PpiCapture.DarkDetail = PrefInt("ppiDarkDetail", 0) != 0;   // Settings: Dark Detail   // streaming black-bar detection (Settings: Detect Black Bars)
            c.RequestWidth = PrefInt("requestWidth", CaptureApi.RequestWidth);
            if (c.RequestWidth < 16) c.RequestWidth = 16;
            if (c.RequestWidth > 3840) c.RequestWidth = 3840;
            c.RequestHeight = PrefInt("requestHeight", CaptureApi.RequestHeight);
            if (c.RequestHeight < 16) c.RequestHeight = 16;
            if (c.RequestHeight > 2160) c.RequestHeight = 2160;
            c.CompressType = PrefInt("compressType", CaptureApi.CompressPng);
            if (c.CompressType != CaptureApi.CompressPng && c.CompressType != CaptureApi.CompressJpeg)
                c.CompressType = CaptureApi.CompressPng;
            c.JpegQuality = PrefInt("jpegQuality", CaptureApi.JpegQuality);
            if (c.JpegQuality < 1) c.JpegQuality = 1;
            if (c.JpegQuality > 100) c.JpegQuality = 100;
            // Colour style preset: overrides the individual picture values; 0 = use them.
            c.ColourPreset = Math.Max(0, Math.Min(3, PrefInt("colourPreset", 0)));
            switch (c.ColourPreset)
            {
                case 1: c.Spatial = 0.50; c.Saturation = 1.00; c.AdaptiveGamma = true;  c.Gamma = 1.5; c.Black = 12; break; // natural (original)
                case 2: c.Spatial = 0.20; c.Saturation = 1.40; c.AdaptiveGamma = false; c.Gamma = 1.3; c.Black = 8;  break; // vivid
                case 3: c.Spatial = 0.10; c.Saturation = 1.70; c.AdaptiveGamma = false; c.Gamma = 1.2; c.Black = 6;  break; // intense
            }
            return c;
        }

        /// <summary>Zones (and LEDs) when neither ledCount nor zoneCount is configured.</summary>
        const int DefaultZoneCount = 73;
    }
}
