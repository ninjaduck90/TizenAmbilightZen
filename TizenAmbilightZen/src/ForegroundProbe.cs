using System;
using System.Collections.Generic;
using System.Linq;
using Tizen.Applications;

namespace TizenAmbilight
{
    /// <summary>
    /// Which kind of app is in the foreground (read-only). Used to hand back faster when a film ends in
    /// another app (Light in App Menus off) and to drop the old letterbox when the source changes; also
    /// reported in telemetry. Only a kind (home, settings, hdmi/tv, other app) plus the id for Samsung/Tizen
    /// system apps. Nothing is changed.
    /// </summary>
    static class ForegroundProbe
    {
        static string _last = "not run";
        static int _fails;
        static long _runs;

        public static string Kind(string id)
        {
            string s = (id ?? "").ToLowerInvariant();
            if (s.Contains("home") || s.Contains("smarthub") || s.Contains("launcher")) return "home";
            if (s.Contains("setting") || s.Contains("menu")) return "settings";
            if (s.Contains("hdmi") || s.Contains("tv-viewer") || s.Contains("tvviewer") || s.Contains("source") || s.Contains("tvplayer")) return "hdmi/tv";
            return "other app";
        }

        /// <summary>One read; never throws. Gives up for good after 5 failures.</summary>
        public static string Probe()
        {
            if (_fails >= 5) return _last;
            try
            {
                var t = ApplicationManager.GetRunningApplicationsAsync();
                if (!t.Wait(800)) { _fails++; return _last = "timeout"; }
                var fg = new List<string>();
                foreach (var c in t.Result)
                {
                    try
                    {
                        if (c.State != ApplicationRunningContext.AppState.Foreground) continue;
                        string id = c.ApplicationId ?? "";
                        if (id.StartsWith("dev.ninjaduck90.", StringComparison.Ordinal)) { fg.Add("this app"); continue; }
                        bool system = id.StartsWith("com.samsung.", StringComparison.Ordinal) || id.StartsWith("org.tizen.", StringComparison.Ordinal);
                        fg.Add(Kind(id) + (system ? " (" + id + ")" : ""));
                    }
                    catch { }
                }
                _runs++;
                return _last = fg.Count == 0 ? "no foreground app reported" : string.Join(", ", fg.Distinct());
            }
            catch (Exception e) { _fails++; return _last = "error: " + e.GetType().Name + ": " + e.Message; }
        }

        public static long Runs { get { return _runs; } }

        static DateTime _lastProbeUtc = DateTime.MinValue;
        /// <summary>The last answer, read again only when older than maxAgeSec (telemetry: the call blocks the
        /// render loop for up to 0.8 s).</summary>
        public static string Cached(double maxAgeSec)
        {
            if ((DateTime.UtcNow - _lastProbeUtc).TotalSeconds < maxAgeSec) return _last;
            _lastProbeUtc = DateTime.UtcNow;
            return Probe();
        }
    }
}
