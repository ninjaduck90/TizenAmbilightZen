using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace TizenAmbilight
{
    /// <summary>
    /// HARDWARE PIXEL SAMPLER, used when the video plane is withheld (DRM, rc=-4).
    ///
    /// libvideoenhance.so exports a small RGB-measure API ("cs_ve_*", "ve_*" or "ppi_ve_*").
    /// The S95B/Tizen 6.5 exports cs_ve_*; the S84F/Tizen 9 exports ppi_ve_*.
    /// It is the interface Samsung's own
    /// Tizen.TV.System.ContentAnalysis wraps for the Philips Hue Sync app, and it is documented nowhere
    /// else. It measures the mean colour of a small block INSIDE the TV's video processor; it never hands
    /// out a frame, so this backend reads a few spot colours, not pixels:
    ///
    ///     int ppi_ve_get_rgb_measure_condition(Condition* out)
    ///     int ppi_ve_set_rgb_measure_position(int slot, int x, int y)
    ///     int ppi_ve_get_rgb_measure_pixel(int slot, Color* out)    // mean R,G,B of a block, 10-bit
    ///
    /// Struct layouts follow the HyperTizen project's working Capturer.cs:
    ///   Condition = 6 x int32 { ScreenCapturePoints (the slot count), PixelDensityX, PixelDensityY (block
    ///               w/h), SleepMS (set->get settle time), Width, Height }
    ///   Color     = int32 R, G, B (0..1023), + a 4th int32 (lowInputLagOnOff in VEPPIRgbMeasure_t)
    /// HyperTizen pads both to 64 bytes because some firmwares write past the documented size through the
    /// out pointer. Here both are 256-byte zeroed native buffers, which gives the same protection and lets
    /// the 4th int be read for telemetry.
    ///
    /// SLOT SAFETY: the library reports how many slots exist (BlockCount, 2 on the reference TV). Every
    /// native call goes through SetPos/GetPix, which refuse any slot index at or above that reported
    /// count. Nothing here ever addresses a slot the TV did not announce.
    ///
    /// ARCHITECTURE (rolling / partial, as Samsung's own HwCaptureControl does): one sampler thread owns
    /// every native call. It cycles continuously over `pz` measured positions spread evenly round the
    /// perimeter, `Slots` at a time: arm the slots, wait the settle time, read them back. The render
    /// loop never waits for it: it takes a snapshot of the latest values, interpolates the pz measured
    /// zones onto all zones round the ring, and runs the normal EMA / tone map / WLED path at targetFps.
    /// That render rate is interpolation, NOT measurement: each measured zone is refreshed far more
    /// slowly (see docs/how-it-works.md, "DRM fallback"). One-shot tasks (bar probe, thumbnail grid,
    /// freshness test) run on the same thread between batches.
    ///
    /// THREADING: the sampler thread runs Step() while holding _gate. Park() clears _wantRun and then
    /// takes _gate, so once it returns true no native call is in flight and none can start. Data shared
    /// with the render loop (measured values, active picture rectangle, geometry, diagnostics) is guarded
    /// by _lock; plain counters use Interlocked because a 64-bit read is not atomic on 32-bit ARM.
    ///
    /// dlopen is RTLD_LAZY, like every other private library in this app.
    /// </summary>
    public static class PpiCapture
    {
        public const string BackendName = "ppi";
        const string LibPath = "/usr/lib/libvideoenhance.so";
        public static string ApiFamily = "";
        public static string SymbolReport = "not probed";
        public static string PlatformVersion = "";

        const int RTLD_LAZY = 0x00001;
        const int BufBytes = 256;
        const int MinSettleMs = 1, MaxSettleMs = 100;   // clamp on the settle time the library reports

        [DllImport("libdl.so.2", EntryPoint = "dlopen", CharSet = CharSet.Ansi)]
        static extern IntPtr dlopen(string filename, int flags);
        [DllImport("libdl.so.2", EntryPoint = "dlsym", CharSet = CharSet.Ansi)]
        static extern IntPtr dlsym(IntPtr handle, string symbol);
        [DllImport("libdl.so.2", EntryPoint = "dlerror")]
        static extern IntPtr dlerror();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CondFn(IntPtr cond);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PosFn(int slot, int x, int y);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PixFn(int slot, IntPtr color);

        static IntPtr _lib = IntPtr.Zero;
        static CondFn _cond;
        static PosFn _pos;
        static PixFn _pix;
        static IntPtr _condBuf = IntPtr.Zero;
        static IntPtr _colBuf = IntPtr.Zero;
        static readonly byte[] _zero = new byte[BufBytes];

        // ---- condition as reported by the library (written once in Init, before the sampler starts) ----
        public static int Slots, BlockW, BlockH, SleepMs, SleepMsReported, FullW, FullH;   // SleepMs = reported, clamped
        public static int CondRc = int.MinValue, CondExtra6, CondExtra7;
        public static volatile string InitError;          // null when ready
        static volatile bool _geomReady;
        public static bool Ready { get { return _cond != null && _geomReady; } }

        // ---- zone geometry in the panel's measure space (replaced as a set, under _lock) ----
        static int _zones;
        static int[] _px, _py;                   // block top-left per zone (full-ring layout)
        static double[] _fx, _fy;                // zone centre as a fraction of the frame
        static ZoneLayout _geomLayout;

        // ---- settle time between arming a slot and reading it. Default -1 = the TV-reported SleepMS (clamped),
        // which is what Samsung's own client waits. 0..200 ms overrides it (config ppiSettleMs, token psleep).
        // On the reference TV (reports 20 ms) reads were measured fresh down to ~15-17 ms (one 60 Hz frame) and
        // stale below that, so a lower value buys rate only where YOU have checked freshness (token pfresh). ----
        public static volatile int SleepOverrideMs = -1;
        /// <summary>Auto Measure Wait: a settle time this TV has proven clean (set by Program from the
        /// freshness sweeps). Only ever used when it is SHORTER than what the TV reports.</summary>
        public static volatile int AutoSettleMs = -1;
        public static int EffectiveSleepMs
        {
            get
            {
                int o = SleepOverrideMs;
                if (o >= 0 && !GameMode) return o;        // the streaming Measure Wait; Game Mode has its own
                int a = AutoSettleMs;
                // game mode: the wait proven on this model (S90H + PS5: 34 ms, docs/findings-s90h.md) or raised by
                // the motion check, never above GameMaxMs; else the safe 40 ms. Set by hand: that value.
                if (GameMode && GameManualMs > 0) return GameManualMs;       // Game Mode Measure Wait set by hand
                if (GameMode) return a >= 8 && a <= GameMaxMs ? a : GameStartMs;
                return a > 0 && a < SleepMs ? a : SleepMs;
            }
        }

        // ---- GAME MODE (low input lag). The TV flags every read with lowInputLagOnOff. On the S90H with the
        // PS5 in game mode half the reads at the reported 20 ms were early, so the reported value is not safe
        // there: 20 ms -> 51 of 88 checks early, 40 ms -> 0 of 12. Game Mode uses 40 ms, or a shorter wait proven
        // on that model (ModelGameWaitMs), raised by the motion check but never above GameMaxMs. ----
        public const int GameStartMs = 40, GameMaxMs = 40;
        /// <summary>Game Mode waits measured with a known test video (no early reads), by model.
        /// Only models measured that way are listed; every other TV starts at the safe 40 ms. Samsung model
        /// names: GQ/QE/QN + size + "S90H" + suffix (e.g. GQ77S90HATXZG). S90H + PS5, 60 Hz test video: 32 ms had
        /// early reads, 34 ms none in about 1,900 readings; a 120 Hz game: 34 ms as clean as 40 ms (docs/findings-s90h.md).</summary>
        public static int ModelGameWaitMs(string model)
        {
            if (string.IsNullOrEmpty(model)) return 0;
            var m = System.Text.RegularExpressions.Regex.Match(model.ToUpperInvariant(), @"^(GQ|QE|QN|QA|UN)\d{2}S90H");
            return m.Success ? 34 : 0;
        }
        /// <summary>"Game Mode Measure Wait" set by hand in the settings app (0 = Auto).</summary>
        public static volatile int GameManualMs;
        /// <summary>Measure points in game mode (fewer points = each refreshed more often at the longer wait).</summary>
        public static volatile int GamePz = 10;
        static int _lagScore;                       // +1 per read with the flag, -1 without, 0..64
        public static volatile bool GameMode;

        /// <summary>The wait that is safe in the current mode: TV value, or the game-mode ceiling.</summary>
        public static int SafeMs { get { return GameMode ? Math.Max(SleepMs, GameMaxMs) : SleepMs; } }

        // ---- counters (telemetry). Written by the sampler thread with Interlocked, read with Interlocked.Read ----
        public static long Samples, Cycles, PosFails, PixFails, PixInvalid, ThreadErrors;
        public static volatile int LastPosRc, LastPixRc;
        public static volatile string LastError = "";
        static long _winSamples0, _winCycles0;   // render thread only (Describe)
        static DateTime _winT0 = DateTime.UtcNow;
        public static double Sleep1Ms = -1;      // measured cost of Thread.Sleep(1) on this runtime (set in Init)
        static volatile int _lagMin = int.MaxValue, _lagMax = int.MinValue;

        static string Fail(string e) { InitError = e; return e; }

        public static string Init(int zoneCount, double bandFrac)
        {
            if (_cond != null && _geomReady && _zones == zoneCount && !LayoutStale) return null;
            try
            {
                if (_cond == null)
                {
                    // Resolve a complete family before making any native measurement calls.
                    if (_lib == IntPtr.Zero) _lib = dlopen(LibPath, RTLD_LAZY);
                    if (_lib == IntPtr.Zero) _lib = dlopen("libvideoenhance.so", RTLD_LAZY);
                    if (_lib == IntPtr.Zero)
                        return Fail("dlopen libvideoenhance.so failed: " + Marshal.PtrToStringAnsi(dlerror()));
                    var families = RgbMeasureApi.Discover(name => dlsym(_lib, name), PlatformVersion, out SymbolReport);
                    if (families.Count == 0) return Fail("no complete RGB-measure family: " + SymbolReport);
                    if (_condBuf == IntPtr.Zero) _condBuf = Marshal.AllocHGlobal(BufBytes);   // once: a retry must not leak
                    if (_colBuf == IntPtr.Zero) _colBuf = Marshal.AllocHGlobal(BufBytes);
                    var failures = new List<string>();
                    foreach (var family in families)
                    {
                        Marshal.Copy(_zero, 0, _condBuf, BufBytes);
                        Marshal.Copy(_zero, 0, _colBuf, BufBytes);
                        var cond = (CondFn)Marshal.GetDelegateForFunctionPointer(family.Condition, typeof(CondFn));
                        var pos = (PosFn)Marshal.GetDelegateForFunctionPointer(family.Position, typeof(PosFn));
                        var pix = (PixFn)Marshal.GetDelegateForFunctionPointer(family.Pixel, typeof(PixFn));

                        CondRc = cond(_condBuf);
                        Slots = Marshal.ReadInt32(_condBuf, 0);
                        BlockW = Marshal.ReadInt32(_condBuf, 4);
                        BlockH = Marshal.ReadInt32(_condBuf, 8);
                        SleepMsReported = Marshal.ReadInt32(_condBuf, 12);
                        FullW = Marshal.ReadInt32(_condBuf, 16);
                        FullH = Marshal.ReadInt32(_condBuf, 20);
                        CondExtra6 = Marshal.ReadInt32(_condBuf, 24);
                        CondExtra7 = Marshal.ReadInt32(_condBuf, 28);
                        if (CondRc < 0 || !RgbMeasureApi.ValidCondition(Slots, BlockW, BlockH, FullW, FullH))
                        {
                            failures.Add(family.Name + " condition rc=" + CondRc + " slots=" + Slots +
                                         " full=" + FullW + "x" + FullH + " block=" + BlockW + "x" + BlockH);
                            continue;
                        }
                        SleepMs = Math.Max(MinSettleMs, Math.Min(MaxSettleMs, SleepMsReported));
                        _cond = cond; _pos = pos; _pix = pix;
                        ApiFamily = family.Name;
                        break;
                    }
                    if (_cond == null) return Fail(string.Join("; ", failures.ToArray()));

                    // How coarse is Thread.Sleep here? HyperTizen measured ~20 ms; it decides how Wait() may
                    // idle without burning a core.
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < 10; i++) Thread.Sleep(1);
                    Sleep1Ms = sw.Elapsed.TotalMilliseconds / 10.0;
                }

                // Zone centres come from the SAME ZoneLayout class the video plane uses (clockwise from the
                // top-left), at the plane's aspect, scaled into the panel's measure space - so zone i here is
                // zone i downstream, and the LED mapping needs no special case.
                var layout = new ZoneLayout(VideoPlaneCapture.PlaneW, VideoPlaneCapture.PlaneH, zoneCount, bandFrac);
                int n = layout.Zones.Length;
                var px = new int[n]; var py = new int[n];
                var fx2 = new double[n]; var fy2 = new double[n];
                for (int i = 0; i < n; i++)
                {
                    Zone z = layout.Zones[i];
                    fx2[i] = ((z.X0 + z.X1) * 0.5) / VideoPlaneCapture.PlaneW;
                    fy2[i] = ((z.Y0 + z.Y1) * 0.5) / VideoPlaneCapture.PlaneH;
                }
                lock (_lock)
                {
                    _geomLayout = layout; _zones = n; _px = px; _py = py; _fx = fx2; _fy = fy2;
                    Place(); _rebuild = true;
                }
                _geomReady = true;
                InitError = null;
                return null;
            }
            catch (Exception e)
            {
                return Fail(e.GetType().Name + ": " + e.Message);
            }
        }

        public static int ZoneTotal { get { return _zones; } }
        /// <summary>The per-edge zone split changed since the measure positions were placed.</summary>
        public static bool LayoutStale { get { var l = _geomLayout; return l != null && l.IsStale; } }

        // ================================================================ native calls (slot-guarded)

        /// <summary>The ONLY way this class arms a slot. A slot the library did not report is refused.</summary>
        static int SetPos(int slot, int x, int y)
        {
            if ((uint)slot >= (uint)Slots) return -1;
            int rc = _pos(slot, x, y);
            LastPosRc = rc;
            if (rc < 0) Interlocked.Increment(ref PosFails);
            return rc;
        }

        /// <summary>The ONLY way this class reads a slot. Returns 0 = ok, 1 = call failed or slot refused,
        /// 2 = the library returned an out-of-range value.</summary>
        static int ReadPix(int slot, out int r, out int g, out int b, out int lag)
        {
            r = g = b = lag = 0;
            if ((uint)slot >= (uint)Slots) return 1;
            Marshal.Copy(_zero, 0, _colBuf, BufBytes);
            int rc = _pix(slot, _colBuf);
            LastPixRc = rc;
            if (rc < 0) { Interlocked.Increment(ref PixFails); return 1; }
            r = Marshal.ReadInt32(_colBuf, 0); g = Marshal.ReadInt32(_colBuf, 4); b = Marshal.ReadInt32(_colBuf, 8);
            lag = Marshal.ReadInt32(_colBuf, 12);
            if (r < 0 || g < 0 || b < 0 || r > 1023 || g > 1023 || b > 1023) { Interlocked.Increment(ref PixInvalid); return 2; }
            return 0;
        }

        // ================================================================ timing
        /// <summary>Exact short wait on a stopwatch. A bare Thread.Sleep(d) is only as fine as the runtime's
        /// timer (HyperTizen saw ~20 ms), which would put a floor under every delay under test. Idle with
        /// Sleep(1) while more than ~2.5 ms remain IF this runtime's Sleep(1) really is ~1 ms, otherwise
        /// yield with Sleep(0).</summary>
        static void Wait(int ms)
        {
            if (ms <= 0) return;
            long t0 = Stopwatch.GetTimestamp();
            long target = (long)ms * Stopwatch.Frequency / 1000;
            long coarse = (long)(2.5 * Stopwatch.Frequency / 1000);
            bool fineSleep = Sleep1Ms > 0 && Sleep1Ms < 2.0;
            while (true)
            {
                long rem = target - (Stopwatch.GetTimestamp() - t0);
                if (rem <= 0) break;
                if (fineSleep && rem > coarse) Thread.Sleep(1); else Thread.Sleep(0);
            }
        }

        // ================================================================ the sampler thread
        static readonly object _lock = new object();   // shared data (values, geometry, rectangle, diagnostics)
        static readonly object _gate = new object();   // held by the sampler thread for the duration of a Step
        static volatile Thread _thr;
        static volatile bool _wantRun, _exit;
        public static bool Running { get { return _wantRun; } }

        // pz: number of positions measured round the perimeter (control token pz)
        static volatile int _pzReq = 24;
        /// <summary>Points actually measured (game mode uses fewer than requested).</summary>
        public static int PzInUse { get { return _pz; } }
        public static int PzRequested { get { return _pzReq; } set { _pzReq = Math.Max(4, value); } }
        static volatile int _pz;
        static volatile bool _rebuild = true;
        // sampler-owned except where noted; _mz/_val/_have/_pz are replaced/updated under _lock
        static int[] _mz;                         // zone index of each measured position
        static int[] _mpx, _mpy;
        static int[] _val;                        // pz*3 raw 10-bit
        static bool[] _have;
        static int _cur;
        // FOCUS ON MOTION (config ppiFocusMotion): slot 0 keeps the round-robin, slot 1 goes to the point
        // whose last measurement changed most, weighted by how long ago it was read, so a moving edge is
        // re-measured several times as often while every point is still read at least every pz batches.
        public static volatile bool FocusMotion;
        static int[] _pick;

        static int[] _delta;                      // per point: largest channel change at its last reading (10-bit)
        static long[] _lastRead;                  // per point: batch number of its last reading
        static long _batch;
        public static long FocusPicks;
        // Stale check (read-only diagnosis): every 25th batch the same positions are read a second time
        // WITHOUT moving. That second value cannot carry anything of the previous position, so a large
        // difference to the first read (taken right after the move) means the wait was too short.
        public static long StaleChecks, StaleMismatch, StaleEarly, StaleMoving;
        /// <summary>Re-read suspicious reads (see the sampler loop). Off only for comparison tests.</summary>
        public static volatile bool ReRead = true;
        const int ReDiff10 = 48;
        static int[] _got, _slotPrev, _slotPrevOld;   // _slotPrevOld: what the slot read at its PREVIOUS point
        static long _winPrevMatch, PrevMatchTotal, _winMix;
        // ---- game mode: a LONE big jump (no ring neighbour jumped the same way in the last 0.3 s) is taken
        // only 40 % until confirmed: by the point's next reading, or by a neighbour jumping the same way, which
        // then also lifts this point to its full value. A cut moves all points, so its neighbours confirm it
        // within a batch or two; a one-reading flash (stale value or a tiny highlight) shows at 40 %. ----
        // OFF since v25: on the reference TV's PS5 all 288 damped jumps in 72 s were real (the reads at the game-mode wait
        // are clean on a still picture), so it only delayed real changes. Kept for tests.
        public static volatile bool GameDampLone = false;
        public static volatile bool StreamHoldLone = true, GameHoldLone = true;
        public static long LoneJumpsReverted, GameConfirmed, GameReverted, StreamConfirmed, StreamReverted;
        /// <summary>Game mode: a point holding a lone jump, measured again in the very next batch.</summary>
        static volatile int _priorityPoint = -1;
        static int[] _pendPre;
        static bool[] _pendMatch; static int[] _pendWait;

        /// <summary>Clock for the hold window; the host tests replace it with a simulated one.</summary>
        internal static Func<DateTime> Clock = () => DateTime.UtcNow;
        /// <summary>One raw reading of slot k at point m, in the order the sampler thread takes them (slot 0
        /// first): slot history, early-read match, game-mode counters, dark filter, flash diagnosis, lone-jump
        /// hold, stored value. The host tests feed simulated readings through this same method.</summary>
        static void ProcessRead(int k, int armed, int m, int rr, int gg, int bb, int waitMs, bool dd)
        {
            int ps = k * 3;
            if (_slotPrev == null) { _slotPrev = new int[16 * 3]; _slotPrevOld = new int[16 * 3]; }
            _slotPrevOld[ps] = _slotPrev[ps]; _slotPrevOld[ps + 1] = _slotPrev[ps + 1]; _slotPrevOld[ps + 2] = _slotPrev[ps + 2];
            _slotPrev[ps] = rr; _slotPrev[ps + 1] = gg; _slotPrev[ps + 2] = bb;
            // an early read shows what a slot read at its previous point: match against both slots' previous values
            bool prevMatch = false;
            for (int k2 = 0; k2 < armed && !prevMatch; k2++)
            {
                int q = k2 * 3;
                int[] src = k2 <= k ? _slotPrevOld : _slotPrev;     // slots after k still hold their previous value
                if (Math.Max(Math.Abs(rr - src[q]), Math.Max(Math.Abs(gg - src[q + 1]), Math.Abs(bb - src[q + 2]))) <= 24) prevMatch = true;
            }
            if (GameMode) NoteMotionRead(waitMs);
            lock (_lock)
            {
                _readPrevMatch = prevMatch; _readWait = waitMs;
                if (dd) DarkFilter(m, ref rr, ref gg, ref bb);
                else if (_dark[m]) { _dark[m] = false; _ringN[m] = 0; }
                int d = Math.Max(Math.Abs(rr - _val[m * 3]), Math.Max(Math.Abs(gg - _val[m * 3 + 1]), Math.Abs(bb - _val[m * 3 + 2])));
                _delta[m] = _have[m] ? d : 0;
                if (_have[m]) NoteSpike(m, d, rr, gg, bb);
                // streaming (not game mode): a lone big jump is HELD until confirmed (a test saw a 33 ms flash in
                // Prime: p11 304,186,222 -> 140,68,92 -> back). Game mode: off (all jumps there were real).
                // game mode with damping off: counted only (show = 100 %), so confirmed / reverted tell real from flash
                // game mode since v28: held too (19 % of lone jumps were flashes, ~1 every 2 s), and the point is
                // measured again in the very next batch (~45 ms) instead of waiting its turn (~220 ms)
                if (_have[m] && (GameMode ? GameHoldLone : StreamHoldLone)) GameLoneJump(m, d, ref rr, ref gg, ref bb, 0.0);
                _lastRead[m] = _batch;
                _val[m * 3] = rr; _val[m * 3 + 1] = gg; _val[m * 3 + 2] = bb;
                _have[m] = true;
                Samples++;       // under _lock: Describe reads it under _lock too
            }
        }

        /// <summary>Chooses the points of one batch: round-robin, the held point first (game mode), the rest by
        /// Focus on Motion. The host tests use the same method.</summary>
        static void PickBatch(int armed, int pz, int[] pick)
        {
            bool focus = (FocusMotion || GameMode) && armed >= 2 && pz > armed;   // game mode: always on
            int rr0 = focus ? armed - 1 : armed;           // slots filled round-robin
            for (int j = 0; j < rr0; j++) { pick[j] = _cur; _cur = (_cur + 1) % pz; }
            int prio = _priorityPoint;
            if (prio >= 0 && prio < pz && armed >= 2 && pz > armed)
            {
                bool takenP = false;
                for (int j = 0; j < rr0; j++) if (pick[j] == prio) takenP = true;
                if (!takenP) { pick[armed - 1] = prio; focus = false; }
                _priorityPoint = -1;
            }
            if (focus)
            {
                // the remaining slot: highest (change + floor) x age, never a point already armed
                int best = -1; double bestScore = -1;
                for (int m = 0; m < pz; m++)
                {
                    bool taken = false;
                    for (int j = 0; j < rr0; j++) if (pick[j] == m) { taken = true; break; }
                    if (taken) continue;
                    double score = (_delta[m] + 8.0) * (_batch - _lastRead[m]);
                    if (score > bestScore) { bestScore = score; best = m; }
                }
                pick[armed - 1] = best;
                FocusPicks++;
            }
        }

        /// <summary>Host tests: n measured points round the edge of a 3840x2160 measure space, game mode on,
        /// 2 slots, all state fresh.</summary>
        internal static void TestInit(int n)
        {
            lock (_lock)
            {
                Slots = 2; FullW = 3840; FullH = 2160; _pz = n; _cur = 0; _batch = 0;
                _mz = new int[n]; _mpx = new int[n]; _mpy = new int[n];
                _val = new int[n * 3]; _have = new bool[n]; _delta = new int[n]; _lastRead = new long[n];
                _ring = new int[n * 9]; _ringN = new int[n]; _ringPos = new int[n]; _dark = new bool[n]; _sub = new int[n];
                for (int m = 0; m < n; m++)
                {   // clockwise from top-left
                    double t = m / (double)n * 4.0;
                    if (t < 1) { _mpx[m] = (int)(t * 3840); _mpy[m] = 80; }
                    else if (t < 2) { _mpx[m] = 3760; _mpy[m] = (int)((t - 1) * 2160); }
                    else if (t < 3) { _mpx[m] = (int)((3 - t) * 3840); _mpy[m] = 2080; }
                    else { _mpx[m] = 80; _mpy[m] = (int)((4 - t) * 2160); }
                }
                _pend = null; _slotPrev = null; _slotPrevOld = null; _priorityPoint = -1; _spkPre = null;
            }
        }
        /// <summary>Host tests: one batch. pick gets the points; read(slot, point) returns the simulated raw
        /// reading; the wait in use comes from EffectiveSleepMs as on the TV.</summary>
        internal static int TestBatch(Func<int, int, int[]> read, int[] pickOut)
        {
            int armed = Math.Min(Slots, _pz);
            _batch++;
            PickBatch(armed, _pz, pickOut);
            int waitMs = EffectiveSleepMs;
            for (int k = 0; k < armed; k++)
            {
                int[] v = read(k, pickOut[k]);
                ProcessRead(k, armed, pickOut[k], v[0], v[1], v[2], waitMs, false);
            }
            return waitMs;
        }
        internal static void TestSetGameMode(bool on) { GameMode = on; }
        internal static int TestX(int m) { return _mpx[m]; }
        internal static int TestY(int m) { return _mpy[m]; }

        static void ProbeTime(long t0) { _tProbe += Stopwatch.GetTimestamp() - t0; }
        static bool _readPrevMatch; static int _readWait;

        // ---- v32 motion check (game mode): per wait, reads / held lone jumps / reverted / reverted whose held
        // value was another point's previous read (= early). Counts in motion too: a reverted jump to exactly the
        // value a slot read at its previous point is no game content. SettleAuto takes it (+1 / +2). ----
        sealed class MotionAcc { public long Reads, Lone, Reverted, Early; }
        static readonly Dictionary<int, MotionAcc> _motion = new Dictionary<int, MotionAcc>();   // window, under _motionLock
        static readonly Dictionary<int, MotionAcc> _motionRun = new Dictionary<int, MotionAcc>(); // for SettleAuto
        static readonly object _motionLock = new object();
        static MotionAcc Acc(Dictionary<int, MotionAcc> d, int ms) { MotionAcc a; if (!d.TryGetValue(ms, out a)) d[ms] = a = new MotionAcc(); return a; }
        static void NoteMotionRead(int ms) { lock (_motionLock) { Acc(_motion, ms).Reads++; Acc(_motionRun, ms).Reads++; } }
        static void NoteMotionLone(int ms) { lock (_motionLock) { Acc(_motion, ms).Lone++; Acc(_motionRun, ms).Lone++; } }
        static void NoteMotionRevert(int ms, bool early)
        {
            lock (_motionLock)
            {
                Acc(_motion, ms).Reverted++; Acc(_motionRun, ms).Reverted++;
                if (early) { Acc(_motion, ms).Early++; Acc(_motionRun, ms).Early++; }
            }
        }
        static string MotionWindow()
        {
            lock (_motionLock)
            {
                if (_motion.Count == 0) return "none";
                var parts = new List<string>();
                foreach (var kv in _motion)
                    parts.Add(kv.Key + "ms: reads " + kv.Value.Reads + " lone " + kv.Value.Lone + " reverted " + kv.Value.Reverted + " early(prev-point) " + kv.Value.Early);
                _motion.Clear();
                return string.Join("; ", parts);
            }
        }
        /// <summary>For SettleAuto: once at least minReads were taken at the wait in use, hands out the counts
        /// for that wait and resets them. False while too few.</summary>
        public static bool TakeMotion(int ms, long minReads, out long reads, out long lone, out long reverted, out long early)
        {
            reads = lone = reverted = early = 0;
            lock (_motionLock)
            {
                MotionAcc a;
                if (!_motionRun.TryGetValue(ms, out a) || a.Reads < minReads) return false;
                reads = a.Reads; lone = a.Lone; reverted = a.Reverted; early = a.Early;
                _motionRun.Clear();
                return true;
            }
        }
        /// <summary>Reads per motion-check window (about 100 s of play at 34 ms).</summary>
        public const long MotionWindowReads = 6000;
        /// <summary>The agreed rule for the motion check: early reads (reverted jumps to another point's previous
        /// value) per window at one wait. 0.5 % or more: +2 ms (clearly wrong); 10 or more (0.17 %): +1 ms; else 0.
        /// Game content matches another point now and then even at the safe 40 ms (S90H: 1 in 5,718 readings, 34 ms
        /// 2 in 6,800). v1.3.0 test builds raised at 3 in 2,000: at that rate it fires about once an hour by chance,
        /// and since a raise is kept, the wait crept up towards 40 ms. 10 in 6,000 by chance: about 1 in 100,000
        /// windows; 32 ms (2.6 per 1,000, about 16 per window) still raises.</summary>
        public static int MotionStep(long reads, long early)
        {
            if (reads <= 0) return 0;
            if (early * 200 >= reads && early >= 10) return 2;
            if (early >= 10) return 1;
            return 0;
        }
        /// <summary>Forgets the motion counts (Game Mode started, or the wait changed).</summary>
        public static void ResetMotion() { lock (_motionLock) { _motionRun.Clear(); _motion.Clear(); } }
        static int[] _pendFull; static bool[] _pend; static long[] _jumpT; static int[] _jumpSign;
        public static long LoneJumpsDamped, LoneJumpsConfirmed;
        static void GameLoneJump(int m, int d, ref int r, ref int g, ref int b, double show)
        {
            int n = _val.Length / 3;
            if (_pend == null || _pend.Length != n) { _pend = new bool[n]; _pendFull = new int[n * 3]; _pendPre = new int[n * 3]; _jumpT = new long[n]; _jumpSign = new int[n]; _pendMatch = new bool[n]; _pendWait = new int[n]; }
            long now = Clock().Ticks;
            if (_pend[m])
            {   // next reading of this point decides: near the held jump = real (taken), near the old value = a flash
                _pend[m] = false;
                int toFull = Math.Max(Math.Abs(r - _pendFull[m * 3]), Math.Max(Math.Abs(g - _pendFull[m * 3 + 1]), Math.Abs(b - _pendFull[m * 3 + 2])));
                int toPre = Math.Max(Math.Abs(r - _pendPre[m * 3]), Math.Max(Math.Abs(g - _pendPre[m * 3 + 1]), Math.Abs(b - _pendPre[m * 3 + 2])));
                if (toFull <= toPre) { LoneJumpsConfirmed++; if (GameMode) GameConfirmed++; else StreamConfirmed++; }
                else
                {
                    LoneJumpsReverted++; if (GameMode) GameReverted++; else StreamReverted++;
                    // reverted AND the held value was another point's previous read: an early read, also in motion
                    if (GameMode) NoteMotionRevert(_pendWait[m], _pendMatch[m]);
                }
                d = Math.Max(Math.Abs(r - _val[m * 3]), Math.Max(Math.Abs(g - _val[m * 3 + 1]), Math.Abs(b - _val[m * 3 + 2])));
                if (toFull <= toPre) { _jumpT[m] = now; return; }            // confirmed: taken in full
            }
            if (d <= 150) return;
            int lum = (r + g + b) - (_val[m * 3] + _val[m * 3 + 1] + _val[m * 3 + 2]);
            int sign = lum >= 0 ? 1 : -1;
            int p = (m - 1 + n) % n, q = (m + 1) % n;
            bool nb = false;
            foreach (int o in new[] { p, q })
                if (_jumpSign[o] == sign && (now - _jumpT[o]) < 3000000)
                {
                    nb = true;
                    if (_pend[o])
                    {   // this jump confirms the neighbour's pending one
                        _val[o * 3] = _pendFull[o * 3]; _val[o * 3 + 1] = _pendFull[o * 3 + 1]; _val[o * 3 + 2] = _pendFull[o * 3 + 2];
                        _pend[o] = false; LoneJumpsConfirmed++;
                    }
                }
            _jumpT[m] = now; _jumpSign[m] = sign;
            if (nb) return;
            _pend[m] = true; LoneJumpsDamped++;
            _pendMatch[m] = _readPrevMatch; _pendWait[m] = _readWait;
            if (GameMode) NoteMotionLone(_readWait);
            if (GameMode) _priorityPoint = m;
            _pendFull[m * 3] = r; _pendFull[m * 3 + 1] = g; _pendFull[m * 3 + 2] = b;
            _pendPre[m * 3] = _val[m * 3]; _pendPre[m * 3 + 1] = _val[m * 3 + 1]; _pendPre[m * 3 + 2] = _val[m * 3 + 2];
            r = _val[m * 3] + (int)((r - _val[m * 3]) * show); g = _val[m * 3 + 1] + (int)((g - _val[m * 3 + 1]) * show); b = _val[m * 3 + 2] + (int)((b - _val[m * 3 + 2]) * show);
        }

        // ---- flash diagnosis: a point that jumps far and is back within 0.6 s (under _lock) ----
        static int[] _spkPre; static long[] _spkT; static int[] _spkVal;
        static readonly Queue<string> _spikes = new Queue<string>();
        public static long SpikesTotal;
        static void NoteSpike(int m, int d, int r, int g, int b)
        {
            int n = _val.Length / 3;
            if (_spkPre == null || _spkPre.Length != n * 3) { _spkPre = new int[n * 3]; _spkT = new long[n]; _spkVal = new int[n * 3]; }
            long now = Clock().Ticks;
            if (_spkT[m] != 0)
            {
                double age = (now - _spkT[m]) / 1e7;
                int back = Math.Max(Math.Abs(r - _spkPre[m * 3]), Math.Max(Math.Abs(g - _spkPre[m * 3 + 1]), Math.Abs(b - _spkPre[m * 3 + 2])));
                if (age <= 0.6 && back <= 64)
                {
                    SpikesTotal++;
                    _spikes.Enqueue(new DateTime(_spkT[m], DateTimeKind.Utc).ToString("HH:mm:ss.f") + " p" + m + " " +
                        _spkPre[m * 3] + "," + _spkPre[m * 3 + 1] + "," + _spkPre[m * 3 + 2] + " -> " +
                        _spkVal[m * 3] + "," + _spkVal[m * 3 + 1] + "," + _spkVal[m * 3 + 2] + " -> back in " + Math.Round(age * 1000) + " ms" + (GameMode ? " (game)" : ""));
                    while (_spikes.Count > 10) _spikes.Dequeue();
                }
                _spkT[m] = 0;
            }
            if (d > 150)
            {
                _spkPre[m * 3] = _val[m * 3]; _spkPre[m * 3 + 1] = _val[m * 3 + 1]; _spkPre[m * 3 + 2] = _val[m * 3 + 2];
                _spkVal[m * 3] = r; _spkVal[m * 3 + 1] = g; _spkVal[m * 3 + 2] = b; _spkT[m] = now;
            }
        }   // stale-check mismatches whose first value = the previous point
        static long _winReReads, _winDropped, _winConfirmed, _winBatches, ReReadsTotal, DroppedTotal, ConfirmedTotal;

        /// <summary>A read worth a second look: far from this point's last value, or (a smaller jump) close
        /// to what this slot read at its previous position, which is what an early read looks like.</summary>
        static bool Suspicious(int m, int slot, int r, int g, int b)
        {
            if (!_have[m]) return false;
            int d = Math.Max(Math.Abs(r - _val[m * 3]), Math.Max(Math.Abs(g - _val[m * 3 + 1]), Math.Abs(b - _val[m * 3 + 2])));
            if (d > ReDiff10) return true;
            if (d <= ReDiff10 / 2 || _slotPrev == null) return false;
            int ps = slot * 3;
            int dp = Math.Max(Math.Abs(r - _slotPrev[ps]), Math.Max(Math.Abs(g - _slotPrev[ps + 1]), Math.Abs(b - _slotPrev[ps + 2])));
            return dp <= 8;
        }

        /// <summary>Per stats window: batches, re-reads, dropped (early) reads, confirmed jumps; resets.</summary>
        static Dictionary<string, object> ReReadWindow()
        {
            long b = Interlocked.Exchange(ref _winBatches, 0), r = Interlocked.Exchange(ref _winReReads, 0);
            long d = Interlocked.Exchange(ref _winDropped, 0), c = Interlocked.Exchange(ref _winConfirmed, 0);
            ReReadsTotal += r; DroppedTotal += d; ConfirmedTotal += c;
            return new Dictionary<string, object>
            {
                { "stale_first_is_prev_point", Interlocked.Exchange(ref _winPrevMatch, 0) },
                { "stale_first_is_prev_point_total", PrevMatchTotal },
                { "stale_first_between_prev_and_true", Interlocked.Exchange(ref _winMix, 0) },
                { "low_input_lag_reads_off", Interlocked.Exchange(ref _winLag0, 0) },
                { "low_input_lag_reads_on", Interlocked.Exchange(ref _winLag1, 0) },
                { "enabled", ReRead }, { "batches", b }, { "rereads", r }, { "dropped_early", d }, { "confirmed_jumps", c },
                { "rereads_total", ReReadsTotal }, { "dropped_total", DroppedTotal }, { "confirmed_total", ConfirmedTotal },
            };
        }
        static long _autoBatches, _autoDropped;
        // time per batch, split (Stopwatch ticks, sampler thread; read and reset per stats window)
        // Stillness for the game-mode table (v29b): own measure, tolerant to noise, HDR dither and Dark Detail.
        // A point counts as still while each reading stays within StillTol (10-bit) of its reference value;
        // a bigger change sets a new reference and restarts the point's still time.
        const int StillTol = 40;
        static int[] _stillRef; static long[] _stillSince;
        static void NoteStill(int m, int r, int g, int b)
        {
            if (_stillRef == null || _stillRef.Length < (m + 1) * 3) { _stillRef = new int[256 * 3]; _stillSince = new long[256]; }
            int p = m * 3; long now = Stopwatch.GetTimestamp();
            if (_stillSince[m] == 0 || Math.Abs(r - _stillRef[p]) > StillTol || Math.Abs(g - _stillRef[p + 1]) > StillTol || Math.Abs(b - _stillRef[p + 2]) > StillTol)
            { _stillRef[p] = r; _stillRef[p + 1] = g; _stillRef[p + 2] = b; _stillSince[m] = now; }
        }
        /// <summary>Share of the measured points that have been still for at least sec seconds (0..1), and the
        /// longest time that 90 % of the points have been still.</summary>
        public static double StillShare(double sec, out double sec90)
        {
            sec90 = 0; var since = _stillSince; var mpx = _mpx; int n = mpx == null ? 0 : mpx.Length;
            if (since == null || n <= 0) return 0;
            long now = Stopwatch.GetTimestamp(); var ages = new List<double>(n);
            for (int m = 0; m < n && m < since.Length; m++) ages.Add(since[m] == 0 ? 0 : (now - since[m]) / (double)Stopwatch.Frequency);
            ages.Sort();
            sec90 = Math.Round(ages[(int)(ages.Count * 0.1)], 1);
            int ok = 0; foreach (var a in ages) if (a >= sec) ok++;
            return ok / (double)ages.Count;
        }
        static long _tSus;
        static long _tPick, _tSetPos, _tWait, _tRead, _tReRead, _tCheck, _tProbe, _tBatches;
        static DateTime _tWin0 = DateTime.UtcNow;
        static string BatchTime()
        {
            double f = 1000.0 / Stopwatch.Frequency;
            long n = _tBatches; double win = (DateTime.UtcNow - _tWin0).TotalMilliseconds;
            string s = n == 0 ? "no batches" :
                "per batch ms: pick " + Math.Round(_tPick * f / n, 2) + " setpos " + Math.Round(_tSetPos * f / n, 2) + " wait " + Math.Round(_tWait * f / n, 2) +
                " read " + Math.Round(_tRead * f / n, 2) + " reread " + Math.Round(_tReRead * f / n, 2) + " check " + Math.Round(_tCheck * f / n, 2) +
                " | probe share " + Math.Round(100.0 * _tProbe * f / Math.Max(1, win), 1) + " % | other " +
                Math.Round(100.0 * (win - (_tPick + _tSetPos + _tWait + _tRead + _tReRead + _tCheck + _tProbe) * f) / Math.Max(1, win), 1) + " % | batches/s " + Math.Round(n * 1000 / Math.Max(1, win), 1);
            s += " | suspicious batches " + (n > 0 ? Math.Round(100.0 * _tSus / n, 1) : 0) + " %" + (GameMode ? " (no re-read in game mode: held + re-measured next batch)" : "");
            _tPick = _tSetPos = _tWait = _tRead = _tReRead = _tCheck = _tProbe = _tBatches = _tSus = 0; _tWin0 = DateTime.UtcNow;
            return s;
        }
        // lowInputLagOnOff as the TV reports it with every read (game mode / low input lag?), per window
        static long _winLag0, _winLag1;
        static int _autoMs;
        static DateTime _autoSinceUtc = DateTime.UtcNow;

        /// <summary>Batches per second at the wait in use since it was set (re-reads included in the time):
        /// every batch ends with correct values, so this is the rate of correct measurements / 2.</summary>
        public static double BatchRate(out int ms)
        {
            ms = _autoMs;
            double s = (DateTime.UtcNow - _autoSinceUtc).TotalSeconds;
            return s > 5 ? Interlocked.Read(ref _autoBatches) / s : -1;
        }

        /// <summary>For Auto: batches and dropped early reads at the wait in use, once at least
        /// <paramref name="min"/> batches ran; then counts again.</summary>
        public static bool TakeDropStats(int min, out int ms, out long batches, out long dropped)
        {
            ms = _autoMs; batches = Interlocked.Read(ref _autoBatches); dropped = Interlocked.Read(ref _autoDropped);
            if (batches < min) return false;
            Interlocked.Exchange(ref _autoBatches, 0); Interlocked.Exchange(ref _autoDropped, 0);
            return true;
        }

        /// <summary>Is one more ms of wait worth it? Each dropped read costs a re-read of (tv - wait) ms. One
        /// ms more is assumed to cut early reads in proportion (none left at the TV value). Worth it when the
        /// re-read time saved per batch exceeds the 1 ms added. Pure, for the self-test.</summary>
        public static bool RaiseForRate(int waitMs, int tvMs, long batches, long dropped)
        {
            if (batches <= 0 || waitMs + 1 >= tvMs) return false;
            double s = Math.Min(1.0, dropped / (double)batches);     // share of batches with an early read
            double e = tvMs - waitMs;
            double now = s * e, after = s * (e - 1) / e * (e - 1);
            return now - after > 1.0;
        }
        public static int StaleMaxDiff;
        // per stats window and per wait (ms): checks, early, moving, max diff. On a mismatch a THIRD read
        // (again without moving) decides: third = second -> the first read came too early; third differs
        // from the second as well -> the picture itself moves.
        static Dictionary<int, int[]> _staleWin = new Dictionary<int, int[]>();
        static readonly object _staleLock = new object();
        // for Auto Measure Wait: checks and early reads at the wait currently in use (reset when it changes)
        static int _accMs, _accChecks, _accEarly, _accUnclear, _accPrev, _accInform, _accBad;
        public static int LastTakenInformative, LastTakenBad;

        /// <summary>Auto's answer to a block of stale checks: 0 keep, +1 ms on early reads (>= 1 % and >= 3),
        /// +2 ms when in doubt (>= 5 %, or more unclear than clearly early).</summary>
        public static int StaleStep(int checks, int early, int unclear)
        {
            if (checks <= 0) return 0;
            double share = (early + unclear) / (double)checks;
            if (early + unclear < 3 || share < 0.01) return 0;
            return share >= 0.05 || unclear > early ? 2 : 1;
        }

        /// <summary>Hands Auto the stale-check counts once at least <paramref name="min"/> checks ran at the
        /// current wait, then starts counting again.</summary>
        public static bool TakeStaleStats(int min, out int ms, out int checks, out int early, out int unclear)
        {
            int prev;
            return TakeStaleStats(min, out ms, out checks, out early, out unclear, out prev);
        }

        /// <summary>As above, plus mismatches whose first value was the slot's previous point (an early read
        /// for certain, also on a moving picture).</summary>
        public static bool TakeStaleStats(int min, out int ms, out int checks, out int early, out int unclear, out int prev)
        {
            lock (_staleLock)
            {
                ms = _accMs; checks = _accChecks; early = _accEarly; unclear = _accUnclear; prev = _accPrev;
                if (checks < min) return false;
                LastTakenInformative = _accInform; LastTakenBad = _accBad;
                _accChecks = 0; _accEarly = 0; _accUnclear = 0; _accPrev = 0; _accInform = 0; _accBad = 0;
                return true;
            }
        }
        const int StaleDiff10 = 48;
        // render-thread scratch for Snapshot (reused, grown only if pz grows)
        static int[] _snapZ, _snapV;

        /// <summary>Start (or resume) the sampler thread. Idempotent; a no-op after Shutdown.</summary>
        public static void Start()
        {
            if (!Ready || _exit) return;
            lock (_lock)
            {
                if (_thr == null)
                {
                    var t = new Thread(Run) { IsBackground = true, Name = "ppi-sampler" };
                    _thr = t;
                    t.Start();
                }
            }
            _wantRun = true;
        }

        /// <summary>Stop making native calls and WAIT until the sampler is outside Step (or 2 s). Safe to
        /// call when never started. The deploy rule depends on this: after 'paused' is reported no ppi
        /// call may be in flight, and none can start (the thread re-checks _wantRun inside _gate).</summary>
        public static bool Park()
        {
            _wantRun = false;
            if (_thr == null) return true;
            if (!Monitor.TryEnter(_gate, 2000)) return false;
            Monitor.Exit(_gate);
            return true;
        }

        public static void Shutdown() { _exit = true; Park(); }

        static void Run()
        {
            while (!_exit)
            {
                bool ran = false, failed = false;
                lock (_gate)
                {
                    if (_wantRun && !_exit)
                    {
                        ran = true;
                        try { Step(); }
                        catch (Exception e)
                        {
                            Interlocked.Increment(ref ThreadErrors);
                            LastError = e.GetType().Name + ": " + e.Message;
                            failed = true;
                        }
                    }
                }
                if (failed) Thread.Sleep(50);        // a persistent fault must not spin
                else if (!ran) Thread.Sleep(10);
            }
        }

        static bool Abort() { return !_wantRun || _exit; }

        static int EffectivePz() { return Math.Max(4, Math.Min(_zones, GameMode ? Math.Min(_pzReq, GamePz) : _pzReq)); }

        static void RebuildMeasured()
        {
            int pz = EffectivePz();
            lock (_lock)
            {
                bool resize = (_mz == null || _pz != pz);
                if (resize)
                {
                    _mz = new int[pz]; _mpx = new int[pz]; _mpy = new int[pz];
                    _val = new int[pz * 3]; _have = new bool[pz];
                    _delta = new int[pz]; _lastRead = new long[pz];
                    _ring = new int[pz * 9]; _ringN = new int[pz]; _ringPos = new int[pz]; _dark = new bool[pz]; _sub = new int[pz];
                    _cur = 0;
                }
                _pz = pz;
                for (int k = 0; k < pz; k++)
                {
                    int z = (int)Math.Round(k * (double)_zones / pz);
                    if (z >= _zones) z = _zones - 1;
                    _mz[k] = z; _mpx[k] = _px[z]; _mpy[k] = _py[z];
                }
                _rebuild = false;
            }
        }

        // ---- DARK DETAIL (config / Settings ppiDarkDetail, default off) ----
        // A 16x16 spot on a black star field mostly reads 0 and misses faint nebulae. For a point whose last
        // three readings average dark (max channel < 48 of 1023), each visit measures one of three spots
        // (centre, and 2 % of the screen to either side along the edge) and the point shows the MEAN of its
        // last three readings: a star that is hit once and missed twice gives a steady faint glow instead
        // of flicker. Hysteresis: back to the single spot only when that mean rises above 150. Costs no
        // extra reads (same rate per point); a dark point's value is a mean over ~3 visits (~0.5 s).
        public static volatile bool DarkDetail;
        static int[] _ring, _ringN, _ringPos, _sub;
        static bool[] _dark;
        const int DarkEnter10 = 48, DarkLeave10 = 150, DarkJump10 = 200;

        static void SubPos(int m, int sub, ref int x, ref int y)
        {
            if (sub == 0) return;
            int sign = sub == 1 ? -1 : 1;
            bool horizontalEdge = y < FullH * 0.3 || y > FullH * 0.7;   // top/bottom: shift along x
            if (horizontalEdge) x = Math.Max(0, Math.Min(FullW - BlockW - 1, x + sign * (int)(FullW * 0.02)));
            else y = Math.Max(0, Math.Min(FullH - BlockH - 1, y + sign * (int)(FullH * 0.02)));
        }

        /// <summary>Caller holds _lock. Feeds the ring and replaces the reading by the 3-spot mean while dark.</summary>
        static void DarkFilter(int m, ref int r, ref int g, ref int b)
        {
            int p = _ringPos[m];
            _ring[m * 9 + p * 3] = r; _ring[m * 9 + p * 3 + 1] = g; _ring[m * 9 + p * 3 + 2] = b;
            _ringPos[m] = (p + 1) % 3;
            if (_ringN[m] < 3) _ringN[m]++;
            int n = _ringN[m], sr = 0, sg = 0, sb = 0;
            for (int i = 0; i < n; i++) { sr += _ring[m * 9 + i * 3]; sg += _ring[m * 9 + i * 3 + 1]; sb += _ring[m * 9 + i * 3 + 2]; }
            sr /= n; sg /= n; sb /= n;
            int mx = Math.Max(sr, Math.Max(sg, sb));
            int single = Math.Max(r, Math.Max(g, b));
            if (!_dark[m] && n == 3 && mx < DarkEnter10) { _dark[m] = true; _sub[m] = 1; }
            else if (_dark[m] && (mx > DarkLeave10 || single >= DarkJump10))
            {
                // any clear brightening is followed AT ONCE with the reading itself; averaging is for quiet dark only
                _dark[m] = false;
                _ringN[m] = 1; _ringPos[m] = 1;
                _ring[m * 9] = r; _ring[m * 9 + 1] = g; _ring[m * 9 + 2] = b;
            }
            if (_dark[m]) { r = sr; g = sg; b = sb; }
        }

        static long DarkCount()
        {
            lock (_lock) { if (_dark == null) return 0; long n = 0; for (int i = 0; i < _pz && i < _dark.Length; i++) if (_dark[i]) n++; return n; }
        }

        static void Step()
        {
            if (_rebuild || _pz != EffectivePz()) RebuildMeasured();

            // one-shot tasks, between batches
            if (Interlocked.Exchange(ref GridRequest, 0) == 1) { GridSweep(32, 18); return; }
            int fr = Interlocked.Exchange(ref FreshRequest, 0);
            if (fr > 0) { FreshnessTest(fr); return; }
            if (!BarsEnabled && (ActL != 0 || ActT != 0 || ActR != 1.0 || ActB != 1.0))
            {
                lock (_lock) { ActL = 0; ActT = 0; ActR = 1.0; ActB = 1.0; Place(); _rebuild = true; ProbeNote = "bars off: whole screen"; }
                _candCount = 0;
            }
            long tP0 = Stopwatch.GetTimestamp();
            if (_probeXs != null) { if (++_probeTick % 3 == 0) { ProbeBars(); ProbeTime(tP0); return; } }
            else if (ProbeDue()) { ProbeBars(); ProbeTime(tP0); return; }
            long tB0 = Stopwatch.GetTimestamp();

            int pz = _pz;
            int armed = Math.Min(Slots, pz);
            _batch++;
            var pick = _pick ?? (_pick = new int[16]);
            PickBatch(armed, pz, pick);
            bool dd = DarkDetail;
            long tS0 = Stopwatch.GetTimestamp();
            for (int j = 0; j < armed; j++)
            {
                int m = pick[j], x = _mpx[m], y = _mpy[m];
                if (dd && _dark[m]) { SubPos(m, _sub[m], ref x, ref y); _sub[m] = (_sub[m] + 1) % 3; }
                SetPos(j, x, y);
            }
            long tW0 = Stopwatch.GetTimestamp(); _tPick += tS0 - tB0; _tSetPos += tW0 - tS0;
            int waitMs = EffectiveSleepMs;
            Wait(waitMs);
            long tR0 = Stopwatch.GetTimestamp(); _tWait += tR0 - tW0;
            var got = _got ?? (_got = new int[16 * 4]);    // r, g, b, ok per slot
            bool sus = false;
            for (int k = 0; k < armed; k++)
            {
                int rr, gg, bb, lag;
                got[k * 4 + 3] = ReadPix(k, out rr, out gg, out bb, out lag) == 0 ? 1 : 0;
                if (got[k * 4 + 3] == 0) continue;
                if (lag < _lagMin) _lagMin = lag;
                if (lag > _lagMax) _lagMax = lag;
                if (lag == 0) Interlocked.Increment(ref _winLag0); else Interlocked.Increment(ref _winLag1);
                _lagScore = lag != 0 ? Math.Min(64, _lagScore + 1) : Math.Max(0, _lagScore - 1);
                if (!GameMode && _lagScore >= 48) { GameMode = true; ResetBars("game mode started (new source)"); }
                else if (GameMode && _lagScore <= 16) GameMode = false;
                got[k * 4] = rr; got[k * 4 + 1] = gg; got[k * 4 + 2] = bb;
                if (Suspicious(pick[k], k, rr, gg, bb)) sus = true;
                NoteStill(pick[k], rr, gg, bb);
            }
            // Re-read (field test: filter the early reads out instead of smoothing them): a read that jumps away
            // from this point's last value, or matches what this slot read at its previous point, is read
            // once more WITHOUT moving after topping the wait up to the TV value. That read cannot be early.
            // Same as the first -> a real change (confirmed jump); different -> the first was early and is
            // dropped. Costs (TV - wait) ms only on batches with a jump; on a cut every point is late by that.
            long tRe0 = Stopwatch.GetTimestamp(); _tRead += tRe0 - tR0;
            int safe = SafeMs;
            // game mode: no re-read (each one waited up to 40 ms and ate the gain of the shorter wait); there
            // a lone jump is held and its point re-measured in the next batch instead (GameLoneJump)
            if (sus) _tSus++;
            if (sus && ReRead && !GameMode && waitMs < safe)
            {
                Wait(safe - waitMs);
                Interlocked.Increment(ref _winReReads);
                for (int k = 0; k < armed; k++)
                {
                    if (got[k * 4 + 3] == 0) continue;
                    int rr, gg, bb, lag;
                    if (ReadPix(k, out rr, out gg, out bb, out lag) != 0) continue;
                    int d = Math.Max(Math.Abs(rr - got[k * 4]), Math.Max(Math.Abs(gg - got[k * 4 + 1]), Math.Abs(bb - got[k * 4 + 2])));
                    if (d > ReDiff10) { Interlocked.Increment(ref _winDropped); Interlocked.Increment(ref _autoDropped); }
                    else if (Suspicious(pick[k], k, got[k * 4], got[k * 4 + 1], got[k * 4 + 2])) Interlocked.Increment(ref _winConfirmed);
                    got[k * 4] = rr; got[k * 4 + 1] = gg; got[k * 4 + 2] = bb;
                }
            }
            for (int k = 0; k < armed; k++)
            {
                if (got[k * 4 + 3] == 0) continue;
                ProcessRead(k, armed, pick[k], got[k * 4], got[k * 4 + 1], got[k * 4 + 2], waitMs, dd);
            }
            Interlocked.Increment(ref _winBatches);
            if (_autoMs != waitMs) { _autoMs = waitMs; Interlocked.Exchange(ref _autoBatches, 0); Interlocked.Exchange(ref _autoDropped, 0); _autoSinceUtc = DateTime.UtcNow; }
            Interlocked.Increment(ref _autoBatches);
            long tC0 = Stopwatch.GetTimestamp(); _tReRead += tC0 - tRe0;
            // game mode: checks count only on a still picture (a moving game shows the next frame on the second
            // read, which looks early but is not): every 10th batch while still, none in motion
            if (GameMode) { double s90; if (_batch % 10 == 0 && StillShare(3, out s90) >= 0.9) StaleCheck(armed, pick, got); }
            else if (_batch % 25 == 0) StaleCheck(armed, pick, got);
            long tE = Stopwatch.GetTimestamp(); _tCheck += tE - tC0; _tBatches++;
            Interlocked.Increment(ref Cycles);
        }

        static void StaleCheck(int armed, int[] pick, int[] got)
        {
            // v33: the RAW first reading of this batch. Before, it took the point's stored value, which the
            // lone-jump hold (game mode) keeps at the OLD value: every held real jump then looked like an
            // early read at 40 ms (v32: 2 of 2 "early").
            var first = new int[armed * 3];
            for (int k = 0; k < armed; k++)
            {
                if (got[k * 4 + 3] == 0) continue;
                first[k * 3] = got[k * 4]; first[k * 3 + 1] = got[k * 4 + 1]; first[k * 3 + 2] = got[k * 4 + 2];
            }
            int ms = EffectiveSleepMs;
            Wait(ms);
            var second = new int[armed * 3];
            var diff = new int[armed];
            bool any = false;
            for (int k = 0; k < armed; k++)
            {
                int rr, gg, bb, lag;
                diff[k] = -1;
                if (ReadPix(k, out rr, out gg, out bb, out lag) != 0) continue;
                if (DarkDetail) continue;   // the first value went through the dark filter
                second[k * 3] = rr; second[k * 3 + 1] = gg; second[k * 3 + 2] = bb;
                diff[k] = Math.Max(Math.Abs(rr - first[k * 3]), Math.Max(Math.Abs(gg - first[k * 3 + 1]), Math.Abs(bb - first[k * 3 + 2])));
                if (diff[k] > StaleDiff10) any = true;
            }
            if (any) Wait(ms);
            int[] w;
            lock (_staleLock)
            {
                if (!_staleWin.TryGetValue(ms, out w)) _staleWin[ms] = w = new int[6];
                if (_accMs != ms) { _accMs = ms; _accChecks = 0; _accEarly = 0; _accUnclear = 0; _accPrev = 0; _accInform = 0; _accBad = 0; }
            }
            for (int k = 0; k < armed; k++)
            {
                int d = diff[k];
                if (d < 0) continue;
                StaleChecks++;
                if (d > StaleMaxDiff) StaleMaxDiff = d;
                bool early = false, moving = false, bad = false;   // bad: any sign of an early read
                if (d > StaleDiff10)
                {
                    StaleMismatch++;
                    // the clearest sign of an early read: the first value IS the slot's previous point
                    if (_slotPrevOld != null && Math.Max(Math.Abs(first[k * 3] - _slotPrevOld[k * 3]), Math.Max(Math.Abs(first[k * 3 + 1] - _slotPrevOld[k * 3 + 1]),
                        Math.Abs(first[k * 3 + 2] - _slotPrevOld[k * 3 + 2]))) <= 24)
                    { Interlocked.Increment(ref _winPrevMatch); PrevMatchTotal++; bad = true; lock (_staleLock) { if (_accMs == ms) _accPrev++; w[4]++; } }
                    // or a MIX: every channel of the first value lies between the previous point and the true value
                    if (_slotPrevOld != null)
                    {
                        bool mix = true;
                        for (int ch = 0; ch < 3 && mix; ch++)
                        {
                            int f = first[k * 3 + ch], a = _slotPrevOld[k * 3 + ch], t = second[k * 3 + ch];
                            mix = f >= Math.Min(a, t) - 16 && f <= Math.Max(a, t) + 16;
                        }
                        if (mix) { Interlocked.Increment(ref _winMix); bad = true; }
                    }
                    int rr, gg, bb, lag;
                    if (ReadPix(k, out rr, out gg, out bb, out lag) == 0)
                    {
                        int d3 = Math.Max(Math.Abs(rr - second[k * 3]), Math.Max(Math.Abs(gg - second[k * 3 + 1]), Math.Abs(bb - second[k * 3 + 2])));
                        if (d3 <= StaleDiff10) { early = true; StaleEarly++; } else { moving = true; StaleMoving++; }
                    }
                }
                // informative: an early read here WOULD have shown (the true value differs from the slot's
                // previous point). Only these let Auto trust a clean result in a uniform game scene.
                bool inform = _slotPrevOld != null && Math.Max(Math.Abs(second[k * 3] - _slotPrevOld[k * 3]), Math.Max(Math.Abs(second[k * 3 + 1] - _slotPrevOld[k * 3 + 1]),
                              Math.Abs(second[k * 3 + 2] - _slotPrevOld[k * 3 + 2]))) > StaleDiff10;
                lock (_staleLock)
                {
                    if (inform) { w[5]++; if (_accMs == ms) _accInform++; }
                    if (early) bad = true;
                    if (_accMs == ms && bad) _accBad++;
                    if (_accMs == ms) { _accChecks++; if (early) _accEarly++; else if (d > StaleDiff10 && !moving) _accUnclear++; }
                    w[0]++; if (early) w[1]++; if (moving) w[2]++;
                    if (d > w[3]) w[3] = d;
                }
            }
        }

        /// <summary>Latest measurements interpolated linearly round the ring onto every zone (8-bit =
        /// 10-bit >> 2). Returns the number of measured positions that have data, 0 if none yet. Render
        /// thread only (it reuses scratch buffers, so a steady-state call allocates nothing).</summary>
        public static int Snapshot(byte[] r8, byte[] g8, byte[] b8)
        {
            int n = 0;
            int zc;
            lock (_lock)
            {
                if (_mz == null) return 0;
                int pz = _pz;
                if (_snapZ == null || _snapZ.Length < pz) { _snapZ = new int[pz]; _snapV = new int[pz * 3]; }
                for (int k = 0; k < pz; k++)
                {
                    if (!_have[k]) continue;
                    _snapZ[n] = _mz[k];
                    _snapV[n * 3] = _val[k * 3]; _snapV[n * 3 + 1] = _val[k * 3 + 1]; _snapV[n * 3 + 2] = _val[k * 3 + 2];
                    n++;
                }
                zc = Math.Min(_zones, r8.Length);
            }
            if (n == 0) return 0;
            int[] zs = _snapZ, vs = _snapV;
            for (int m = 0; m < n; m++)
            {
                bool last = (m + 1 == n);
                int a = zs[m];
                int b = last ? zs[0] + zc : zs[m + 1];                   // wrap to the first measured zone
                int bm = last ? 0 : m + 1;
                int span = b - a;
                if (span <= 0) span = zc;                               // single measured position: flat ring
                int end = (n == 1) ? a + zc : b;
                for (int z = a; z < end; z++)
                {
                    double t = (double)(z - a) / span;
                    int zi = z % zc;
                    r8[zi] = To8(vs[m * 3] + (vs[bm * 3] - vs[m * 3]) * t);
                    g8[zi] = To8(vs[m * 3 + 1] + (vs[bm * 3 + 1] - vs[m * 3 + 1]) * t);
                    b8[zi] = To8(vs[m * 3 + 2] + (vs[bm * 3 + 2] - vs[m * 3 + 2]) * t);
                }
            }
            return n;
        }

        static byte To8(double v10) { int v = (int)((v10 + 0.5) / 4.0); return (byte)(v < 0 ? 0 : v > 255 ? 255 : v); }

        // ================================================================ active picture area
        //
        // MEASURED on a DRM stream (32x18 grid): unlike the video plane - which the library scales to FILL
        // the request, so a 2.39:1 film arrives stretched with no bars - the measure block sees the
        // COMPOSED picture, black bars included (2 of 18 grid rows solid 0,0,0 top and bottom). Sampling
        // the zone bands blindly would put every top/bottom zone in a bar. So the sampler finds the active
        // rectangle and maps the same zone layout affinely into it, which reproduces what the plane gives
        // for free (edges map to picture edges).
        //
        // Detection is deliberately conservative: a bar is EXACT digital black (10-bit max channel <= 6),
        // a bar must span >= 2 probe cells (6%), a change needs 2 consecutive agreeing probes (the larger bar
        // of the two wins, because subtitles inside a bar only make it look smaller), and a probe whose
        // centre is also black (fade / black frame) is discarded as uninformative.
        public static volatile bool BarsEnabled = true;        // control token ppibars
        // Active rectangle, probe stats and notes: written by the sampler under _lock, read by Describe under _lock.
        public static double ActL, ActT, ActR = 1.0, ActB = 1.0;
        public static long Probes, ProbesDiscarded, Adoptions;
        public static double LastProbeMs;
        public static string ProbeNote = "none yet";
        static DateTime _lastProbeUtc = DateTime.MinValue;
        static double _cL, _cT, _cR = 1.0, _cB = 1.0;
        static int _candCount;
        const int ProbeN = 8;
        const double ProbeDepth = 0.25;
        // Netflix HDR bars on the S90H read 0,1,13 (10-bit): a dithered blue floor, not exact black. With 6 the
        // bars counted as picture and the strip's top/bottom measured inside them. 24 (~2 %) still sits below
        // any visible picture content; dark scenes are guarded by the pair rule and the confirmations.
        const int BlackMax10 = 24;
        const int ProbeIntervalS = 12;

        /// <summary>Block top-left per zone for the current active rectangle. Caller holds _lock.</summary>
        static void Place()
        {
            for (int i = 0; i < _zones; i++)
            {
                double fx = ActL + _fx[i] * (ActR - ActL);
                double fy = ActT + _fy[i] * (ActB - ActT);
                int x, y; Clamp(fx, fy, out x, out y);
                _px[i] = x; _py[i] = y;
            }
        }

        /// <summary>A new source took over (e.g. the PS5 after a film): forget the old letterbox at once and
        /// look for a format again from scratch (first probe after 3 s, two agreeing probes).</summary>
        public static void ResetBars(string why)
        {
            lock (_lock)
            {
                if (ActL != 0 || ActT != 0 || ActR != 1.0 || ActB != 1.0) { ActL = 0; ActT = 0; ActR = 1.0; ActB = 1.0; Place(); _rebuild = true; }
                Adoptions = 0; _candCount = 0; _probeAgree = 0; _lastProbeUninformative = true;
                _lastProbeUtc = DateTime.UtcNow;
                ProbeNote = "reset: " + why;
            }
        }

        /// <summary>Pure: forget the letterbox when the sampler takes over? Yes when the plane just showed a
        /// picture without the bars, or when another app is in front than at the last take-over (Prime ->
        /// PS5 went rc=-4, rc=-1, rc=-4 with no plane picture between; only the foreground app changed).</summary>
        public static bool ShouldResetBars(bool planeFrameRecent, bool planeKeptBars, string fgBefore, string fgNow)
        {
            if (planeFrameRecent && !planeKeptBars) return true;
            if (string.IsNullOrEmpty(fgBefore) || string.IsNullOrEmpty(fgNow)) return false;
            if (fgNow.StartsWith("error", StringComparison.Ordinal) || fgNow == "timeout" || fgBefore.StartsWith("error", StringComparison.Ordinal)) return false;
            return fgBefore != fgNow;
        }

        static bool ProbeDue()
        {
            if (!BarsEnabled || !Ready) return false;
            // until a format is known, an uninformative (dark) probe is retried after 3 s, not 12 s
            // until a format is known, an uninformative (dark) probe is retried after 3 s; while the whole
            // screen is in use (no bars, e.g. after a menu) every 6 s, so a film's bars come back quickly
            bool full = ActT == 0 && ActB == 1.0 && ActL == 0 && ActR == 1.0;
            // a format confirmed three times in a row is checked only every 30 s
            double every = (Adoptions == 0 && _lastProbeUninformative) ? 3 : full ? 6 : _probeAgree >= 3 ? 30 : ProbeIntervalS;
            // game mode: a probe at the long safe wait takes ~6 s of sampler time; games rarely change format
            if (GameMode && Adoptions + Probes > 0) every = Math.Max(every, 60);
            return (DateTime.UtcNow - _lastProbeUtc).TotalSeconds >= every;
        }
        static bool _lastProbeUninformative;

        // ---- bar edges from the probe cells (pure, host-tested) ----
        // A bar is not "exactly black": Netflix HDR bars read up to ~26 (10-bit) and subtitles or a dark
        // picture sit right next to them. So a side's bar is found by its JUMP: the first cell that is
        // clearly lit (>= 120) while every cell outside it stays dark (<= 60 and <= a quarter of it).
        // A side whose outermost cell is clearly lit has no bar. Anything else is "unclear".
        // Top/bottom: an unclear side takes the other one's bar (films are centred) unless one of its own
        // cells inside that bar is clearly lit. Left/right: only when BOTH show the same clear jump with a
        // lit centre; a dark scene never crops the sides.
        const int LitCell10 = 120, DarkCell10 = 60;

        static int Jump(int[] c)
        {
            if (c[0] >= LitCell10) return 0;
            int darkMax = c[0];
            for (int k = 1; k < c.Length; k++)
            {
                // a lit cell with a dark one right after it is a subtitle or overlay inside the bar, not
                // the picture: skip it (Star Trek probe 16,13,247,10,504 made the bar 2 cells instead of 4)
                bool nextDark = k + 1 < c.Length && c[k + 1] <= DarkCell10;
                if (c[k] >= LitCell10 && nextDark) continue;
                if (c[k] >= LitCell10 && darkMax <= DarkCell10 && darkMax * 4 <= c[k]) return k;
                darkMax = Math.Max(darkMax, c[k]);
                if (darkMax > DarkCell10) return -1;
            }
            return -1;
        }

        /// <summary>cells[side][k]: brightest of the probe lines at depth cell k (outermost first), sides
        /// top, bottom, left, right. Returns which sides are known; barCells = bar width in cells.</summary>
        public static bool[] EvalBars(int[][] cells, bool centreLit, out int[] barCells)
        {
            return EvalBars(cells, centreLit, false, out barCells);
        }

        /// <summary><paramref name="strict"/> (HDMI in game mode: games have dark HUD edges, no films): top and
        /// bottom must BOTH show their own clear jump within one cell of each other; no mirroring.</summary>
        public static bool[] EvalBars(int[][] cells, bool centreLit, bool strict, out int[] barCells)
        {
            barCells = new int[4];
            var known = new bool[4];
            int[] j = new int[4];
            for (int s = 0; s < 4; s++) j[s] = Jump(cells[s]);
            // top / bottom
            for (int s = 0; s < 2; s++)
                if (j[s] >= 0) { known[s] = true; barCells[s] = j[s] < 2 ? 0 : j[s]; }
            if (strict)
            {
                bool tb = known[0] && known[1] && Math.Abs(barCells[0] - barCells[1]) <= 1;
                if (!tb && (barCells[0] > 0 || barCells[1] > 0)) { known[0] = known[1] = false; barCells[0] = barCells[1] = 0; }
            }
            else if (centreLit)
                for (int s = 0; s < 2; s++)
                {
                    int o = 1 - s;
                    if (known[s] || !known[o] || barCells[o] < 2) continue;
                    bool against = false;
                    for (int k = 0; k < barCells[o]; k++) if (cells[s][k] >= LitCell10) against = true;
                    if (!against) { known[s] = true; barCells[s] = barCells[o]; }
                }
            // left / right
            if (j[2] == 0) { known[2] = true; barCells[2] = 0; }
            if (j[3] == 0) { known[3] = true; barCells[3] = 0; }
            if (centreLit && j[2] >= 2 && j[3] >= 2 && Math.Abs(j[2] - j[3]) <= 1)
            {
                known[2] = known[3] = true;
                barCells[2] = barCells[3] = Math.Min(j[2], j[3]);
            }
            return known;
        }

        public static volatile List<object> BarHistory = new List<object>();   // last adoptions, UTC

        /// <summary>Per-cell max over the three probe lines of one side, outermost first (10-bit).</summary>
        static string CellMax(int[] mx, int side, int per)
        {
            var sb = new StringBuilder();
            for (int k = 0; k < ProbeN; k++)
            {
                int v = 0;
                for (int l = 0; l < 3; l++) v = Math.Max(v, mx[side * per + k * 3 + l]);
                sb.Append(k == 0 ? "" : ",").Append(v);
            }
            return sb.ToString();
        }

        static bool Near(double a, double b) { return Math.Abs(a - b) <= 0.035; }

        static void SetProbe(double ms, string note, bool probed, bool discarded)
        {
            lock (_lock)
            {
                LastProbeMs = ms; ProbeNote = note;
                if (probed) Probes++;
                if (discarded) ProbesDiscarded++;
            }
        }

        // A probe is ~100 positions (~1 s of reads). Done in one go it froze the strip for a second and the
        // colours then jumped (field test: "flackern"). Now it runs ONE batch per three sampler batches, so the
        // strip keeps updating at 2/3 speed for ~3 s instead of stopping.
        static double[] _probeXs, _probeYs;
        static int[] _probeMx;
        static int _probeI, _probeTick, _probeAgree;
        static Stopwatch _probeSw;

        static void ProbeBars()
        {
            if (_probeXs == null) BeginProbe();
            var xs = _probeXs; var ys = _probeYs; var mx = _probeMx;
            int n = xs.Length;
            if (!MeasureMaxBatch(xs, ys, n, mx, _probeI))
            {
                _probeXs = null;
                SetProbe(_probeSw.Elapsed.TotalMilliseconds, "aborted", false, false);
                return;
            }
            _probeI += Math.Max(1, Slots);
            if (_probeI < n) return;
            _probeXs = null;
            FinishProbe(mx, n);
        }

        static void BeginProbe()
        {
            _probeSw = Stopwatch.StartNew();
            _lastProbeUtc = DateTime.UtcNow;
            double[] along = { 0.3, 0.5, 0.7 };        // lines crossing the top/bottom probes
            double[] across = { 0.35, 0.5, 0.65 };     // lines crossing the left/right probes
            int per = ProbeN * 3;
            int n = per * 4 + 3;
            var xs = new double[n]; var ys = new double[n];
            int q = 0;
            for (int side = 0; side < 4; side++)
                for (int k = 0; k < ProbeN; k++)
                {
                    double d = (k + 0.5) * ProbeDepth / ProbeN;
                    for (int l = 0; l < 3; l++)
                    {
                        if (side == 0) { xs[q] = along[l]; ys[q] = d; }                 // top
                        else if (side == 1) { xs[q] = along[l]; ys[q] = 1.0 - d; }       // bottom
                        else if (side == 2) { xs[q] = d; ys[q] = across[l]; }            // left
                        else { xs[q] = 1.0 - d; ys[q] = across[l]; }                     // right
                        q++;
                    }
                }
            xs[q] = 0.5; ys[q] = 0.5; q++;
            xs[q] = 0.4; ys[q] = 0.4; q++;
            xs[q] = 0.6; ys[q] = 0.6; q++;
            _probeXs = xs; _probeYs = ys; _probeMx = new int[n]; _probeI = 0;
        }

        static void FinishProbe(int[] mx, int n)
        {
            var sw = _probeSw;
            int per = ProbeN * 3;
            bool centreLit = mx[n - 1] > DarkCell10 || mx[n - 2] > DarkCell10 || mx[n - 3] > DarkCell10;
            double ms = sw.Elapsed.TotalMilliseconds;
            _lastProbeUninformative = true;

            var cells = new int[4][];
            for (int side = 0; side < 4; side++)
            {
                cells[side] = new int[ProbeN];
                for (int k = 0; k < ProbeN; k++)
                    for (int l = 0; l < 3; l++) cells[side][k] = Math.Max(cells[side][k], mx[side * per + k * 3 + l]);
            }
            int[] barCells;
            bool[] known = EvalBars(cells, centreLit, GameMode, out barCells);
            double[] edge = new double[4];
            int knownSides = 0;
            for (int side = 0; side < 4; side++) if (known[side])
            {
                // the bar ends somewhere between the last dark and the first lit cell centre: put the edge at
                // the first LIT centre, so a bar never leaks into the measured band (safety margin into the picture)
                edge[side] = barCells[side] > 0 ? (barCells[side] + 0.5) * ProbeDepth / ProbeN : 0;
                knownSides++;
            }
            if (knownSides == 0) { SetProbe(ms, (centreLit ? "no clear edge" : "frame dark") + " top " + CellMax(mx, 0, per) + " bottom " + CellMax(mx, 1, per), true, true); return; }
            _lastProbeUninformative = false;
            double nT = known[0] ? edge[0] : ActT, nB = known[1] ? 1.0 - edge[1] : ActB;
            double nL = known[2] ? edge[2] : ActL, nR = known[3] ? 1.0 - edge[3] : ActR;
            if (nB - nT < 0.4 || nR - nL < 0.4) { SetProbe(ms, "discarded: active area implausible", true, true); return; }
            string note = "probe L" + nL.ToString("0.000") + " T" + nT.ToString("0.000") + " R" + nR.ToString("0.000") + " B" + nB.ToString("0.000") + " top " + CellMax(mx, 0, per) + " bottom " + CellMax(mx, 1, per);

            if (Near(nL, ActL) && Near(nT, ActT) && Near(nR, ActR) && Near(nB, ActB)) { SetProbe(ms, note, true, false); _candCount = 0; _probeAgree++; return; }
            _probeAgree = 0;
            // once a format is in use, a change needs THREE agreeing probes (one film keeps its format through
            // dark scenes); before that two are enough so the first format lands within seconds
            int need = Adoptions > 0 ? 2 : 1;
            bool agrees = _candCount > 0 && Near(nL, _cL) && Near(nT, _cT) && Near(nR, _cR) && Near(nB, _cB);
            if (agrees && _candCount < need)
            {
                SetProbe(ms, note + " (confirming " + (_candCount + 1) + "/" + (need + 1) + ")", true, false);
                _cL = Math.Max(_cL, nL); _cT = Math.Max(_cT, nT); _cR = Math.Min(_cR, nR); _cB = Math.Min(_cB, nB);
                _candCount++;
                _lastProbeUtc = DateTime.UtcNow.AddSeconds(-(ProbeIntervalS - 1));
                return;
            }
            if (agrees)
            {
                lock (_lock)
                {
                    string from = ActL.ToString("0.000") + "," + ActT.ToString("0.000") + "," + ActR.ToString("0.000") + "," + ActB.ToString("0.000");
                    ActL = Math.Max(_cL, nL); ActT = Math.Max(_cT, nT); ActR = Math.Min(_cR, nR); ActB = Math.Min(_cB, nB);
                    var h = new List<object>(BarHistory);
                    h.Add(DateTime.UtcNow.ToString("HH:mm:ss") + " " + from + " -> " + ActL.ToString("0.000") + "," + ActT.ToString("0.000") + "," +
                          ActR.ToString("0.000") + "," + ActB.ToString("0.000") + " | top cells " + CellMax(mx, 0, per) + " bottom cells " + CellMax(mx, 1, per) +
                          (centreLit ? "" : " (centre black)"));
                    if (h.Count > 10) h.RemoveAt(0);
                    BarHistory = h;
                    Place();
                    _rebuild = true;
                    Adoptions++;
                    Probes++;
                    LastProbeMs = ms; ProbeNote = note + " ADOPTED";
                }
                _candCount = 0;
            }
            else
            {
                SetProbe(ms, note, true, false);
                _cL = nL; _cT = nT; _cR = nR; _cB = nB; _candCount = 1;
                // confirm quickly instead of waiting a whole interval
                _lastProbeUtc = DateTime.UtcNow.AddSeconds(-(ProbeIntervalS - 1));
            }
        }

        /// <summary>One batch (up to Slots points from <paramref name="i"/>) of <see cref="MeasureMax"/>. Always
        /// waits the full TV value (or a longer manual one): a bar decision must not rest on early reads.</summary>
        static bool MeasureMaxBatch(double[] xs, double[] ys, int n, int[] outMax, int i)
        {
            if (Abort()) return false;
            int armed = Math.Min(Slots, n - i);
            for (int j = 0; j < armed; j++) { int x, y; Clamp(xs[i + j], ys[i + j], out x, out y); SetPos(j, x, y); }
            Wait(Math.Max(SafeMs, EffectiveSleepMs));   // bars must be read safely: full TV value (game mode: its ceiling)
            for (int k = 0; k < armed; k++)
            {
                int rr, gg, bb, lag;
                outMax[i + k] = ReadPix(k, out rr, out gg, out bb, out lag) == 0 ? Math.Max(rr, Math.Max(gg, bb)) : 1023;
            }
            return true;
        }

        /// <summary>Max channel (10-bit) at n normalised points, arm/settle/read like the rolling batches.
        /// Always waits the TV-reported SleepMs (a probe must not be fooled by a stale slot).</summary>
        static bool MeasureMax(double[] xs, double[] ys, int n, int[] outMax)
        {
            int slots = Slots;
            for (int i = 0; i < n; i += slots)
            {
                if (Abort()) return false;
                int armed = Math.Min(slots, n - i);
                for (int j = 0; j < armed; j++)
                {
                    int x, y; Clamp(xs[i + j], ys[i + j], out x, out y);
                    SetPos(j, x, y);
                }
                Wait(SleepMs);
                for (int k = 0; k < armed; k++)
                {
                    int rr, gg, bb, lag;
                    // a failed read must not look like a bar
                    outMax[i + k] = ReadPix(k, out rr, out gg, out bb, out lag) == 0 ? Math.Max(rr, Math.Max(gg, bb)) : 1023;
                }
            }
            return true;
        }

        /// <summary>Normalised frame position -> block top-left in measure space, clamped exactly as
        /// HyperTizen does so the block never leaves the panel.</summary>
        static void Clamp(double fx, double fy, out int x, out int y)
        {
            x = (int)(fx * FullW) - BlockW / 2;
            y = (int)(fy * FullH) - BlockH / 2;
            x = Math.Max(0, Math.Min(FullW - BlockW - 1, x));
            y = Math.Max(0, Math.Min(FullH - BlockH - 1, y));
        }

        // ================================================================ diagnostics (one-shot tasks)
        // Both read the picture only, through the same slot-guarded calls as the sampler (slots below the
        // reported count). Results go to telemetry; they change nothing on the strip.

        // ---- thumbnail: a cols x rows grid of the WHOLE picture, so a human can see the measurement is the
        // real picture and where the bars are. Control token ppigrid=1. ----
        public static int GridRequest;
        public static string[] GridRows;         // replaced as a whole, under _lock together with GridMs/GridSweeps
        public static long GridSweeps;
        public static double GridMs;

        static void GridSweep(int cols, int rows)
        {
            var sw = Stopwatch.StartNew();
            int slots = Slots;
            int total = cols * rows;
            var rgb = new int[total * 3];
            for (int i = 0; i < total; i += slots)
            {
                if (Abort()) return;
                int armed = Math.Min(slots, total - i);
                for (int j = 0; j < armed; j++)
                {
                    int c = (i + j) % cols, r = (i + j) / cols, x, y;
                    Clamp((c + 0.5) / cols, (r + 0.5) / rows, out x, out y);
                    SetPos(j, x, y);
                }
                Wait(SleepMs);
                for (int k = 0; k < armed; k++)
                {
                    int rr, gg, bb, lag;
                    if (ReadPix(k, out rr, out gg, out bb, out lag) != 0) continue;
                    int z = i + k;
                    rgb[z * 3] = rr >> 2; rgb[z * 3 + 1] = gg >> 2; rgb[z * 3 + 2] = bb >> 2;
                }
            }
            var outRows = new string[rows];
            for (int r = 0; r < rows; r++)
            {
                var sb = new StringBuilder();
                for (int c = 0; c < cols; c++)
                {
                    int z = r * cols + c;
                    for (int ch = 0; ch < 3; ch++)
                        sb.Append(Math.Min(255, Math.Max(0, rgb[z * 3 + ch])).ToString("x2"));
                }
                outRows[r] = sb.ToString();
            }
            lock (_lock) { GridRows = outRows; GridSweeps++; GridMs = sw.Elapsed.TotalMilliseconds; }
        }

        // ---- FRESHNESS test (control token pfresh=1 coarse | 2 fine) --------------------------------
        // Question: at settle time d, does a slot return the value of the position it was JUST set to, or
        // still the one before it (stale)? Method: find two positions A (darkest) and B (brightest) with
        // large contrast, then run the REAL access pattern - arm slot0=A and slot1=B, wait d, read both;
        // then swap (slot0=B, slot1=A), wait d, read both - and count reads that carry the class of the
        // position they were set to. A stale read carries the class of the PREVIOUS position, i.e. the
        // opposite one, so stale reads show up as wrong-class reads. Each step reads A and B at a long
        // settle time before and after; if they moved, the picture changed and the step is repeated.
        public static int FreshRequest;
        public static volatile List<object> FreshResults = new List<object>();   // replaced as a whole, never mutated after publishing
        public static volatile string FreshNote = "not run";
        public static long FreshRuns;
        static readonly int[] FreshDelaysCoarse = { 20, 16, 10, 5, 0, 20 };
        static readonly int[] FreshDelaysFine = { 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10 };
        // 24 iterations = 96 reads per step (~1 s). One stale read already fails a step (fresh < 99.5 %).
        const int FreshIters = 32;
        static readonly Random _jitter = new Random();
        // Live: no retries. A picture change during a step ends the sweep as void, so the strip is back on
        // the measurements at once; the next still picture tries again. (RunSweep supports retries.)
        const int FreshStepRetries = 0;

        /// <summary>Pick two stable, high-contrast measure positions (darkest A, brightest B) by reading a
        /// candidate set twice at a long settle time. Returns null on success, else the reason.</summary>
        static string PickAB(out int ax, out int ay, out int bx, out int by, out int va, out int vb)
        {
            ax = ay = bx = by = va = vb = 0;
            // candidate points: a 5x4 grid INSIDE the active picture. Never in a black bar: subtitles live
            // there and come and go, which made a whole sweep look stale (S90H, Star Trek).
            var cx = new List<double>(); var cy = new List<double>();
            double l, t, rr0, bb0;
            lock (_lock) { l = ActL; t = ActT; rr0 = ActR; bb0 = ActB; }
            foreach (double fy in new[] { 0.1, 0.37, 0.63, 0.9 })
                foreach (double fx in new[] { 0.1, 0.3, 0.5, 0.7, 0.9 })
                { cx.Add(l + fx * (rr0 - l)); cy.Add(t + fy * (bb0 - t)); }
            int nc = cx.Count;
            var v1 = new int[nc]; var v2 = new int[nc];
            for (int pass = 0; pass < 2; pass++)
            {
                var dst = pass == 0 ? v1 : v2;
                for (int i = 0; i < nc; i++)
                {
                    if (Abort()) return "aborted";
                    int x, y; Clamp(cx[i], cy[i], out x, out y);
                    SetPos(0, x, y); Wait(30);
                    int r, g, b, lag;
                    dst[i] = ReadPix(0, out r, out g, out b, out lag) == 0 ? Math.Max(r, Math.Max(g, b)) : -1;
                }
            }
            int ia = -1, ib = -1;
            for (int i = 0; i < nc; i++)
            {
                if (v1[i] < 0 || v2[i] < 0 || Math.Abs(v1[i] - v2[i]) > 40) continue;   // unstable: moving picture
                int v = (v1[i] + v2[i]) / 2;
                if (ia < 0 || v < (v1[ia] + v2[ia]) / 2) ia = i;
                if (ib < 0 || v > (v1[ib] + v2[ib]) / 2) ib = i;
            }
            if (ia < 0 || ib < 0) return "no stable candidate points";
            va = (v1[ia] + v2[ia]) / 2; vb = (v1[ib] + v2[ib]) / 2;
            if (vb - va < 150) return "insufficient contrast A=" + va + " B=" + vb + " (need >=150, 10-bit)";
            Clamp(cx[ia], cy[ia], out ax, out ay); Clamp(cx[ib], cy[ib], out bx, out by);
            return null;
        }

        /// <summary>Tri-state class of a reading against the dark reference: 0 dark (<= ref+25), 1 lit
        /// (>= ref+80), -1 ambiguous. The picture moves during a test, so B can fade; ambiguous reads are
        /// COUNTED SEPARATELY instead of being scored as stale.</summary>
        static int Cls(int v, int darkRef) { return v <= darkRef + 25 ? 0 : v >= darkRef + 80 ? 1 : -1; }

        /// <summary>One step of a sweep as the Auto logic sees it (host-testable, no native calls).</summary>
        public sealed class FreshStep
        {
            public int SettleMs;
            public bool Valid;        // references held before and after, contrast kept, not aborted
            public double FreshPct;
            public long Reads, Ambiguous;
            public int Attempts = 1;
            public bool Clean { get { return Valid && FreshPct >= 99.5 && Ambiguous * 4 <= Reads; } }
        }

        /// <summary>Runs the steps longest first and stops at the first that is valid but not clean. A step
        /// whose picture changed (invalid) is repeated up to <paramref name="retries"/> times; if it stays
        /// invalid the sweep is void. Returns the shortest clean settle time, -1 when void, -2 when even
        /// the first step read stale values. Pure, so the self-test can drive it with simulated pictures.</summary>
        public static int RunSweep(int[] delays, Func<int, FreshStep> runStep, int retries, List<FreshStep> log)
        {
            int lowest = -1;
            for (int i = 0; i < delays.Length; i++)
            {
                FreshStep st = null;
                for (int a = 0; a <= retries; a++)
                {
                    st = runStep(delays[i]);
                    if (st == null) return -1;                 // aborted
                    st.Attempts = a + 1;
                    if (st.Valid) break;
                }
                if (log != null) log.Add(st);
                if (!st.Valid) return -1;                      // picture kept changing: no verdict
                if (!st.Clean) return i == 0 ? -2 : lowest;
                lowest = delays[i];
            }
            return lowest;
        }

        /// <summary>Reads A and B at a long settle time and checks they still show their reference levels.</summary>
        static bool RefsHold(int ax, int ay, int bx, int by, int va, int vb)
        {
            int tol = Math.Max(25, (vb - va) / 6);
            for (int rep = 0; rep < 2; rep++)
            {
                if (Abort()) return false;
                SetPos(0, ax, ay);
                if (Slots > 1) SetPos(1, bx, by);
                Wait(SafeMs + 10);
                int r, g, b, lag;
                if (ReadPix(0, out r, out g, out b, out lag) != 0 || Math.Abs(Math.Max(r, Math.Max(g, b)) - va) > tol) return false;
                if (Slots > 1)
                {
                    if (ReadPix(1, out r, out g, out b, out lag) != 0 || Math.Abs(Math.Max(r, Math.Max(g, b)) - vb) > tol) return false;
                }
                else
                {
                    SetPos(0, bx, by); Wait(SafeMs + 10);
                    if (ReadPix(0, out r, out g, out b, out lag) != 0 || Math.Abs(Math.Max(r, Math.Max(g, b)) - vb) > tol) return false;
                }
            }
            return true;
        }

        static void FreshnessTest(int mode)
        {
            int c = FreshCenter;
            int[] delays = mode == 2 || mode == 4 ? FreshDelaysFine
                         : mode == 3 ? new[] { c + 2, c + 1, c }      // short re-check round the value in use
                         : FreshDelaysCoarse;
            var res = new List<object>();
            Interlocked.Increment(ref FreshRuns);
            int ax, ay, bx, by, va, vb;
            string why = mode == 4 ? FixedAB(out ax, out ay, out bx, out by, out va, out vb)
                                   : PickAB(out ax, out ay, out bx, out by, out va, out vb);
            if (why != null) { FreshNote = why; FreshResults = res; if (mode >= 2) PublishSweep(-1, mode); return; }
            int used = Math.Min(2, Slots);     // slots 0 and 1 only, and only if the TV reported them
            var sw0 = Stopwatch.StartNew();
            var rate = new Dictionary<int, double>();
            Func<int, FreshStep> step = d =>
            {
                FreshNote = "testing " + d + " ms";
                bool refsBefore = RefsHold(ax, ay, bx, by, va, vb);
                long reads = 0, ok = 0, bad = 0, failed = 0, amb = 0;
                long sumDark = 0, nDark = 0, sumBright = 0, nBright = 0;
                long tSet = 0, tRead = 0, tWaitOver = 0, nSet = 0, nRd = 0;
                var sw = Stopwatch.StartNew();
                bool aborted = Abort();
                for (int it = 0; it < FreshIters && !aborted && refsBefore; it++)
                {
                    for (int phase = 0; phase < 2; phase++)
                    {
                        if (Abort()) { aborted = true; break; }
                        // A random pause before each move: the sampler only refreshes once per panel frame,
                        // and a loop with a fixed period can lock onto a lucky phase of it. That is how the
                        // first test passed 13 ms on the S90H while normal running read 16 % old values.
                        Wait(_jitter.Next(0, 18));
                        // phase 0: slot0=A slot1=B ; phase 1: slot0=B slot1=A
                        long q0 = Stopwatch.GetTimestamp();
                        SetPos(0, phase == 0 ? ax : bx, phase == 0 ? ay : by);
                        if (used > 1) SetPos(1, phase == 0 ? bx : ax, phase == 0 ? by : ay);
                        long q1 = Stopwatch.GetTimestamp(); tSet += q1 - q0; nSet += used;
                        Wait(d);
                        long q2 = Stopwatch.GetTimestamp(); tWaitOver += (q2 - q1) - (long)d * Stopwatch.Frequency / 1000;
                        for (int s2 = 0; s2 < used; s2++)
                        {
                            int r, g, b, lag;
                            long q3 = Stopwatch.GetTimestamp();
                            int rrc = ReadPix(s2, out r, out g, out b, out lag);
                            tRead += Stopwatch.GetTimestamp() - q3; nRd++;
                            if (rrc != 0) { failed++; continue; }
                            reads++;
                            int v = Math.Max(r, Math.Max(g, b));
                            bool expectDark = (phase == 0) == (s2 == 0);
                            if (expectDark) { sumDark += v; nDark++; } else { sumBright += v; nBright++; }
                            int cls = Cls(v, va);
                            if (cls < 0) amb++;
                            else if ((cls == 0) == expectDark) ok++; else bad++;
                        }
                    }
                }
                if (aborted) return null;
                rate[d] = sw.Elapsed.TotalSeconds > 0 ? (reads + failed) / sw.Elapsed.TotalSeconds : 0;
                bool refsAfter = refsBefore && RefsHold(ax, ay, bx, by, va, vb);
                bool contrast = nDark > 0 && nBright > 0 && (sumBright / (double)nBright) - (sumDark / (double)nDark) >= 150;
                var fs = new FreshStep
                {
                    SettleMs = d, Valid = refsBefore && refsAfter && contrast && !aborted,
                    FreshPct = ok + bad > 0 ? Math.Round(100.0 * ok / (ok + bad), 1) : 0.0, Reads = reads, Ambiguous = amb
                };
                res.Add(new Dictionary<string, object>
                {
                    { "settle_ms", (long)d },
                    { "reads", reads },
                    { "read_failures", failed },
                    { "samples_per_s", sw.Elapsed.TotalSeconds > 0 ? Math.Round((reads + failed) / sw.Elapsed.TotalSeconds, 1) : 0.0 },
                    { "fresh_pct", fs.FreshPct },
                    { "ambiguous_reads", amb },
                    { "mean_read_when_set_dark", nDark > 0 ? Math.Round(sumDark / (double)nDark, 0) : 0.0 },
                    { "mean_read_when_set_bright", nBright > 0 ? Math.Round(sumBright / (double)nBright, 0) : 0.0 },
                    { "refs_before", refsBefore }, { "refs_after", refsAfter },
                    { "valid", fs.Valid },
                    { "setpos_ms_per_call", nSet > 0 ? Math.Round(tSet * 1000.0 / Stopwatch.Frequency / nSet, 2) : 0.0 },
                    { "read_ms_per_call", nRd > 0 ? Math.Round(tRead * 1000.0 / Stopwatch.Frequency / nRd, 2) : 0.0 },
                    { "wait_overshoot_ms", nRd > 0 ? Math.Round(tWaitOver * 1000.0 / Stopwatch.Frequency / Math.Max(1, nSet / Math.Max(1, used)), 2) : 0.0 },
                    { "game_mode", GameMode },
                });
                return fs;
            };
            int lowest;
            lowest = RunSweep(delays, step, mode == 4 ? 1 : FreshStepRetries, null);
            double rl; SweepRate = lowest > 0 && rate.TryGetValue(lowest, out rl) ? rl : 0;
            FreshNote = "A=(" + ax + "," + ay + ")~" + va + " B=(" + bx + "," + by + ")~" + vb + " iters=" + FreshIters +
                        " result=" + lowest + " took=" + sw0.Elapsed.TotalSeconds.ToString("0.0") + "s";
            FreshResults = res;
            if (mode >= 2) PublishSweep(lowest, mode);
        }

        // ---- result of a full sweep (20 ms down to 10 ms), read by the Auto Measure Wait logic ----
        /// <summary>Shortest settle time for which it and every longer one in the sweep were clean.
        /// -1 = the sweep says nothing (scene changed at 20 ms); -2 = 20 ms itself was stale.</summary>
        public static volatile int SweepLowestClean = -1;
        public static int SweepSeq;

        /// <summary>Settle time in use for a mode-3 re-check (FreshRequest = 3 checks it, +1 and +2).</summary>
        public static volatile int FreshCenter = 17;
        public static volatile int SweepMode;

        public static volatile string FixedNote = "";
        public static double SweepRate;

        /// <summary>Mode 4: the settings app shows black on the left half and white on the right half.
        /// Checks the sampler really sees that picture (the app is drawn as graphics, not video; whether
        /// the TV's measure block includes graphics is exactly what this finds out).</summary>
        static string FixedAB(out int ax, out int ay, out int bx, out int by, out int va, out int vb)
        {
            Clamp(0.25, 0.5, out ax, out ay); Clamp(0.75, 0.5, out bx, out by);
            va = vb = 0;
            int sa = 0, sb = 0;
            for (int rep = 0; rep < 3; rep++)
            {
                if (Abort()) return "aborted";
                SetPos(0, ax, ay); Wait(SafeMs + 10);
                int r, g, b, lag;
                if (ReadPix(0, out r, out g, out b, out lag) != 0) return "read failed";
                sa += Math.Max(r, Math.Max(g, b));
                SetPos(0, bx, by); Wait(SafeMs + 10);
                if (ReadPix(0, out r, out g, out b, out lag) != 0) return "read failed";
                sb += Math.Max(r, Math.Max(g, b));
            }
            va = sa / 3; vb = sb / 3;
            FixedNote = "black=" + va + " white=" + vb;
            if (vb - va < 150) return "not visible: the sampler reads black=" + va + " white=" + vb + " on the test picture";
            return null;
        }

        static void PublishSweep(int lowest, int mode)
        {
            SweepLowestClean = lowest;
            SweepMode = mode;
            Interlocked.Increment(ref SweepSeq);
        }

        /// <summary>"13ms: checks 120 early 3 moving 1 max 210" per wait used in this stats window; resets.</summary>
        static string SpikeList() { lock (_lock) return _spikes.Count == 0 ? "none" : string.Join("; ", _spikes); }

        static string StaleWindow()
        {
            Dictionary<int, int[]> w;
            lock (_staleLock) { w = _staleWin; _staleWin = new Dictionary<int, int[]>(); }
            var parts = new List<string>();
            foreach (var kv in w)
                parts.Add(kv.Key + "ms: checks " + kv.Value[0] + " early " + kv.Value[1] + " moving " + kv.Value[2] + " max " + kv.Value[3] +
                          " prev-point " + kv.Value[4] + " informative " + kv.Value[5]);
            return parts.Count == 0 ? "none" : string.Join("; ", parts);
        }

        // ================================================================ telemetry
        /// <summary>Telemetry block. Called from the render thread only (it advances the rate window).</summary>
        public static Dictionary<string, object> Describe()
        {
            DateTime now = DateTime.UtcNow;
            double win = (now - _winT0).TotalSeconds;
            long samples, cycles;
            lock (_lock) { samples = Samples; }
            cycles = Interlocked.Read(ref Cycles);
            long ds = samples - _winSamples0, dc = cycles - _winCycles0;
            _winSamples0 = samples; _winCycles0 = cycles; _winT0 = now;
            double sps = win > 0 ? ds / win : 0.0;
            int pz = _pz;
            int lagMin = _lagMin, lagMax = _lagMax;
            var d = new Dictionary<string, object>
            {
                { "ready", Ready },
                { "api_family", ApiFamily },
                { "symbols", SymbolReport },
                { "init_error", InitError ?? "" },
                { "sampler_running", Running },
                { "thread_errors", Interlocked.Read(ref ThreadErrors) },
                { "thread_last_error", LastError },
                { "cond_rc", (long)CondRc },
                { "cond_slots", (long)Slots },
                { "cond_block", BlockW + "x" + BlockH },
                { "cond_sleep_ms", (long)SleepMsReported },
                { "cond_full", FullW + "x" + FullH },
                { "cond_extra", CondExtra6 + "," + CondExtra7 },
                { "thread_sleep1_ms", Math.Round(Sleep1Ms, 2) },
                { "settle_used_ms", (long)EffectiveSleepMs },
                { "focus_motion", FocusMotion },
                { "dark_detail", DarkDetail },
                { "dark_points", DarkCount() },
                { "focus_picks", FocusPicks },
                { "stale_checks", StaleChecks },
                { "stale_mismatch", StaleMismatch },
                { "stale_max_diff", StaleMaxDiff },
                { "stale_early", StaleEarly },
                { "stale_moving", StaleMoving },
                { "stale_window", StaleWindow() },
                { "batch_time", BatchTime() },
                { "spikes_total", SpikesTotal },
                { "lone_jumps_damped", LoneJumpsDamped },
                { "lone_jumps_confirmed", LoneJumpsConfirmed },
                { "lone_jumps_reverted", LoneJumpsReverted },
                { "lone_jumps_game", "confirmed " + GameConfirmed + " reverted " + GameReverted },
                { "motion_check", MotionWindow() },
                { "lone_jumps_streaming", "confirmed " + StreamConfirmed + " reverted " + StreamReverted },
                { "spikes_last", SpikeList() },
                { "reread", ReReadWindow() },
                { "pz", (long)pz },
                { "samples_total", samples },
                { "samples_per_s_window", Math.Round(sps, 1) },
                { "cycles_per_s_window", Math.Round(win > 0 ? dc / win : 0.0, 1) },
                { "per_zone_refresh_hz", Math.Round(pz > 0 ? sps / pz : 0.0, 2) },
                { "last_pos_rc", (long)LastPosRc },
                { "last_pix_rc", (long)LastPixRc },
                { "pos_fail", Interlocked.Read(ref PosFails) },
                { "pix_fail", Interlocked.Read(ref PixFails) },
                { "pix_invalid", Interlocked.Read(ref PixInvalid) },
                { "lowInputLagOnOff_seen", (lagMin == int.MaxValue ? "none" : lagMin + ".." + lagMax) },
                { "bars_enabled", BarsEnabled },
                { "fresh_note", FreshNote },
            };
            List<object> fr = FreshResults;
            if (fr != null && fr.Count > 0) d["fresh_test"] = fr;
            lock (_lock)
            {
                d["active_rect_LTRB"] = ActL.ToString("0.000") + "," + ActT.ToString("0.000") + "," + ActR.ToString("0.000") + "," + ActB.ToString("0.000");
                d["bar_probes"] = Probes;
                d["bar_probes_discarded"] = ProbesDiscarded;
                d["bar_adoptions"] = Adoptions;
                d["bar_history"] = BarHistory;
                d["bar_probe_ms"] = LastProbeMs;
                d["bar_probe_note"] = ProbeNote;
                if (GridRows != null)
                {
                    d["grid_32x18_hex"] = new List<object>(GridRows);
                    d["grid_ms"] = GridMs;
                    d["grid_sweeps"] = GridSweeps;
                }
                if (_mz != null && _pz > 0)
                {
                    var sample = new List<object>();
                    for (int s = 0; s < 6; s++)
                    {
                        int k = (int)((long)s * _pz / 6);
                        Zone zn = _geomLayout.Zones[_mz[k]];
                        sample.Add("m" + k + "(z" + _mz[k] + " " + zn.Edge + "[" + zn.Slot + "])=" +
                                   _val[k * 3] + "," + _val[k * 3 + 1] + "," + _val[k * 3 + 2] + " @" + _mpx[k] + "," + _mpy[k]);
                    }
                    d["raw10_sample"] = sample;
                }
            }
            return d;
        }
    }
}
