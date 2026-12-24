using System;
using System.IO;

namespace TizenAmbilight
{
    static partial class Ambilight
    {
        // ================================================================ Auto Measure Wait
        //
        // Measure Wait = 0 in the settings app ("Auto"). The sampler starts with the settle time the TV
        // reports (20 ms on the S90H) and never goes above it. While the picture stands still (paused, or a
        // still scene) and the sampler has run for 60 s, a read-only freshness sweep (20, 19 ... 10 ms)
        // finds the shortest time for which it and every longer one read only fresh values. Two sweeps must
        // agree within 1 ms; the longer of the two is used, with no fixed reserve (field test: a flat 2 ms is too
        // blunt). Afterwards a short re-check (value +2, +1, value; ~9 s) runs on a still picture at most
        // every 10 min: a stale value with a clean +1 raises by 1 ms, anything less clear raises by 2 ms.
        // A stale TV value itself drops back to the TV value. Stored per firmware; an update tests again.
        // While running, the sampler's stale check (a point read again without moving, a third time on a
        // mismatch) counts early reads at the wait in use: >= 1 % (and >= 3) -> +1 ms, >= 5 % or mostly
        // unclear -> +2 ms. A raised value is stored and never lowered again (no swinging).
        //
        // Stale reads can only be told apart from motion on a still picture, so there is no check while the
        // picture moves. A sweep stops the measurements for the strip (~35 s, re-check ~9 s); because it
        // only starts on a picture that stands still, the strip has nothing to follow meanwhile.

        const string SettleFile = "settle-auto.txt";
        const int SettleMinMs = 12;
        static bool _settleLoaded;
        static bool _settleKeyFinal;               // loaded with the TV's firmware and platform known
        static int _settleCandidate = -1;          // first of two agreeing sweeps
        static int _settleSeqSeen;
        static DateTime _settleLastReqUtc = DateTime.MinValue;
        static volatile string SettleAutoNote = "not started";

        /// <summary>Share of zones in the last sampler frame with any channel above 40 (of 255).</summary>
        static double LitShare()
        {
            var z = _ppiRaw;
            if (z == null || z.Count == 0) return 0;
            int lit = 0;
            for (int i = 0; i < z.Count; i++) if (z.R[i] > 40 || z.G[i] > 40 || z.B[i] > 40) lit++;
            return lit / (double)z.Count;
        }

        // "v3": earlier results are thrown away (v1: points in black bars; v2: the sweep could lock onto a
        // lucky phase of the panel refresh and passed 13 ms on the S90H, which read 16 % old values in use)
        // game mode "v4": the floor 40 that v23 stored came from noise in its rate check, thrown away
        // game mode "v7": table with the real point changes (v32); v6 discarded (its A/B test passed 30 ms, which
        // read old values of other points in normal running)
        // game mode "v8": only the model value (or the motion check raising it) sets the wait; everything the
        // older game-mode freshness tables stored is discarded
        // game mode "v9": test builds before the release raised 34 -> 35 ms by chance (motion check at 3 in 2000)
        // and could store a streaming test result in the game file; those values are discarded
        static string SettleKey() { return (_settleMode == "game" ? "v9|" : "v3|") + (_firmware ?? "") + "|" + (_platform ?? "") + "|" + _settleMode; }

        // one value per way the sampler took over (a PS5 game must not raise the value Netflix uses)
        static string _settleMode = "drm";
        static int _settleFloor = -1;
        static string SettlePath() { return Path.Combine(LinkDir, _settleMode == "drm" ? SettleFile : "settle-auto-" + _settleMode + ".txt"); }

        static void SettleLoad()
        {
            _settleLoaded = true;
            _settleKeyFinal = _tvInfoKnown;
            try
            {
                string p = SettlePath();
                if (!File.Exists(p)) { SettleAutoNote = "untested: TV value until two sweeps agree"; return; }
                string[] lines = File.ReadAllLines(p);
                if (lines.Length < 2 || lines[0] != SettleKey())
                {
                    SettleAutoNote = "firmware changed: testing again";
                    return;
                }
                int ms;
                int fl;
                _settleFloor = lines.Length >= 3 && int.TryParse(lines[2], out fl) ? fl : -1;
                if (int.TryParse(lines[1], out ms) && ms >= SettleMinMs)
                {
                    PpiCapture.AutoSettleMs = ms;
                    SettleAutoNote = "stored: " + ms + " ms";
                }
                else SettleAutoNote = "untested: TV value until two sweeps agree";
            }
            catch (Exception e) { SettleAutoNote = "load failed: " + e.Message; }
        }

