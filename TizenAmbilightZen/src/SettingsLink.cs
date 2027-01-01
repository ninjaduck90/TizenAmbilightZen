using System;
using System.Collections.Generic;
using System.Threading;

namespace TizenAmbilight
{
    static partial class Ambilight
    {
        // ================================================================ on-TV settings app link
        //
        // The settings app (TizenAmbilight.Settings, same package) talks to this service only through
        // files in the shared data directory; see UserSettings for the protocol.

        static ZoneLayout _testLayout;

        /// <summary>Send one frame of the 4-edge colour test. Needs no capture, so it works while the
        /// settings app itself fills the screen. Flat curve (gain 1, gamma 1, no black crush): the
        /// pattern is for finding edges and direction, not for picture fidelity.</summary>
        static void SendTestPattern(Config cfg, Stats st)
        {
            if (_testLayout == null || _testLayout.Total != cfg.ZoneCount || _testLayout.IsStale)
            {
                // the plane's aspect, so the proportional split matches the one the picture uses
                _testLayout = new ZoneLayout(VideoPlaneCapture.PlaneW, VideoPlaneCapture.PlaneH, cfg.ZoneCount, cfg.BandFrac);
                L("test pattern layout: " + _testLayout.Describe());
            }
            byte[] payload = WledOutput.BuildDrgbMapped(_testLayout.TestPattern(), (byte)cfg.WledTimeout,
                                                        1.0, 1.0, 0.0, cfg.MapOffset, cfg.MapReverse, cfg.LedCount);
            string err = WledOutput.Send(cfg.WledIp, cfg.WledPort, payload);
            if (err == null) { st.SendOk++; st.LastSendErr = null; }
            else { st.SendFail++; st.LastSendErr = err; }
        }

        // ---------------------------------------------------------------- smoothing test
        //
        // A synthetic picture run through exactly the glide the real frames use, with the user's current
        // values, so the settings can be judged on the strip without hunting for a test scene.
        //  1 / 2  running light (picture / streaming timing)   3 / 4  colour jumps + noise   5  raw, unsmoothed

        static readonly Glide _testGlide = new Glide();
        static ZoneColors _testOut;
        static readonly Random _testRnd = new Random();
        static readonly DateTime _testT0 = DateTime.UtcNow;

