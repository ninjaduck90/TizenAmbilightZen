using System;
using System.Collections.Generic;

namespace TizenAmbilight
{
    static partial class Ambilight
    {
        // ================================================================ ppi fallback glue
        //
        // The video plane is withheld for DRM content (rc=-4). The panel still has to draw the picture, so
        // the video processor's own RGB-measure block (libvideoenhance ppi_ve_*) is the only on-TV source
        // left. Selection:
        //   backend=2        force the sampler (diagnostics, and the way to test under DRM on demand)
        //   backend=0 / none the plane; AUTOMATICALLY hands over to the sampler after PpiEnterStreak
        //                    consecutive rc=-4, and back on the first rc=0.

        /// <summary>Consecutive rc=-4 before the sampler takes over. rc=-1 (the normal post-start
        /// "not ready" burst) neither counts nor resets, so a -4/-1 mix still qualifies.</summary>
        const int PpiEnterStreak = 3;

        static bool _ppiAuto;
        static int _drmStreak;
        static ZoneColors _ppiRaw;
        static DateTime _ppiInitTryUtc = DateTime.MinValue;
        static DateTime _lastPpiFrameUtc = DateTime.MinValue;
        static int[] _ppiLuma;      // scratch for PpiMedianCode (render loop only)

        // ---- calm streaming: despike + deadband ----
        // The sampler measures a few spots in turn, so a zone changes only when a new measurement
        // lands. Keep the last three DISTINCT measurements per zone and output their per-channel
        // median (one bad reading between two good ones is dropped), then hold the output unless it
        // moves by more than the deadband (measurement noise on a still picture stays invisible).
        static byte[] _dsOld, _dsMid, _dsCur, _dsOut;

        static byte Med3(byte a, byte b, byte c)
        {
            byte lo = a < b ? a : b, hi = a < b ? b : a;
            return c < lo ? lo : (c > hi ? hi : c);
        }

        static void PpiDespike(ZoneColors z, bool reset, bool median, int deadband)
        {
            if (!median && deadband <= 0) return;
            int n = z.Count * 3;
            if (reset || _dsCur == null || _dsCur.Length != n)
            {
                _dsOld = new byte[n]; _dsMid = new byte[n]; _dsCur = new byte[n]; _dsOut = new byte[n];
                for (int i = 0; i < z.Count; i++)
                {
                    int k = i * 3;
                    _dsOld[k] = _dsMid[k] = _dsCur[k] = _dsOut[k] = z.R[i];
                    _dsOld[k + 1] = _dsMid[k + 1] = _dsCur[k + 1] = _dsOut[k + 1] = z.G[i];
                    _dsOld[k + 2] = _dsMid[k + 2] = _dsCur[k + 2] = _dsOut[k + 2] = z.B[i];
                }
                return;
            }
            for (int i = 0; i < z.Count; i++)
            {
                int k = i * 3;
                byte r = z.R[i], g = z.G[i], b = z.B[i];
                if (r != _dsCur[k] || g != _dsCur[k + 1] || b != _dsCur[k + 2])
                {
                    for (int c = 0; c < 3; c++) { _dsOld[k + c] = _dsMid[k + c]; _dsMid[k + c] = _dsCur[k + c]; }
                    _dsCur[k] = r; _dsCur[k + 1] = g; _dsCur[k + 2] = b;
                    for (int c = 0; c < 3; c++)
                    {
                        byte v = median ? Med3(_dsOld[k + c], _dsMid[k + c], _dsCur[k + c]) : _dsCur[k + c];
                        if (Math.Abs(v - _dsOut[k + c]) > deadband) _dsOut[k + c] = v;
                    }
                }
                z.R[i] = _dsOut[k]; z.G[i] = _dsOut[k + 1]; z.B[i] = _dsOut[k + 2];
            }
        }

        /// <summary>Streaming colour intensity: the same hue-preserving chroma expansion the full
        /// picture applies per pixel (VideoPlaneCapture.ApplySaturation), here per sampler zone.</summary>
        static void SaturateZones(ZoneColors z, double sat)
        {
            for (int i = 0; i < z.Count; i++)
            {
                int r = z.R[i], g = z.G[i], b = z.B[i];
                VideoPlaneCapture.ApplySaturation(ref r, ref g, ref b, sat);
                z.R[i] = (byte)r; z.G[i] = (byte)g; z.B[i] = (byte)b;
            }
        }