        /// <summary>Stores a found value. "Nothing shorter than the TV value" is never stored: it is tried
        /// again later, so one bad test cannot pin a TV to its slow value for good.</summary>
        static void SettleSave(int ms)
        {
            if (!_tvInfoKnown && StoredForOtherKey()) return;   // the TV has not said who it is: keep the stored value
            if (ms <= 0) { try { File.Delete(SettlePath()); } catch { } return; }
            try { File.WriteAllLines(SettlePath(), new[] { SettleKey(), ms.ToString(), _settleFloor.ToString() }); }
            catch (Exception e) { L("settle-auto: save failed: " + e.Message); }
        }

        static bool StoredForOtherKey()
        {
            try
            {
                if (!File.Exists(SettlePath())) return false;
                string[] lines = File.ReadAllLines(SettlePath());
                return lines.Length > 0 && lines[0] != SettleKey();
            }
            catch { return true; }
        }

        /// <summary>The TV named its firmware and model only after the value was loaded: load it again under the
        /// right key. A longer wait found in the meantime is kept, as raised values never go down.</summary>
        static void SettleReload()
        {
            int found = PpiCapture.AutoSettleMs;
            PpiCapture.AutoSettleMs = -1;
            SettleLoad();
            if (found > PpiCapture.AutoSettleMs)
            {
                PpiCapture.AutoSettleMs = found; SettleSave(found);
                SettleAutoNote = "kept: " + found + " ms";
            }
            L("settle-auto: TV info arrived late, value loaded again: " + SettleAutoNote);
        }

