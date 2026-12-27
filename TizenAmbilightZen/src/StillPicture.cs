using System;

namespace TizenAmbilight
{
    /// <summary>
    /// How long the whole picture has been standing still ("Light Off on Still Picture"). A Samsung OLED starts
    /// its screensaver after two minutes of a still picture and gives apps no sign of it; the video plane keeps
    /// delivering the paused picture underneath, so the strip stayed lit.
    ///
    /// Every picture is compared with the one the stillness began with, not with the one before, so slow
    /// movement adds up and counts. Small differences (noise) do not. Only for the video plane: the sampler sees a
    /// few spots at the edge, and those can stand still during a game.
    /// No Tizen dependency: covered by the self-test.
    /// </summary>
    sealed class StillPicture
    {
        const int Stride = 157;        // about 3300 of the 518400 pixels
        const int Tolerance = 10;      // luma steps a sample may differ
        const int MinChanged = 3;      // samples that must differ before the picture counts as moved

        byte[] _reference;
        long _sinceMs;

        /// <summary>Forget the picture: the time starts again with the next one.</summary>
        public void Reset() { _reference = null; }

        /// <summary>Takes one picture (luma) and returns for how many ms it has been still. nowMs: a steady
        /// clock, not the time of day, which the TV corrects after it starts.</summary>
        public long Note(byte[] luma, long nowMs)
        {
            if (luma == null || luma.Length == 0) return 0;
            int n = (luma.Length - 1) / Stride + 1;
            if (_reference != null && _reference.Length == n)
            {
                int changed = 0;
                for (int i = 0, p = 0; i < n; i++, p += Stride)
                    if (Math.Abs(luma[p] - _reference[i]) > Tolerance && ++changed >= MinChanged) break;
                if (changed < MinChanged) return nowMs - _sinceMs;
            }
            else _reference = new byte[n];
            for (int i = 0, p = 0; i < n; i++, p += Stride) _reference[i] = luma[p];
            _sinceMs = nowMs;
            return 0;
        }
    }
}
