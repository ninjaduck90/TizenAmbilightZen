using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace TizenAmbilight
{
    /// <summary>
    /// Remembers how the service ended the last time ("Last Stop"). The TV can end a background service without
    /// asking it (SIGKILL), and then nothing is left that says so. So the running service leaves a sign of life in
    /// <c>last-run.json</c>; the next start reads it. No end noted there and the TV not restarted since = the
    /// service was ended from outside or crashed in native code.
    ///
    /// The file is not flushed to the disk: it only has to outlive the process, not the TV, so it costs next to
    /// no flash writes. I/O worker, and the handlers of the ways to end. No Tizen dependency: covered by the self-test.
    /// </summary>
    sealed class LifeSign
    {
        public const string RunFile = "last-run.json", StopFile = "last-stop.json";
        const double BeatSec = 30, BeatIdleSec = 600;     // screen on / off

        readonly string _dir, _version, _boot;
        readonly DateTime _start;
        readonly object _lock = new object();
        DateTime _beat = DateTime.MinValue;
        string _mode = "", _lastMode;
        bool _on = true, _ended;
        long _appMb = -1, _freeMb = -1, _firstMb = -1;

        /// <summary>Memory of the service and what the TV has left, in MB as of the last sign of life; -1 = unknown.</summary>
        public long AppMb { get { lock (_lock) return _appMb; } }
        public long FreeMb { get { lock (_lock) return _freeMb; } }

        /// <summary>The last unexpected stop as one line, "" when there was none.</summary>
        public string LastStop { get; private set; }

        public LifeSign(string dir, string version, string bootId, DateTime utcNow)
        {
            _dir = dir; _version = version; _boot = bootId ?? ""; _start = utcNow;
            LastStop = "";
            try
            {
                var stop = UserSettings.Read(Path.Combine(dir, StopFile));
                string text = Describe(UserSettings.Read(Path.Combine(dir, RunFile)), version, _boot);
                if (text != null)
                {
                    long n = 1 + (long)Number(stop, "count");
                    stop = new Dictionary<string, object> { { "count", (double)n }, { "text", text } };
                    UserSettings.Write(Path.Combine(dir, StopFile), stop);
                }
                string last = Text(stop, "text");
                if (last.Length > 0) LastStop = last + " Stops so far: " + Number(stop, "count").ToString("0", CultureInfo.InvariantCulture) + ".";
            }
            catch { }
            Write("");
        }

        /// <summary>From the I/O worker, about once a second. mode: what the service is doing.</summary>
        public void Beat(DateTime utcNow, string mode, bool screenOn)
        {
            lock (_lock)
            {
                _mode = mode ?? ""; _on = screenOn;
                double age = (utcNow - _beat).TotalSeconds;
                if (_mode == _lastMode && age >= 0 && age < (screenOn ? BeatSec : BeatIdleSec)) return;
            }
            Write("");
        }

        /// <summary>The service is about to end and knows why. The first reason counts.</summary>
        public void End(string why) { Write(string.IsNullOrEmpty(why) ? "unknown" : why); }

        void Write(string ended)
        {
            lock (_lock)
            {
                if (_ended) return;
                _ended = ended.Length > 0;
                _beat = DateTime.UtcNow; _lastMode = _mode;
                // The runtime may let tens of MB of garbage pile up before it collects by itself. A TV short of
                // memory ends background services, so do not wait for that; collecting the youngest generation takes about 1 ms.
                if (!_ended && GC.GetTotalMemory(false) > 8 * 1024 * 1024) GC.Collect(0, GCCollectionMode.Forced);
                _appMb = ProcMb("/proc/self/status", "VmRSS:");
                _freeMb = ProcMb("/proc/meminfo", "MemAvailable:");
                // compared from one minute on: loading the app is not growth
                if (_firstMb < 0 && (_beat - _start).TotalSeconds >= 60) _firstMb = _appMb;
                try
                {
                    string path = Path.Combine(_dir, RunFile), tmp = path + ".tmp";
                    File.WriteAllText(tmp, UserSettings.Serialize(new Dictionary<string, object>
                    {
                        { "version", _version }, { "boot", _boot }, { "ended", ended }, { "mode", _mode }, { "screen_on", _on },
                        { "start", _start.ToString("o", CultureInfo.InvariantCulture) }, { "alive", _beat.ToString("o", CultureInfo.InvariantCulture) },
                        { "app_mb", (double)_appMb }, { "free_mb", (double)_freeMb }, { "app_first_mb", (double)_firstMb },
                    }));
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(tmp, path);
                }
                catch { }
            }
        }

        /// <summary>The stop that the file of the run before shows, or null: no file, a restart asked for, another
        /// version (an update ends the service), or the TV itself was restarted.</summary>
        public static string Describe(Dictionary<string, object> run, string version, string bootId)
        {
            DateTime start, alive;
            if (!Time(run, "start", out start) || !Time(run, "alive", out alive)) return null;
            string ended = Text(run, "ended"), boot = Text(run, "boot");
            if (ended == Restart || Text(run, "version") != version) return null;
            if (ended.Length == 0 && (boot.Length == 0 || boot != bootId)) return null;
            string t = alive.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture) + ", " +
                       Math.Max(0, (alive - start).TotalMinutes).ToString("0", CultureInfo.InvariantCulture) + " min after its start: " +
                       (ended.Length == 0 ? "ended by the TV or crashed, no message" : ended.Length > 95 ? ended.Substring(0, 95) : ended) + ".";
            object on;
            string mode = Text(run, "mode");
            if (run.TryGetValue("screen_on", out on) && Equals(on, false)) mode = "screen off";
            if (mode.Length > 0) t += " " + mode + ".";
            return t + " Memory: app " + Mb(run, "app_mb") +
                   (Number(run, "app_first_mb") > 0 ? " (" + Mb(run, "app_first_mb") + " after 1 min)" : "") + ", TV free " + Mb(run, "free_mb") + ".";
        }

        /// <summary>Reason of a restart that was asked for: not a failure.</summary>
        public const string Restart = "restart";

        /// <summary>One line of an exception: type, message, and where.</summary>
        public static string Reason(object exception)
        {
            var e = exception as Exception;
            if (e == null) return "error";
            string at = "";
            foreach (string line in (e.StackTrace ?? "").Split('\n'))
                if (line.Contains("TizenAmbilight.")) { at = line.Trim(); int p = at.IndexOf('('); if (p > 0) at = at.Substring(0, p); at = " " + at.Replace("TizenAmbilight.", ""); break; }
            string m = (e.Message ?? "").Replace('\n', ' ');
            return "error " + e.GetType().Name + at + ": " + (m.Length > 50 ? m.Substring(0, 50) : m);
        }

        public static string BootId()
        {
            try { return File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(); } catch { return ""; }
        }

        static long ProcMb(string file, string key)
        {
            try
            {
                foreach (string line in File.ReadAllLines(file))
                    if (line.StartsWith(key, StringComparison.Ordinal))
                        return long.Parse(line.Substring(key.Length).Replace("kB", "").Trim(), CultureInfo.InvariantCulture) / 1024;
            }
            catch { }
            return -1;
        }

        static string Mb(Dictionary<string, object> d, string k)
        {
            double v = d.ContainsKey(k) ? Number(d, k) : -1;
            return v < 0 ? "unknown" : v.ToString("0", CultureInfo.InvariantCulture) + " MB";
        }
        static bool Time(Dictionary<string, object> d, string k, out DateTime t)
        {
            return DateTime.TryParse(Text(d, k), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t);
        }
        static string Text(Dictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) ? o as string ?? "" : ""; }
        static double Number(Dictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) && o is double ? (double)o : 0; }
    }
}