        /// <summary>Render thread, sampler path only. Starts sweeps and turns their results into the value.</summary>
        static void SettleAutoStep(Config cfg, Stats st, DateTime ppiSince)
        {
            if (cfg.PpiSettleMs >= 0 && !PpiCapture.GameMode) { SettleAutoNote = "Measure Wait set by hand to " + cfg.PpiSettleMs + " ms: Auto is off"; return; }
            if (!PpiCapture.Ready) return;
            if (PpiCapture.SweepMode == 4 && System.Threading.Volatile.Read(ref PpiCapture.SweepSeq) != _settleSeqSeen)
                return;                                                       // a settings-app test result: SettleUiStep takes it
            DateTime now = DateTime.UtcNow;
            string mode = PpiCapture.GameMode ? "game" : PpiEngageMode;
            if (mode != _settleMode)
            {
                _settleMode = mode; _settleLoaded = false; _settleCandidate = -1; _settleFloor = -1;
                PpiCapture.AutoSettleMs = -1;
                int dm, dc, de, du; long db, dd;
                PpiCapture.TakeStaleStats(0, out dm, out dc, out de, out du);   // counts from the other mode
                PpiCapture.TakeDropStats(0, out dm, out db, out dd);
                PpiCapture.ResetMotion();
            }
            if (!_settleLoaded)
            {
                if (!_tvInfoKnown && (now - ppiSince).TotalSeconds < 30) return;   // TV info pending
                SettleLoad();
            }
            else if (!_settleKeyFinal && _tvInfoKnown) SettleReload();
            int tv = PpiCapture.SafeMs;      // ceiling: the TV value, in game mode the game-mode ceiling
            if (tv <= SettleMinMs) { SettleAutoNote = "TV value " + tv + " ms is already short"; return; }

            // Both running checks only count on a still picture: on a moving picture (a 30 fps game) the
            // second read without moving can show the NEXT frame, which looks like an early read but is not.
            bool stillNow = st.ContentUnchanged > 10 && (now - st.LastContentChangeUtc).TotalSeconds >= 3;
            // Game Mode uses the safe 40 ms unless a wait was proven on this model (S90H + PS5: 34 ms with no early
            // reads, 60 Hz video, docs/findings-s90h.md). The motion check then raises it +1 ms on errors, +2 ms when
            // clearly wrong, and a raised value is stored and kept. Set by hand in the settings app ("Game Mode
            // Measure Wait"), the hand value is used as it is.
            if (PpiCapture.GameMode)
            {
                if (PpiCapture.GameManualMs > 0) { SettleAutoNote = "game mode: " + PpiCapture.GameManualMs + " ms set by hand (Game Mode Measure Wait)"; return; }
                int known = PpiCapture.ModelGameWaitMs(_modelName);
                if (PpiCapture.AutoSettleMs <= 0 && known > 0)
                {
                    PpiCapture.AutoSettleMs = known;
                    SettleAutoNote = "game mode: " + known + " ms, measured on this model (" + _modelName + ")";
                }
                if (PpiCapture.AutoSettleMs <= 0) SettleAutoNote = "game mode: safe " + PpiCapture.GameMaxMs + " ms (not measured on this model)";
                else GameMotionStep();
                return;
            }
            // (v21 bug: this reset also ran in game mode, every frame, so the search never got its 100 checks)
            if (!stillNow)
            {
                int xm, xc, xe, xu; long xb, xd;
                PpiCapture.TakeStaleStats(0, out xm, out xc, out xe, out xu);
                PpiCapture.TakeDropStats(0, out xm, out xb, out xd);
            }

            // running check (field test: +1 ms on errors, +2 ms when in doubt, never above the TV value, and no
            // lowering afterwards so it cannot swing): every ~200 stale checks at the wait in use
            int sMs, sChecks, sEarly, sUnclear;
            if (PpiCapture.TakeStaleStats(200, out sMs, out sChecks, out sEarly, out sUnclear) && sMs == PpiCapture.EffectiveSleepMs && sMs < tv)
            {
                int step = PpiCapture.StaleStep(sChecks, sEarly, sUnclear);
                if (step > 0)
                {
                    // stored even when it reaches the TV value: a value with proven early reads is not
                    // lowered again by a later sweep (sweeps only raise once a value is stored)
                    int up = Math.Min(tv, sMs + step);
                    PpiCapture.AutoSettleMs = up; SettleSave(up);
                    _settleCandidate = -1;
                    _settleLastReqUtc = now;      // no sweep right after a raise
                    SettleAutoNote = "running check: " + sEarly + " early reads of " + sChecks + " at " + sMs + " ms: +" + step + " ms -> " + up + " ms";
                    L("settle-auto: " + SettleAutoNote);
                }
            }

            // rate check: with re-reads an early read costs time instead of a wrong colour. Raise by 1 ms
            // when that time is larger than the 1 ms (most correct reads per second); never lowers.
            int rMs; long rB, rD;
            if (PpiCapture.TakeDropStats(3000, out rMs, out rB, out rD) && rMs == PpiCapture.EffectiveSleepMs && rMs < tv &&
                PpiCapture.ReRead && PpiCapture.RaiseForRate(rMs, tv, rB, rD))
            {
                int up = Math.Min(tv, rMs + 1);
                PpiCapture.AutoSettleMs = up; SettleSave(up);
                _settleLastReqUtc = now;
                SettleAutoNote = "rate check: " + rD + " early reads in " + rB + " batches at " + rMs + " ms: +1 ms -> " + up + " ms";
                L("settle-auto: " + SettleAutoNote);
            }

            // consume a finished sweep
            int seq = System.Threading.Volatile.Read(ref PpiCapture.SweepSeq);
            if (seq != _settleSeqSeen)
            {
                _settleSeqSeen = seq;
                int lowest = PpiCapture.SweepLowestClean;
                int cur = PpiCapture.AutoSettleMs;
                bool recheck = PpiCapture.SweepMode == 3;
                if (lowest == -1) SettleAutoNote = "test void (picture changed), keeping " + (cur > 0 ? cur + " ms" : "TV value");
                else if (recheck && cur > 0)
                {
                    int c = PpiCapture.FreshCenter;
                    int step = lowest == c ? 0 : lowest == c + 1 ? 1 : 2;       // -2 (all stale) = doubt = +2
                    if (step == 0) SettleAutoNote = "re-check ok, using " + cur + " ms";
                    else
                    {
                        int up = Math.Min(tv, cur + step);
                        PpiCapture.AutoSettleMs = up; SettleSave(up);     // kept, so no later sweep lowers it
                        SettleAutoNote = "re-check found stale values at " + cur + " ms: +" + step + " ms -> " + Math.Min(up, tv) + " ms";
                        L("settle-auto: " + SettleAutoNote);
                    }
                }
                else if (lowest == -2)
                {
                    PpiCapture.AutoSettleMs = -1; _settleCandidate = -1; SettleSave(-1);
                    _settleLastReqUtc = now.AddMinutes(30);   // try again much later
                    SettleAutoNote = "even " + tv + " ms read stale values: TV value for now";
                    L("settle-auto: stale at the TV value, staying on the TV value");
                }
                else if (!recheck)
                {
                    int target = Math.Max(SettleMinMs, Math.Min(tv, lowest));
                    if (target >= tv) target = tv;
                    if (cur > 0 && target > cur)
                    {
                        PpiCapture.AutoSettleMs = target; SettleSave(target);
                        SettleAutoNote = "sweep worse: raised to " + target + " ms";
                        L("settle-auto: " + SettleAutoNote);
                    }
                    else if (cur > 0) SettleAutoNote = "sweep ok (clean down to " + lowest + " ms), using " + cur + " ms";
                    else if (_settleCandidate > 0 && Math.Abs(_settleCandidate - target) <= 1)
                    {
                        int use = Math.Max(_settleCandidate, target);
                        _settleCandidate = -1;
                        if (use < tv) { PpiCapture.AutoSettleMs = use; SettleSave(use); }
                        SettleAutoNote = "two sweeps agree: using " + use + " ms";
                        L("settle-auto: " + SettleAutoNote);
                    }
                    else
                    {
                        _settleCandidate = target;
                        SettleAutoNote = "first sweep: clean down to " + lowest + " ms, waiting for a second";
                    }
                }
            }

            // start a sweep: picture standing still, sampler running >= 60 s, not too often
            // "still" = the measured edge has not changed for 5 s AND enough of it is lit. A dark star field
            // while the film plays also looks unchanged; a test there froze the strip while the next scene
            // (a bright ship) came in. The test itself also gives up at the first sign of a picture change.
            bool still = st.ContentUnchanged > 10 && (now - st.LastContentChangeUtc).TotalSeconds >= 5 && LitShare() >= 0.25;
            double sinceReq = (now - _settleLastReqUtc).TotalSeconds;
            int using_ = PpiCapture.AutoSettleMs;
            double every = using_ > 0 ? 600 : 60;
            if (still && (now - ppiSince).TotalSeconds > 60 && sinceReq > every && PpiCapture.FreshRequest == 0)
            {
                _settleLastReqUtc = now;
                _lastFreshUtc = now;
                if (using_ > 0) { PpiCapture.FreshCenter = using_; PpiCapture.FreshRequest = 3; }
                else PpiCapture.FreshRequest = 2;
                L("settle-auto: " + (using_ > 0 ? "re-check at " + using_ + " ms" : "freshness sweep") + " requested (picture still)");
            }
        }