        /// <summary>Send one frame of the smoothing test; returns how long to wait before the next one.</summary>
        static int SendSmoothTest(Config cfg, Stats st, int mode)
        {
            int n = Math.Max(4, cfg.ZoneCount);
            bool streaming = mode == 2 || mode == 4;
            double t = (DateTime.UtcNow - _testT0).TotalSeconds;
            // streaming: the picture runs continuously, and SimulateSampler below measures it the way the
            // hardware sampler does (a few points, two at a time, one batch per settle time)
            var raw = new ZoneColors(n);

            if (mode == 6)
            {
                // white balance check: white, yellow, orange, 3 s each, straight to the strip
                byte[][] wc = { new byte[] { 255, 255, 255 }, new byte[] { 255, 255, 0 }, new byte[] { 255, 120, 0 } };
                byte[] c = wc[(int)(t / 3.0) % wc.Length];
                for (int i = 0; i < n; i++) { raw.R[i] = c[0]; raw.G[i] = c[1]; raw.B[i] = c[2]; }
            }
            else if (mode == 7)
            {
                // all main colours, 2 s each, straight to the strip (white balance / yellow fix check)
                byte[][] mc = { new byte[] { 255, 0, 0 }, new byte[] { 255, 120, 0 }, new byte[] { 255, 255, 0 },
                                new byte[] { 0, 255, 0 }, new byte[] { 0, 255, 255 }, new byte[] { 0, 0, 255 },
                                new byte[] { 255, 0, 255 }, new byte[] { 255, 255, 255 } };
                byte[] c = mc[(int)(t / 2.0) % mc.Length];
                for (int i = 0; i < n; i++) { raw.R[i] = c[0]; raw.G[i] = c[1]; raw.B[i] = c[2]; }
            }
            else if (mode == 3 || mode == 4)
            {
                // a still picture that changes colour every 3 s, with per-zone flicker like a real picture
                byte[][] cols = { new byte[] { 220, 40, 20 }, new byte[] { 20, 60, 230 }, new byte[] { 30, 200, 60 }, new byte[] { 230, 170, 90 } };
                byte[] c = cols[(int)(t / 3.0) % cols.Length];
                for (int i = 0; i < n; i++)
                {
                    raw.R[i] = Noisy(c[0]); raw.G[i] = Noisy(c[1]); raw.B[i] = Noisy(c[2]);
                }
            }
            else
            {
                // a bright spot, 3 zones wide, jumping round the screen once every 6 s; hue drifts with it
                int head = (int)(t / 6.0 * n) % n;
                double hue = (t / 18.0) % 1.0;
                byte hr, hg, hb2;
                Hue(hue, out hr, out hg, out hb2);
                for (int i = 0; i < n; i++)
                {
                    int d = (head - i + n) % n;
                    if (d < 3) { raw.R[i] = hr; raw.G[i] = hg; raw.B[i] = hb2; }
                    else { raw.R[i] = 6; raw.G[i] = 6; raw.B[i] = 8; }
                }
            }

            if (streaming) raw = SimulateSampler(raw, cfg);

            if (_testOut == null || _testOut.Count != n) { _testOut = new ZoneColors(n); _testOut.CopyFrom(raw); }

            int waitMs;
            if (mode == 5 || mode == 6 || mode == 7)
            {
                _testOut.CopyFrom(raw);
                waitMs = 40;
            }
            else if (streaming)
            {
                // same as the real rolling ppi path: rendered every ~40 ms with the streaming values
                _testGlide.Update(raw, _testOut, cfg.PpiAlpha, Math.Max(cfg.PpiAlpha, cfg.PpiCutAlpha),
                                  cfg.PpiAlphaCut, cfg.PpiDeadband);
                waitMs = 40;
            }
            else
            {
                _testGlide.Update(raw, _testOut, cfg.Alpha, Math.Max(cfg.Alpha, cfg.AlphaFast), cfg.VideoCut, cfg.VideoCalm);
                waitMs = 40;    // about the 25 fps of the full-picture capture
            }

            byte[] payload = WledOutput.BuildDrgbMapped(_testOut, (byte)cfg.WledTimeout, cfg.Gain, cfg.Gamma, cfg.Black,
                                                        cfg.MapOffset, cfg.MapReverse, cfg.LedCount);
            string err = WledOutput.Send(cfg.WledIp, cfg.WledPort, payload);
            if (err == null) { st.SendOk++; st.LastSendErr = null; }
            else { st.SendFail++; st.LastSendErr = err; }
            return waitMs;
        }

        // ---- sampler simulation for the streaming test patterns ----
        // The real streaming path (PpiCapture.Step / Snapshot) measures pz points spread evenly round the
        // ring, Slots (2) at a time, one batch per settle time (20 ms reported, about 100 readings a
        // second), round-robin, and interpolates linearly round the ring between the measured points.
        // An earlier test held the whole picture for 0.5 s instead, which looked far choppier than a
        // real stream: with 12 points each point is re-measured about every 120 ms.
        static int[] _simVal;
        static int _simPz = -1, _simN = -1, _simCur;
        static double _simAccMs;
        static DateTime _simLast;
        static ZoneColors _simOut;

        static int SimZone(int m, int pz, int n)
        {
            int z = (int)Math.Round(m * (double)n / pz);
            return z >= n ? n - 1 : z;
        }

        static ZoneColors SimulateSampler(ZoneColors pic, Config cfg)
        {
            int n = pic.Count;
            int pz = Math.Max(4, Math.Min(n, cfg.PpiZones));
            DateTime now = DateTime.UtcNow;
            if (_simVal == null || _simPz != pz || _simN != n)
            {
                _simPz = pz; _simN = n; _simCur = 0; _simAccMs = 0; _simLast = now;
                _simVal = new int[pz * 3];
                _simOut = new ZoneColors(n);
                for (int m = 0; m < pz; m++)
                {
                    int z = SimZone(m, pz, n);
                    _simVal[m * 3] = pic.R[z]; _simVal[m * 3 + 1] = pic.G[z]; _simVal[m * 3 + 2] = pic.B[z];
                }
            }
            double settle = PpiCapture.EffectiveSleepMs > 0 ? PpiCapture.EffectiveSleepMs : 20.0;
            int slots = PpiCapture.Slots > 0 ? Math.Min(PpiCapture.Slots, pz) : 2;
            double el = (now - _simLast).TotalMilliseconds;
            _simLast = now;
            if (el < 0 || el > 500) el = 500;
            _simAccMs += el;
            int batches = (int)(_simAccMs / settle);
            _simAccMs -= batches * settle;
            for (int b = 0; b < batches; b++)
                for (int j = 0; j < slots; j++)
                {
                    int m = _simCur;
                    int z = SimZone(m, pz, n);
                    _simVal[m * 3] = pic.R[z]; _simVal[m * 3 + 1] = pic.G[z]; _simVal[m * 3 + 2] = pic.B[z];
                    _simCur = (m + 1) % pz;
                }
            // linear interpolation round the ring between neighbouring measured points (as Snapshot does)
            for (int m = 0; m < pz; m++)
            {
                int m2 = (m + 1) % pz;
                int a = SimZone(m, pz, n), b = SimZone(m2, pz, n);
                if (m2 == 0) b += n;
                int span = Math.Max(1, b - a);
                for (int z = a; z < b; z++)
                {
                    double f = (double)(z - a) / span;
                    int zi = z % n;
                    _simOut.R[zi] = (byte)(_simVal[m * 3] + (_simVal[m2 * 3] - _simVal[m * 3]) * f + 0.5);
                    _simOut.G[zi] = (byte)(_simVal[m * 3 + 1] + (_simVal[m2 * 3 + 1] - _simVal[m * 3 + 1]) * f + 0.5);
                    _simOut.B[zi] = (byte)(_simVal[m * 3 + 2] + (_simVal[m2 * 3 + 2] - _simVal[m * 3 + 2]) * f + 0.5);
                }
            }
            return _simOut;
        }

