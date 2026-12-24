using System;

namespace TizenAmbilight
{
    /// <summary>
    /// Decides from the video plane's answers over time when the strip may light: when a run of rc=-4
    /// (protected video) is long enough to start the hardware sampler, and when a picture right after an
    /// app menu is held dark (Light in App Menus off).
    ///
    /// The time is passed in, and there is no Tizen dependency, so the host harness runs whole sequences.
    /// Render thread only.
    /// </summary>
    sealed class PlaneGate
    {
        /// <summary>rc=-4 answers needed before the sampler takes over ...</summary>
        public const int DrmStreakMin = 3;
        /// <summary>... and the time they must span, so a short rc=-4 between two menu states does not
        /// flash the strip. In a menu the plane is asked every 0.5 s, so a film lights after about 1 s.</summary>
        public const double DrmEnterSec = 0.5;
        /// <summary>rc=-1 for this long is an app menu. Anything shorter is a gap in the picture (a change
        /// of video or resolution).</summary>
        public const double MenuSec = 1.5;
        /// <summary>A picture right after a menu must last this long before it lights the strip: Netflix
        /// menus show previews of 1-3 s.</summary>
        public const double HoldSec = 4.0;

        const int None = int.MinValue;
        int _rc = None, _before = None;     // current answer, and the one before it
        DateTime _since, _drmSince;
        bool _armed;

        /// <summary>rc=-4 answers since the last picture or menu.</summary>
        public int DrmStreak { get; private set; }

        /// <summary>Every real answer of the plane: 0 = picture, else the error code.</summary>
        public void Note(int rc, DateTime now)
        {
            double ran = _rc == None ? 0 : (now - _since).TotalSeconds;
            if (_rc == 0 && ran >= HoldSec) _armed = false;            // the picture proved to be a video
            if (rc != _rc)
            {
                if (rc == 0)
                {
                    // After a menu, or after a film that ended a moment ago: hold. After a shorter gap the
                    // earlier state stays: a running video lights at once, a flickering preview stays dark.
                    if (_rc != -1) _armed = false;                     // a paused film (rc=-4 before) lights at once
                    else if (ran >= MenuSec || _before == -4) _armed = true;
                }
                _before = _rc; _rc = rc; _since = now; ran = 0;
            }
            if (rc == -4)
            {
                if (DrmStreak == 0) _drmSince = now;
                if (DrmStreak < 1000000) DrmStreak++;
            }
            // a short rc=-1 does not reset the streak, or a mix of rc=-4 and rc=-1 would never qualify
            else if (rc == 0 || (rc == -1 && ran >= MenuSec)) DrmStreak = 0;
        }

        /// <summary>Start counting rc=-4 again (the sampler was switched off).</summary>
        public void ResetDrm() { DrmStreak = 0; }

        public bool SamplerDue(DateTime now)
        {
            return _rc == -4 && DrmStreak >= DrmStreakMin && (now - _drmSince).TotalSeconds >= DrmEnterSec;
        }

        public bool HoldDark(DateTime now)
        {
            return _armed && _rc == 0 && (now - _since).TotalSeconds < HoldSec;
        }

        /// <summary>Longest pause before the plane is asked again while it gives no picture. Quick only
        /// for a moment after the first rc=-4, while the run is confirmed; a TV without the sampler then
        /// stays at the slow rate.</summary>
        public int MaxWaitMs(DateTime now)
        {
            return DrmStreak > 0 && (now - _drmSince).TotalSeconds < 3 * DrmEnterSec ? 100 : 500;
        }
    }
}