        /// <summary>v32 motion check, game mode only.</summary>
        static void GameMotionStep()
        {
            // v32 motion check (game mode): reverted lone jumps whose held value was another point's previous
            // read are early reads, moving picture or not. Per 6000 reads at the wait in use: +1 / +2 ms.
            long mr, ml, mrv, me;
            if (PpiCapture.GameMode && PpiCapture.AutoSettleMs > 0 &&
                PpiCapture.TakeMotion(PpiCapture.EffectiveSleepMs, PpiCapture.MotionWindowReads, out mr, out ml, out mrv, out me))
            {
                int cur = PpiCapture.EffectiveSleepMs;
                int stepM = PpiCapture.MotionStep(mr, me);
                if (stepM > 0 && cur < PpiCapture.GameMaxMs)
                {
                    int up = Math.Min(PpiCapture.GameMaxMs, cur + stepM);
                    PpiCapture.AutoSettleMs = up; SettleSave(up);
                    SettleAutoNote = "game mode motion check: " + me + " early reads (another point's value) in " + mr + " reads at " + cur + " ms: +" + stepM + " ms -> " + up + " ms (kept)";
                    L("settle-auto: " + SettleAutoNote);
                }
                else SettleAutoNote = "game mode: " + cur + " ms, motion check clean (" + me + " early in " + mr + " reads, " + mrv + " of " + ml + " lone jumps reverted)";
            }

        }

