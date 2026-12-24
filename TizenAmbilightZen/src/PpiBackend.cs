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
        // Some TVs (seen on a 2025 S90H) answer protected playback with rc=-1 ("not ready") instead of rc=-4.
        // config ppiNotReadyFallback: treat a long rc=-1 run as protected video, but ONLY when it started right
        // after real video frames (video -> -1 with no gap). A menu or a TV start with no video never had
        // frames just before, so it never switches.
        static DateTime _lastPlaneFrameUtc = DateTime.MinValue;
        static DateTime _notReadySinceUtc = DateTime.MinValue;
        static bool _notReadyAfterVideo;
        static DateTime _menuSinceUtc = DateTime.MinValue;
        static bool _menuFast; static string _fgAtEngage;   // rc=-1 while the sampler runs (Light in App Menus off)
        const double NotReadyEnterSec = 3.0, NotReadyGapSec = 2.0;
        public static long NotReadyEngages;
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

        static readonly ColourAreas _colourAreas = new ColourAreas();
        static readonly Glide _ppiGlide = new Glide(), _planeGlide = new Glide();

        static void PpiSmooth(ZoneColors raw, ZoneColors outz, double slowA, double fastA, double cut, double topA, int confirmN = 2)
        {
            _ppiGlide.Update(raw, outz, slowA, fastA, cut, 0, topA, confirmN);   // the sampler's deadband is in PpiDespike
        }

        static byte ToByte(double v) { return v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5); }

        static DateTime _lastPlaneProbeUtc = DateTime.MinValue;
        static DateTime _lastPpiUseUtc = DateTime.MinValue;
        static bool _planeKeptBars;
        // last 24 changes of the video plane's answer with time (for "Light in Menus": which rc in which state)
        static readonly Queue<string> _rcHist = new Queue<string>();
        static int _rcLast = int.MinValue;
        static DateTime _rcSince = DateTime.UtcNow;
        static void NotePlaneRc(int rc)
        {
            if (rc == _rcLast) return;
            DateTime now = DateTime.UtcNow;
            lock (_rcHist)
            {
                if (_rcLast != int.MinValue)
                    _rcHist.Enqueue(_rcSince.ToString("HH:mm:ss") + " rc=" + _rcLast + " for " + Math.Round((now - _rcSince).TotalSeconds, 1) + " s");
                while (_rcHist.Count > 24) _rcHist.Dequeue();
            }
            if (_rcLast != int.MinValue && _rcLast != 0) _rcBeforeZero = _rcLast;
            _rcLast = rc; _rcSince = now;
        }
        static int _rcBeforeZero;

        /// <summary>Light in App Menus off: picture frames that come straight after an app menu (rc=-1) are
        /// held dark until they last 4 s. Netflix menus flick to rc=0 for 1-3 s (previews), which would
        /// flash the light. A pause comes from the film (rc=-4) and lights at once.</summary>
        static bool MenuFlashHold(Config cfg)
        {
            return !cfg.PpiNotReadyFallback && _rcLast == 0 && _rcBeforeZero == -1 && (DateTime.UtcNow - _rcSince).TotalSeconds < 4.0;
        }
        static string PlaneRcHistory()
        {
            lock (_rcHist)
                return string.Join("; ", _rcHist) + (_rcLast != int.MinValue ? "; now rc=" + _rcLast + " since " + _rcSince.ToString("HH:mm:ss") : "");
        }
        static string _lastPlaneInfo = "none";   // size and time of the last real video-plane frame
        /// <summary>How the sampler took over: "drm" (rc=-4: HDCP source such as the PS5, or DRM apps on most
        /// TVs) or "notready" (rc=-1 after video: Netflix on the S90H). Auto Measure Wait keeps a value per mode.</summary>
        static volatile string PpiEngageMode = "drm";

        /// <summary>Letterbox rows for the video plane taken from the sampler's last format, only if the
        /// sampler ran within 10 min and the plane shows black (bar) rows inside both claimed bars.</summary>
        static bool SamplerBarsOnPlane(VideoPlaneResult vr, Config cfg, out int top, out int bottom)
        {
            top = 0; bottom = -1;
            if ((DateTime.UtcNow - _lastPpiUseUtc).TotalMinutes > 10 || vr == null || vr.Y == null) return false;
            double t = PpiCapture.ActT, b = PpiCapture.ActB;
            if (t < 0.03 || b > 0.97) return false;
            int h = vr.H, w = vr.W;
            int rt = (int)(t * h), rb = (int)(b * h);
            // check rows at 30 % and 60 % into each claimed bar (the bar edge itself has a margin)
            foreach (double f in new[] { 0.3, 0.6 })
            {
                if (!VideoPlaneCapture.RowIsBar(vr.Y, (int)(rt * f), w, 8, cfg.BarThresh)) return false;
                if (!VideoPlaneCapture.RowIsBar(vr.Y, h - 1 - (int)((h - rb) * f), w, 8, cfg.BarThresh)) return false;
            }
            top = rt; bottom = rb;
            return true;
        }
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
