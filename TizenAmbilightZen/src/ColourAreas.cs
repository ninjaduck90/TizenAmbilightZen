using System;

namespace TizenAmbilight
{
    /// <summary>
    /// "Colour Areas" (Settings, per source). 0 Detailed: every zone keeps its own colour (unchanged
    /// output). 1 Grouped: neighbours with similar colours along the ring merge into one block, strong
    /// colour edges stay, and a single zone that differs from two matching neighbours takes their colour.
    /// 2 Dominant (HDMI / PS5 only): the ring is cut into blocks; each block shows its most prominent
    /// colour (the largest group of similar, saturated zones) instead of the average.
    /// Colour Blend (spatial) still softens the borders afterwards; this decides WHAT the areas are,
    /// Blend only how soft their borders look. Both keep state between frames so borders and winners
    /// do not jump when two values sit near a threshold (hysteresis). Render thread only.
    /// </summary>
    sealed class ColourAreas
    {
        const int JoinNew = 24, JoinKeep = 36;     // 8-bit max-channel distance: join / stay joined
        const int MaxBlock = 8;                    // a Grouped block never spans more zones than this
        bool[] _joined;
        int _start = -1;
        int[] _winR, _winG, _winB;
        double[] _sr, _sg, _sb;

        static int Dist(int r1, int g1, int b1, int r2, int g2, int b2)
        {
            return Math.Max(Math.Abs(r1 - r2), Math.Max(Math.Abs(g1 - g2), Math.Abs(b1 - b2)));
        }

        public void Apply(ZoneColors c, int mode)
        {
            if (c == null || c.Count < 4 || mode <= 0) return;
            if (mode == 1) Grouped(c); else Dominant(c);
        }

        void Grouped(ZoneColors c)
        {
            int n = c.Count;
            if (_joined == null || _joined.Length != n) _joined = new bool[n];
            // 1) lone outlier: both neighbours match each other, the zone matches neither
            var r = (byte[])c.R.Clone(); var g = (byte[])c.G.Clone(); var b = (byte[])c.B.Clone();
            for (int i = 0; i < n; i++)
            {
                int p = (i - 1 + n) % n, q = (i + 1) % n;
                if (Dist(r[p], g[p], b[p], r[q], g[q], b[q]) <= JoinNew &&
                    Dist(r[i], g[i], b[i], r[p], g[p], b[p]) > JoinKeep && Dist(r[i], g[i], b[i], r[q], g[q], b[q]) > JoinKeep)
                {
                    c.R[i] = (byte)((r[p] + r[q] + 1) / 2); c.G[i] = (byte)((g[p] + g[q] + 1) / 2); c.B[i] = (byte)((b[p] + b[q] + 1) / 2);
                }
            }
            // 2) blocks: walk the ring from a strong edge (or 0), join while close to the block mean
            int start = 0, best = -1, prevD = -1;
            for (int i = 0; i < n; i++)
            {
                int p = (i - 1 + n) % n;
                int d = Dist(c.R[i], c.G[i], c.B[i], c.R[p], c.G[p], c.B[p]);
                if (d > best) { best = d; start = i; }
                if (i == _start) prevD = d;
            }
            if (_start >= 0 && _start < n && prevD * 5 >= best * 4) start = _start;   // keep the walk's start: blocks stay put
            _start = start;
            var newJoin = new bool[n];   // newJoin[i]: zone i belongs to the block of zone i-1
            int bs = start, len = 1;
            double sr = c.R[start], sg = c.G[start], sb = c.B[start];
            var blockStart = new int[n]; var blockLen = new int[n];
            int nb = 0;
            for (int k = 1; k <= n; k++)
            {
                int i = (start + k) % n;
                bool close = false;
                if (k < n && len < MaxBlock)
                {
                    int lim = _joined[i] ? JoinKeep : JoinNew;
                    close = Dist(c.R[i], c.G[i], c.B[i], (int)(sr / len + 0.5), (int)(sg / len + 0.5), (int)(sb / len + 0.5)) <= lim;
                }
                if (close) { newJoin[i] = true; sr += c.R[i]; sg += c.G[i]; sb += c.B[i]; len++; continue; }
                blockStart[nb] = bs; blockLen[nb] = len; nb++;
                if (k < n) { bs = i; len = 1; sr = c.R[i]; sg = c.G[i]; sb = c.B[i]; }
            }
            _joined = newJoin;
            for (int j = 0; j < nb; j++)
            {
                if (blockLen[j] < 2) continue;
                double ar = 0, ag = 0, ab = 0;
                for (int t = 0; t < blockLen[j]; t++) { int i = (blockStart[j] + t) % n; ar += c.R[i]; ag += c.G[i]; ab += c.B[i]; }
                byte mr = (byte)(ar / blockLen[j] + 0.5), mg = (byte)(ag / blockLen[j] + 0.5), mb = (byte)(ab / blockLen[j] + 0.5);
                for (int t = 0; t < blockLen[j]; t++) { int i = (blockStart[j] + t) % n; c.R[i] = mr; c.G[i] = mg; c.B[i] = mb; }
            }
        }

        void Dominant(ZoneColors c)
        {
            int n = c.Count;
            int blocks = Math.Max(4, n / 5);                 // ~5 zones per block
            if (_winR == null || _winR.Length != blocks)
            {
                _winR = new int[blocks]; _winG = new int[blocks]; _winB = new int[blocks];
                for (int j = 0; j < blocks; j++) _winR[j] = -1;
            }
            if (_sr == null || _sr.Length < n) { _sr = new double[n]; _sg = new double[n]; _sb = new double[n]; }
            for (int j = 0; j < blocks; j++)
            {
                int a = j * n / blocks, e = (j + 1) * n / blocks;
                // weight of each zone's colour group: sum over similar zones of (chroma + brightness/2)
                double bestW = -1, prevW = -1; int bestI = a, prevI = -1;
                for (int i = a; i < e; i++)
                {
                    double w = 0;
                    for (int t = a; t < e; t++)
                        if (Dist(c.R[i], c.G[i], c.B[i], c.R[t], c.G[t], c.B[t]) <= 40)
                        {
                            int mx = Math.Max(c.R[t], Math.Max(c.G[t], c.B[t])), mn = Math.Min(c.R[t], Math.Min(c.G[t], c.B[t]));
                            w += (mx - mn) + mx * 0.5 + 1;
                        }
                    if (w > bestW) { bestW = w; bestI = i; }
                    if (_winR[j] >= 0)
                    {
                        int dp = Dist(c.R[i], c.G[i], c.B[i], _winR[j], _winG[j], _winB[j]);
                        if (dp <= 40 && w > prevW) { prevW = w; prevI = i; }
                    }
                }
                int pick = prevI >= 0 && prevW >= bestW * 0.8 ? prevI : bestI;   // hysteresis: keep last winner
                double ar = 0, ag = 0, ab = 0; int cnt = 0;
                for (int t = a; t < e; t++)
                    if (Dist(c.R[pick], c.G[pick], c.B[pick], c.R[t], c.G[t], c.B[t]) <= 40) { ar += c.R[t]; ag += c.G[t]; ab += c.B[t]; cnt++; }
                byte mr = (byte)(ar / cnt + 0.5), mg = (byte)(ag / cnt + 0.5), mb = (byte)(ab / cnt + 0.5);
                _winR[j] = mr; _winG[j] = mg; _winB[j] = mb;
                for (int t = a; t < e; t++) { c.R[t] = mr; c.G[t] = mg; c.B[t] = mb; }
            }
        }
    }
}