        // ================================================================ Measure Wait test in the settings app
        // "Test Measure Wait" in the settings app shows black (left) and white (right) full screen and sends
        // the heartbeat "settletest". The service then runs the sampler on that picture (even without video)
        // and a full sweep at fixed points; the result is used at once and shown in the app.
        static int _uiTestState;          // 0 idle, 1 requested, 2 finished
        static int _uiSeqAtStart;
        static volatile string SettleUiNote = "";

        static void SettleUiStep(Config cfg, Stats st)
        {
            if (!EnsurePpi(cfg)) { SettleUiNote = "Error: hardware sampler not available on this TV"; return; }
            PpiCapture.Start();
            int seq = System.Threading.Volatile.Read(ref PpiCapture.SweepSeq);
            if (_uiTestState == 0)
            {
                _uiTestState = 1; _uiSeqAtStart = seq;
                PpiCapture.FreshRequest = 4;
                SettleUiNote = "Starting...";
                L("settle-auto: test requested by the settings app");
                return;
            }
            if (_uiTestState == 1)
            {
                if (seq == _uiSeqAtStart) { SettleUiNote = "Running: " + PpiCapture.FreshNote; return; }
                _uiTestState = 2;
                _settleSeqSeen = seq;
                // the test picture is a streaming case: its result never goes into the Game Mode value (before,
                // a test right after playing on the PS5 was stored in the game file and used in Game Mode)
                if (PpiCapture.GameMode)
                {
                    SettleUiNote = "Error: the TV is in Game Mode. Test Measure Wait is for streaming; Game Mode has its own setting.";
                    L("settle-auto: settings-app test ignored in game mode");
                    return;
                }
                if (_settleMode == "game")
                {
                    _settleMode = PpiEngageMode; _settleCandidate = -1; _settleFloor = -1;
                    PpiCapture.AutoSettleMs = -1; SettleLoad();
                }
                int lowest = PpiCapture.SweepLowestClean, tv = PpiCapture.SleepMs;
                if (lowest > 0)
                {
                    int use = Math.Max(SettleMinMs, Math.Min(tv, lowest));
                    if (use < tv) { PpiCapture.AutoSettleMs = use; SettleSave(use); }
                    else { PpiCapture.AutoSettleMs = -1; SettleSave(-1); }
                    _settleCandidate = -1;
                    SettleUiNote = "Result: " + use + " ms (" + Math.Round(PpiCapture.SweepRate) + " readings/s" +
                                   (use < tv ? ", TV value " + tv + " ms)" : ", same as the TV value)") +
                                   (cfg.PpiSettleMs >= 0 ? ". Set Measure Wait to Auto to use it." : "");
                    SettleAutoNote = "settings-app test: " + use + " ms";
                }
                else if (lowest == -2) SettleUiNote = "Result: even the TV value " + tv + " ms read old values. Staying on " + tv + " ms.";
                else SettleUiNote = "Error: " + (PpiCapture.FreshNote.StartsWith("not visible", StringComparison.Ordinal)
                                    ? "this TV's sampler cannot see the test picture (" + PpiCapture.FixedNote + "). Pause a bright film scene instead; Auto then tests by itself."
                                    : "the test was interrupted (" + PpiCapture.FreshNote + "). Try again.");
                L("settle-auto: settings-app test: " + SettleUiNote);
            }
        }

        static void SettleUiReset() { if (_uiTestState != 0) { _uiTestState = 0; } }

        /// <summary>status.json line for the settings app.</summary>
        static string SettleUiText()
        {
            if (_uiTestState != 0 || SettleUiNote.Length > 0 && _uiHeartbeat == UserSettings.HeartbeatSettle) return SettleUiNote;
            // says which value it is: the streaming one and the Game Mode one are kept apart
            return "Auto (" + (_settleMode == "game" ? "Game Mode" : "streaming") + "): " + SettleAutoNote + " (now " + PpiCapture.EffectiveSleepMs + " ms)";
        }
    }
}
