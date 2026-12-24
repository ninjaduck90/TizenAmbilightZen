using System;

namespace TizenAmbilight
{
    // ---- glide (streaming and full picture) ----
    // Per zone and in floating point. Per zone, so a local event (a streak along one edge) glides in
    // quickly while the rest of the strip stays calm. Floating point, because a byte EMA with a small
    // alpha stops short of the target and then creeps there in visible steps. The deadband holds a
    // zone's target while the new value stays within it, so noise on a still picture never shows.
    sealed class Glide
    {
        double[] _r, _g, _b; byte[] _tr, _tg, _tb;
        bool[] _hold;     // zone is gliding to a big change: stays fast until it is close (see topA)
        int[] _sig, _conf; // direction of the last big reading and how many new readings in a row agreed
        DateTime _last = DateTime.MinValue;

        /// <summary>For tests: treat every call as 40 ms after the previous one.</summary>
        public bool FixedClock;

        /// <param name="topA">0 = classic two-speed glide. Above 0 (streaming): a zone whose change exceeds
        /// <paramref name="cut"/> glides with fastA; once a SECOND reading in a row confirms the change in the same
        /// direction it speeds up to topA (for changes of twice the cut) and keeps the fast speed until close,
        /// instead of dropping back to the slow speed for the last part (that tail was most of the lag).
        /// The confirmation keeps one stray reading or a flickering picture (bright/dark/bright) from being
        /// followed at full speed, which looked like flicker. Small changes stay on slowA.</param>
        public void Update(ZoneColors raw, ZoneColors outz, double slowA, double fastA, double cut, int deadband, double topA = 0, int confirmN = 2)
        {
            int n = raw.Count;
            DateTime now = FixedClock ? _last.AddMilliseconds(40) : DateTime.UtcNow;
            if (_r == null || _r.Length != n || (!FixedClock && (now - _last).TotalSeconds > 0.5))
            {
                _r = new double[n]; _g = new double[n]; _b = new double[n];
                _tr = new byte[n]; _tg = new byte[n]; _tb = new byte[n]; _hold = new bool[n];
                _sig = new int[n]; _conf = new int[n];
                for (int i = 0; i < n; i++)
                {
                    _r[i] = outz.R[i]; _g[i] = outz.G[i]; _b[i] = outz.B[i];
                    _tr[i] = raw.R[i]; _tg[i] = raw.G[i]; _tb[i] = raw.B[i];
                }
            }
            _last = now;
            for (int i = 0; i < n; i++)
            {
                if (deadband <= 0 || Math.Abs(raw.R[i] - _tr[i]) > deadband || Math.Abs(raw.G[i] - _tg[i]) > deadband ||
                    Math.Abs(raw.B[i] - _tb[i]) > deadband)
                { _tr[i] = raw.R[i]; _tg[i] = raw.G[i]; _tb[i] = raw.B[i]; }
                double dr = _tr[i] - _r[i], dg = _tg[i] - _g[i], db = _tb[i] - _b[i];
                double d = Math.Max(Math.Abs(dr), Math.Max(Math.Abs(dg), Math.Abs(db)));
                double a;
                if (topA <= 0) a = d > cut ? fastA : slowA;
                else
                {
                    double dom = Math.Abs(dr) >= Math.Abs(dg) && Math.Abs(dr) >= Math.Abs(db) ? dr : Math.Abs(dg) >= Math.Abs(db) ? dg : db;
                    int sg = dom >= 0 ? 1 : -1;
                    // the sampler re-measures every zone each round, so one update = one new reading
                    if (d > cut) { if (sg == _sig[i]) _conf[i]++; else { _sig[i] = sg; _conf[i] = 1; } }
                    else if (!_hold[i]) { _sig[i] = 0; _conf[i] = 0; }
                    if (_hold[i] && (sg != _sig[i] || d < Math.Max(8.0, cut * 0.25))) { _hold[i] = false; _sig[i] = 0; _conf[i] = 0; }
                    else if (!_hold[i] && d > cut && _conf[i] >= confirmN) _hold[i] = true;
                    double k = Math.Min(1.0, Math.Max(0.0, (d - cut) / Math.Max(1.0, cut)));
                    a = _hold[i] ? fastA + (Math.Max(fastA, topA) - fastA) * k : d > cut ? fastA : slowA;
                }
                _r[i] += a * dr; _g[i] += a * dg; _b[i] += a * db;
                outz.R[i] = ToByte(_r[i]); outz.G[i] = ToByte(_g[i]); outz.B[i] = ToByte(_b[i]);
            }
        }

        static byte ToByte(double v) { return v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5); }
    }
}