        // ---- glide (streaming and full picture) ----
        // Per zone and in floating point. Per zone, so a local event (a streak along one edge) glides in
        // quickly while the rest of the strip stays calm. Floating point, because a byte EMA with a small
        // alpha stops short of the target and then creeps there in visible steps. The deadband holds a
        // zone's target while the new value stays within it, so noise on a still picture never shows.
        sealed class Glide
        {
            double[] _r, _g, _b; byte[] _tr, _tg, _tb;
            DateTime _last = DateTime.MinValue;

            public void Update(ZoneColors raw, ZoneColors outz, double slowA, double fastA, double cut, int deadband)
            {
                int n = raw.Count;
                DateTime now = DateTime.UtcNow;
                if (_r == null || _r.Length != n || (now - _last).TotalSeconds > 0.5)
                {
                    _r = new double[n]; _g = new double[n]; _b = new double[n];
                    _tr = new byte[n]; _tg = new byte[n]; _tb = new byte[n];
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
                    double a = d > cut ? fastA : slowA;
                    _r[i] += a * dr; _g[i] += a * dg; _b[i] += a * db;
                    outz.R[i] = ToByte(_r[i]); outz.G[i] = ToByte(_g[i]); outz.B[i] = ToByte(_b[i]);
                }
            }
        }

        static readonly Glide _ppiGlide = new Glide(), _planeGlide = new Glide();

        static void PpiSmooth(ZoneColors raw, ZoneColors outz, double slowA, double fastA, double cut)
        {
            _ppiGlide.Update(raw, outz, slowA, fastA, cut, 0);   // the sampler's deadband is in PpiDespike
        }

        static byte ToByte(double v) { return v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5); }

        static DateTime _lastPlaneProbeUtc = DateTime.MinValue;
        /// <summary>Stand-in result for a plane probe that was deliberately not made (shared, read-only).</summary>
        static readonly VideoPlaneResult PlaneAssumedLocked = new VideoPlaneResult { Rc = -4 };
        /// <summary>While the sampler carries the strip, ask the (DRM-locked) plane only this often.</summary>
        const int PlaneProbeWhilePpiMs = 500;

        /// <summary>Init the sampler on first need; after a failure retry at most every 30 s.</summary>
        static bool EnsurePpi(Config cfg)
        {
            if (PpiCapture.Ready && PpiCapture.ZoneTotal == cfg.ZoneCount && !PpiCapture.LayoutStale) return true;
            if (_ppiInitTryUtc != DateTime.MinValue && PpiCapture.InitError != null &&
                (DateTime.UtcNow - _ppiInitTryUtc).TotalSeconds < 30) return false;
            _ppiInitTryUtc = DateTime.UtcNow;
            string err = PpiCapture.Init(cfg.ZoneCount, cfg.BandFrac);
            if (err != null) { L("ppi sampler NOT ready: " + err); return false; }
            L("ppi sampler ready: api=" + PpiCapture.ApiFamily + " cond rc=" + PpiCapture.CondRc + " slots=" + PpiCapture.Slots +
              " block=" + PpiCapture.BlockW + "x" + PpiCapture.BlockH + " settle=" + PpiCapture.SleepMs +
              "ms full=" + PpiCapture.FullW + "x" + PpiCapture.FullH + " zones=" + PpiCapture.ZoneTotal);
            return true;
        }

        /// <summary>Content signature for the stale fade, quantised to 5 bits per channel so the 10-bit
        /// measurement noise of a static picture does not read as motion.</summary>
        static void NoteContentPpi(ZoneColors z, Stats st)
        {
            int sig = 17;
            for (int i = 0; i < z.Count; i++)
                sig = unchecked(sig * 31 + (z.R[i] >> 3) * 1024 + (z.G[i] >> 3) * 32 + (z.B[i] >> 3));
            if (sig == st.ContentSig) { st.ContentUnchanged++; }
            else
            {
                st.ContentSig = sig;
                st.ContentUnchanged = 0;
                st.LastContentChangeUtc = DateTime.UtcNow;
            }
        }

        /// <summary>Median zone luma mapped onto the limited-range code scale SceneGammaTarget expects
        /// (16 = black, 235 = white).</summary>
        static int PpiMedianCode(ZoneColors z)
        {
            if (_ppiLuma == null || _ppiLuma.Length != z.Count) _ppiLuma = new int[z.Count];
            var l = _ppiLuma;
            for (int i = 0; i < z.Count; i++)
                l[i] = (int)(0.2627 * z.R[i] + 0.6780 * z.G[i] + 0.0593 * z.B[i]);
            Array.Sort(l);
            int y = l[l.Length / 2];
            return 16 + (int)Math.Round(y * 219.0 / 255.0);
        }
    }
}
