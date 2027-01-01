using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace TizenAmbilight
{
    /// <summary>
    /// Keeps the strip's address right. Remembers the id of the WLED at the stored address, and when it is gone (new
    /// router, phone hotspot, new DHCP lease) looks for exactly that one and stores its new address. Also runs the
    /// search the Settings app asks for. Everything on one low-priority thread; the light never waits for it.
    /// <para>While all is well it costs one TCP connection a minute and one small request every ten minutes. A WLED that
    /// never gave an id (another program's receiver, port 80 blocked) is never searched for.</para>
    /// </summary>
    public sealed class WledWatch
    {
        public sealed class Options
        {
            public Func<string> Ip;                     // the stored address, "" = none
            public Func<bool> Active;                   // the TV is on and the light is wanted
            public Func<string, bool> Store;            // save a new address
            public string File;                         // remembers the id
            public Action<string> Log;
        }

        const int TickMs = 500;
        const int OkSec = 60, FullSec = 600, RetrySec = 5, MissingSec = 10, FirstSec = 3;

        readonly Options _o;
        string _ip = "", _id = "", _own = "";
        int _fails, _searches;
        bool _wasActive;
        DateTime _next, _fullDue, _searchDue, _ownDue;
        volatile string _asked;
        string _done;
        volatile string _list = "";
        volatile bool _missing;

        WledWatch(Options o) { _o = o; }

        public static WledWatch Start(Options o)
        {
            var w = new WledWatch(o);
            new Thread(w.Loop, 1024 * 1024) { IsBackground = true, Name = "wled-watch" }.Start();
            return w;
        }

        /// <summary>The remembered WLED is at no known address right now.</summary>
        public bool Missing { get { return _missing; } }

        /// <summary>The Settings app's list: the request, "searching" or "done", then a line for each WLED with name, address and
        /// "1" if it answered there, split by tabs.</summary>
        public string List { get { return _list; } }

        /// <summary>One search for each new request; repeating the same one does nothing.</summary>
        public void Ask(string request) { _asked = request; }

        [DllImport("libc", EntryPoint = "setpriority")]
        static extern int SetPriority(int which, int who, int prio);

        void Loop()
        {
            try { SetPriority(0, 0, 10); } catch { }    // see WebPanel
            while (true)
            {
                try
                {
                    string req = _asked;
                    if (req != null && req != _done) { _done = req; Search(req); }
                    Step(DateTime.UtcNow);
                }
                catch (Exception e)
                {
                    _o.Log("wled watch: " + e.GetType().Name + ": " + e.Message);
                    Thread.Sleep(10000);
                }
                Thread.Sleep(TickMs);
            }
        }

        void Search(string req)
        {
            _list = req + "\nsearching";
            try
            {
                List<WledSearch.Device> all = WledSearch.All(_o.Ip(), l => _list = req + "\nsearching" + Lines(l));
                _list = req + "\ndone" + Lines(all);
                _o.Log("WLED search: " + all.Count + " found");
            }
            catch { _list = req + "\ndone"; throw; }
        }

        static string Lines(List<WledSearch.Device> l)
        {
            var sb = new StringBuilder();
            foreach (var d in l) sb.Append("\n" + d.Name + "\t" + d.Ip + "\t" + (d.Answers ? "1" : "0"));
            return sb.ToString();
        }

        // ================================================================ the remembered WLED

        void Step(DateTime now)
        {
            string ip = _o.Ip() ?? "";
            bool active = _o.Active() && ip.Length > 0;
            if (ip != _ip)
            {
                _ip = ip;
                _id = ReadId(ip);
                Restart(now, 0);
            }
            if (active && !_wasActive) Restart(now, FirstSec);      // the TV's network needs a moment after standby
            _wasActive = active;
            if (!active) { _missing = false; return; }
            // the clock can jump while the TV starts
            if (_next > now.AddSeconds(2 * FullSec) || _fullDue > now.AddSeconds(2 * FullSec) || _searchDue > now.AddSeconds(2 * FullSec)) Restart(now, 0);

            if (now >= _ownDue || _ownDue > now.AddSeconds(60))
            {
                _ownDue = now.AddSeconds(5);
                IPAddress r = WledSearch.Route(ip);
                string own = r == null ? "" : r.ToString();
                if (own.Length > 0 && own != _own)
                {
                    if (_own.Length > 0) Restart(now, 1);           // the TV itself is in another network now
                    _own = own;
                }
            }
            if (now < _next) return;
            Check(ip, now);
        }

        void Restart(DateTime now, int sec)
        {
            _fails = 0; _searches = 0; _missing = false;
            _next = now.AddSeconds(sec);
            _fullDue = now; _searchDue = now;
        }

        void Check(string ip, DateTime now)
        {
            WledSearch.Device here = null;
            bool ok;
            if (_id.Length == 0)
            {
                here = WledSearch.Ask(ip);
                if (here != null && here.Mac.Length > 0) Remember(ip, here.Mac);
                _next = DateTime.UtcNow.AddSeconds(_id.Length > 0 ? OkSec : ++_fails < 4 ? MissingSec : FullSec);
                return;
            }
            if (now >= _fullDue || _fails > 0)
            {
                here = WledSearch.Ask(ip);
                ok = here != null && WledSearch.Same(here.Mac, _id);
                if (ok) _fullDue = DateTime.UtcNow.AddSeconds(FullSec);
            }
            else ok = WledSearch.Reachable(ip);
            if (ok)
            {
                if (_missing) _o.Log("WLED answers again at " + ip);
                _fails = 0; _searches = 0; _missing = false;
                _searchDue = DateTime.UtcNow;
                _next = DateTime.UtcNow.AddSeconds(OkSec);
                return;
            }
            _next = DateTime.UtcNow.AddSeconds(++_fails < 3 ? RetrySec : MissingSec);
            if (_fails < 2 || now < _searchDue) return;

            // The network search less often: a WLED without power can stay away for hours.
            _searches++;
            WledSearch.Device d = WledSearch.ById(_id, ip, _searches == 1 || _searches == 3 || _searches % 6 == 0);
            _searchDue = DateTime.UtcNow.AddSeconds(Math.Min(300, 15 << Math.Min(_searches, 5)));
            if (_o.Ip() != ip) return;                              // set by hand meanwhile
            if (d != null && d.Ip != ip)
            {
                _o.Log("WLED " + _id + " moved from " + ip + " to " + d.Ip);
                if (!_o.Store(d.Ip)) { _o.Log("the new WLED address could not be saved"); return; }
                Remember(d.Ip, _id);
                _ip = d.Ip;
                for (int i = 0; i < 20 && _o.Ip() == ip; i++) Thread.Sleep(TickMs);     // until the service uses it
                Restart(DateTime.UtcNow, OkSec);
                return;
            }
            if (d == null && here != null && here.Mac.Length > 0)
            {
                // another WLED at the same address and the old one nowhere: the controller was replaced
                _o.Log("another WLED at " + ip + ", it is the remembered one from now on");
                Remember(ip, here.Mac);
                Restart(DateTime.UtcNow, 0);
                return;
            }
            if (d == null)
            {
                if (!_missing) _o.Log("WLED " + _id + " not found, last seen at " + ip);
                _missing = true;
            }
        }

        // The id is kept with the address it belongs to: after a change by hand it does not fit any more and is
        // learned again. A file of our own, so nothing is written to settings.json for it.
        string ReadId(string ip)
        {
            var d = UserSettings.Read(_o.File);
            object a, i;
            return ip.Length > 0 && d.TryGetValue("ip", out a) && a as string == ip && d.TryGetValue("id", out i) ? i as string ?? "" : "";
        }

        void Remember(string ip, string id)
        {
            _id = id;
            try { UserSettings.Write(_o.File, new Dictionary<string, object> { { "ip", ip }, { "id", id } }); }
            catch (Exception e) { _o.Log("WLED id not saved: " + e.Message); }
        }
    }
}