        static byte Noisy(byte v)
        {
            int x = v + _testRnd.Next(-14, 15);
            return (byte)(x < 0 ? 0 : x > 255 ? 255 : x);
        }

        static void Hue(double h, out byte r, out byte g, out byte b)
        {
            double x = h * 6.0; int i = (int)x % 6; double f = x - Math.Floor(x);
            double q = 1 - f;
            double rr = 0, gg = 0, bb = 0;
            switch (i)
            {
                case 0: rr = 1; gg = f; break;
                case 1: rr = q; gg = 1; break;
                case 2: gg = 1; bb = f; break;
                case 3: gg = q; bb = 1; break;
                case 4: rr = f; bb = 1; break;
                default: rr = 1; bb = q; break;
            }
            r = (byte)(rr * 255); g = (byte)(gg * 255); b = (byte)(bb * 255);
        }

        const int StatusWriteMs = 2000;
        static DateTime _lastStatusUtc = DateTime.MinValue;
        static long _statusSendOk;
        static bool _statusErrLogged;
        static bool _statusDue;                 // write status.json at the next loop, e.g. after a new WLED address

        /// <summary>Write status.json for the settings app, every 2 s and ONLY while the app is open
        /// (its heartbeat is fresh), so flash is not rewritten for the life of the TV.</summary>
        static void MaybeWriteStatus(Config cfg, Stats st)
        {
            if (!_uiAppOpen) { _lastStatusUtc = DateTime.MinValue; return; }
            DateTime now = DateTime.UtcNow;
            double dt = (now - _lastStatusUtc).TotalSeconds;
            if (_lastStatusUtc != DateTime.MinValue && dt * 1000.0 < StatusWriteMs && !_statusDue) return;
            _statusDue = false;
            double fps = (_lastStatusUtc == DateTime.MinValue || dt <= 0) ? 0 : (st.SendOk - _statusSendOk) / dt;
            _lastStatusUtc = now;
            _statusSendOk = st.SendOk;
            var d = new Dictionary<string, object>
            {
                { "version", Version },
                { "ts_utc", now.ToString("o") },
                { "status", st.LastStatus ?? "" },
                { "power", st.PowerState ?? "" },
                { "backend", st.BackendActive ?? "" },
                { "output_enabled", cfg.OutputEnabled },
                { "wled_configured", cfg.HasWled },
                { "wled_ip", cfg.WledIp ?? "" },
                { "send_fps", Math.Round(fps, 1) },
                { "send_error", st.LastSendErr ?? "" },
                { "zones", (long)cfg.ZoneCount },
                { "leds", (long)cfg.LedCount },
                { "paused", Paused },
                { "settle_auto", SettleUiText() },
                { "web_url", _webUrl },
                { "web_error", _webError },
                { "mqtt_state", MqttStateText },
                { "last_stop", LastStopText },
                { "wled_missing", WledMissing },
                { "wled_found", _watch == null ? "" : _watch.List },
            };
            try { UserSettings.Write(StatusPath, d); _statusErrLogged = false; }
            catch (Exception e)
            {
                if (!_statusErrLogged) L("status.json write failed: " + e.GetType().Name + ": " + e.Message);
                _statusErrLogged = true;
            }
        }
    }
}
