using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using TizenAmbilight;
using TizenAmbilight.Settings;

namespace DecoderSelfTest
{
    /// <summary>
    /// Runs the SAME source files the TV app uses on a computer: zones, colours, packets, settings,
    /// web panel, API and MQTT. Exits non-zero if anything fails.
    /// </summary>
    static class SelfTestMain
    {
        static int _fail;
        static int _pass;

        /// <summary>Last Stop: which ends of the service are reported.</summary>
        static void LifeSignTests()
        {
            string dir = Path.Combine(Path.GetTempPath(), "amb-life-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var now = DateTime.UtcNow;
            Func<string, string, LifeSign> start = (v, boot) => new LifeSign(dir, v, boot, now.AddMinutes(-13));
            var a = start("v1", "b1");
            Check(a.LastStop == "", "last stop: none on the first start", a.LastStop);
            a.Beat(now, "ppi(auto), Game Mode", true);
            var b = start("v1", "b1");                                  // killed: nothing noted
            Check(b.LastStop.Contains("13 min after its start: ended by the TV or crashed") && b.LastStop.Contains("Game Mode") &&
                  b.LastStop.Contains("Stops so far: 1") && b.LastStop.Length <= 255, "last stop: an end without a word is reported", b.LastStop);
            b.End(LifeSign.Restart);
            var c = start("v1", "b1");
            Check(c.LastStop == b.LastStop, "last stop: Restart Service is not one, the earlier one stays", c.LastStop);
            c = start("v1", "b2");
            Check(c.LastStop == b.LastStop, "last stop: nor is a restart of the TV", c.LastStop);
            c = start("v2", "b2");
            Check(c.LastStop == b.LastStop, "last stop: nor is an update", c.LastStop);
            string why = "";
            try { WledOutput.BuildDrgbMapped(null, 2, 1, 1, 0, 0, false, 1); } catch (Exception e) { why = LifeSign.Reason(e); }
            c.End(why); c.End("later"); c.Beat(now, "x", true);
            var d = start("v2", "b3");
            Check(d.LastStop.Contains("ArgumentNullException at WledOutput.BuildDrgbMapped") && d.LastStop.Contains("Stops so far: 2") && d.LastStop.Length <= 255,
                  "last stop: an error is named, also after a restart of the TV, and the first reason counts", d.LastStop);
            File.WriteAllText(Path.Combine(dir, LifeSign.RunFile), "{ broken");
            Check(start("v2", "b3").LastStop == d.LastStop, "last stop: a damaged file does no harm", "");
            Directory.Delete(dir, true);
        }

        /// <summary>Light Off on Still Picture: when a picture counts as still.</summary>
        static void StillPictureTests()
        {
            var still = new StillPicture();
            var pic = new byte[960 * 540];
            for (int i = 0; i < pic.Length; i++) pic[i] = (byte)(16 + i % 200);
            Check(still.Note(pic, 1000) == 0 && still.Note(pic, 121000) == 120000, "still picture: the time runs from its first frame", "");
            var noisy = (byte[])pic.Clone();
            for (int i = 0; i < noisy.Length; i++) noisy[i] = (byte)(noisy[i] + i % 5);
            Check(still.Note(noisy, 131000) == 130000, "still picture: small noise does not count as movement", "");
            var spot = (byte[])pic.Clone();
            for (int y = 100; y < 140; y++) for (int x = 200; x < 240; x++) spot[y * 960 + x] = 255;
            Check(still.Note(spot, 132000) == 0 && still.Note(spot, 133000) == 1000, "still picture: a moving detail starts the time again", "");
            var slow = new byte[960 * 540]; still.Reset(); long longest = 0;
            for (int s = 0; s < 200; s++)
            {
                for (int i = 0; i < slow.Length; i++) slow[i] = (byte)(20 + s);   // one step a second: never 10 at once
                longest = Math.Max(longest, still.Note(slow, s * 1000L));
            }
            Check(longest <= 10000, "still picture: a slow fade is movement", longest + " ms");
            still.Note(pic, 500000); still.Reset();
            Check(still.Note(pic, 900000) == 0 && still.Note(null, 900000) == 0, "still picture: Reset starts again, no picture is not still", "");
            var c = new ZoneColors(4); for (int i = 0; i < 4; i++) { c.R[i] = 255; c.G[i] = 200; c.B[i] = 90; }
            byte[] off = WledOutput.BuildDrgbMapped(c, 2, 0.0, 1.5, 12, 0, false, 4);
            Check(Array.FindIndex(off, 2, b => b != 0) < 0, "still picture: dimmed to 0 sends pure black", "");
        }

        static void Check(bool ok, string what, string detail)
        {
            if (ok) { _pass++; Console.WriteLine("  PASS  " + what + (detail.Length > 0 ? "  [" + detail + "]" : "")); }
            else { _fail++; Console.WriteLine("  FAIL  " + what + "  [" + detail + "]"); }
        }

        static int Main(string[] args)
        {
            string root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..");   // the repository
            if (!File.Exists(Path.Combine(root, "AGENTS.md"))) root = Path.Combine(Directory.GetCurrentDirectory(), "..");

            // ============================================================ 4. zone layout
            Console.WriteLine();
            Console.WriteLine("[4] zone layout (73 zones) and zone-colour extraction");
            var layout = new ZoneLayout(960, 540, 73, 0.08);
            Check(layout.Total == 73, "zone count is 73", layout.Total.ToString());
            Check(layout.LeftCount == 13 && layout.TopCount == 23 &&
                  layout.RightCount == 13 && layout.BottomCount == 24,
                  "split is left 13 / top 23 / right 13 / bottom 24",
                  layout.LeftCount + "/" + layout.TopCount + "/" + layout.RightCount + "/" + layout.BottomCount);
            Check(layout.Zones.Length == 73, "zone array length 73", layout.Zones.Length.ToString());
            Check(layout.Zones[0].Edge == "top" && layout.Zones[22].Edge == "top" &&
                  layout.Zones[23].Edge == "right" && layout.Zones[35].Edge == "right" &&
                  layout.Zones[36].Edge == "bottom" && layout.Zones[59].Edge == "bottom" &&
                  layout.Zones[60].Edge == "left" && layout.Zones[72].Edge == "left",
                  "walk order is top -> right -> bottom -> left",
                  layout.Zones[0].Edge + "->" + layout.Zones[23].Edge + "->" +
                  layout.Zones[36].Edge + "->" + layout.Zones[60].Edge);
            Check(layout.BandX == 77 && layout.BandY == 43, "border band is 8% of each dimension (rounded)",
                  layout.BandX + "x" + layout.BandY + " px = " +
                  (100.0 * layout.BandX / 960).ToString("0.0") + "% x " +
                  (100.0 * layout.BandY / 540).ToString("0.0") + "%");
            Check(layout.BandX >= 0.06 * 960 && layout.BandX <= 0.10 * 960 &&
                  layout.BandY >= 0.06 * 540 && layout.BandY <= 0.10 * 540,
                  "band sits inside the requested 6-10% range", "inward from the edge");

            // left band red, everything else black: every LEFT zone must read the band, and nothing else
            {
                var l2 = new ZoneLayout(100, 100, 73, 0.08);
                byte[] y = new byte[100 * 100], c = new byte[100 * 50];
                for (int i = 0; i < c.Length; i++) c[i] = 128;
                for (int row = 0; row < 100; row++)
                    for (int x = 0; x < l2.BandX; x++) y[row * 100 + x] = 54;
                for (int row = 0; row < 50; row++)
                    for (int x = 0; x < l2.BandX; x += 2) { c[row * 100 + x] = 99; c[row * 100 + x + 1] = 255; }   // U, V of red

                Func<ZoneColors> read = () =>
                {
                    var o = new ZoneColors(l2.Total);
                    o.CopyFrom(l2.ExtractYuv(y, c, 100, 100, 1.0, 1.0, 1.0, 1.0, false, true));   // the result buffer is reused
                    return o;
                };
                ZoneColors before = read();
                bool left = true, right = true;
                for (int i = 0; i < l2.Total; i++)
                {
                    if (l2.Zones[i].Edge == "left") left &= before.R[i] > 240 && before.G[i] < 15 && before.B[i] < 15;
                    if (l2.Zones[i].Edge == "right") right &= before.R[i] == 0 && before.G[i] == 0 && before.B[i] == 0;
                }
                int l0 = Array.FindIndex(l2.Zones, zn => zn.Edge == "left");
                Check(left && right, "every left-edge zone reads the red left band, every right-edge zone stays black",
                      "left = " + before.R[l0] + "," + before.G[l0] + "," + before.B[l0]);

                // the image CENTRE must never be sampled: paint it white, nothing may change
                for (int row = 30; row < 70; row++)
                    for (int x = 30; x < 70; x++) y[row * 100 + x] = 255;
                ZoneColors after = read();
                bool unchanged = true;
                for (int i = 0; i < l2.Total; i++)
                    if (before.R[i] != after.R[i] || before.G[i] != after.G[i] || before.B[i] != after.B[i]) { unchanged = false; break; }
                Check(unchanged, "centre pixels are never sampled (centre painted white, no zone changed)", "");
            }

            // ============================================================ 5. smoothing + DRGB
            Console.WriteLine();
            Console.WriteLine("[5] temporal smoothing and the DRGB packet builder");
            {
                var a = new ZoneColors(3);
                a.R[0] = 100; a.G[0] = 200; a.B[0] = 0;
                a.R[1] = 0; a.G[1] = 0; a.B[1] = 0;
                a.R[2] = 255; a.G[2] = 255; a.B[2] = 255;

                var raw = new ZoneColors(3);
                raw.R[0] = 200; raw.G[0] = 100; raw.B[0] = 100;
                raw.R[1] = 50; raw.G[1] = 50; raw.B[1] = 50;
                raw.R[2] = 0; raw.G[2] = 0; raw.B[2] = 0;

                a.SmoothTowards(raw, 0.5);
                // 0.5*200 + 0.5*100 = 150 ; 0.5*100+0.5*200 = 150 ; 0.5*100+0.5*0 = 50
                Check(a.R[0] == 150 && a.G[0] == 150 && a.B[0] == 50, "EMA alpha=0.5 arithmetic",
                      "(" + a.R[0] + "," + a.G[0] + "," + a.B[0] + ")");
                Check(a.R[1] == 25 && a.R[2] == 128, "EMA on the other channels",
                      "R1=" + a.R[1] + " R2=" + a.R[2]);

                var cols = new ZoneColors(73);
                for (int i = 0; i < 73; i++) { cols.R[i] = (byte)i; cols.G[i] = (byte)(255 - i); cols.B[i] = 7; }
                byte[] p = WledOutput.BuildDrgb(cols, 1);
                Check(p.Length == 221, "DRGB payload is 2 + 73*3 = 221 bytes", p.Length.ToString());
                Check(p[0] == 0x02, "DRGB protocol byte is 0x02", "0x" + p[0].ToString("x2"));
                Check(p[1] == 1, "DRGB timeout byte", p[1].ToString());
                Check(p[2] == 0 && p[3] == 255 && p[4] == 7, "LED 0 RGB at offsets 2,3,4",
                      p[2] + "," + p[3] + "," + p[4]);
                Check(p[2 + 72 * 3] == 72 && p[2 + 72 * 3 + 1] == 183, "LED 72 RGB at the end",
                      p[2 + 72 * 3] + "," + p[2 + 72 * 3 + 1] + "," + p[2 + 72 * 3 + 2]);
            }

            // ============================================================ 6. json + delta
            Console.WriteLine();
            Console.WriteLine("[6] JSON writer and smoothed-vs-raw delta");
            {
                var o = new Dictionary<string, object>
                {
                    { "s", "a\"b\n" }, { "n", 42L }, { "d", 0.5 }, { "b", true },
                    { "list", new List<object> { 1L, "x" } },
                    { "nested", new Dictionary<string, object> { { "k", null } } },
                };
                string j = Json.ToJson(o);
                Check(j.Contains("\"s\":\"a\\\"b\\n\"") && j.Contains("\"n\":42") &&
                      j.Contains("\"b\":true") && j.Contains("\"list\":[1,\"x\"]") &&
                      j.Contains("\"k\":null"), "JSON escapes and shapes look right", j);

                var x = new ZoneColors(2); x.R[0] = 10; x.G[0] = 20; x.B[0] = 30;
                var y = new ZoneColors(2); y.R[0] = 20; y.G[0] = 20; y.B[0] = 30;
                double d = Colors.MeanDelta(x, y);
                Check(Math.Abs(d - (10.0 / 6.0)) < 1e-9, "mean delta over all channels",
                      d.ToString("0.0000"));
            }

            // ============================================================ 10. zone -> LED mapping
            Console.WriteLine();
            Console.WriteLine("[10] DRGB zone -> LED mapping (offset, reverse, black tail)");
            {
                var z = new ZoneColors(10);
                for (int i = 0; i < 10; i++) { z.R[i] = (byte)(10 + i); z.G[i] = (byte)(10 + i); z.B[i] = (byte)(10 + i); }
                // gain 1, gamma 1, black 0 is the identity tone curve, so output bytes are zone bytes.
                byte[] m = WledOutput.BuildDrgbMapped(z, 2, 1.0, 1.0, 0.0, 3, false, 12);
                Check(m.Length == 2 + 12 * 3, "payload sized to ledCount, not zone count", m.Length.ToString());
                Check(m[2] == 13 && m[2 + 6 * 3] == 19 && m[2 + 7 * 3] == 10,
                      "offset 3: LED 0 shows zone 3 and the ring wraps",
                      m[2] + "," + m[2 + 6 * 3] + "," + m[2 + 7 * 3]);
                Check(m[2 + 10 * 3] == 0 && m[2 + 11 * 3 + 2] == 0, "LEDs past the zone count are sent black",
                      m[2 + 10 * 3] + "," + m[2 + 11 * 3 + 2]);
                byte[] rv = (byte[])WledOutput.BuildDrgbMapped(z, 2, 1.0, 1.0, 0.0, 0, true, 10).Clone();
                Check(rv[2] == 10 && rv[2 + 1 * 3] == 19 && rv[2 + 9 * 3] == 11,
                      "reverse runs the ring the other way from zone 0",
                      rv[2] + "," + rv[2 + 3] + "," + rv[2 + 27]);
                Check(WledOutput.BuildBlackout(5).Length == 17 && WledOutput.BuildBlackout(5)[1] == WledOutput.BlackoutTimeoutSeconds,
                      "blackout packet: 5 LEDs, blackout timeout byte", "");
                Check(2 + WledOutput.MaxDrgbLeds * 3 <= 1472, "DRGB LED cap fits one 1472-byte UDP payload",
                      (2 + WledOutput.MaxDrgbLeds * 3).ToString());
            }

            // ============================================================ 11. config.json
            Console.WriteLine();
            Console.WriteLine("[11] config.json parser");
            {
                var c = ConfigFile.Parse("\uFEFF{ \"wledIp\": \"10.0.0.5\", \"ledCount\": 120, \"hdr\": false,\n" +
                                         " \"gamma\": \"1.3\", \"_comment\": \"x\", \"esc\": \"a\\\"b\\u0041\" }");
                ConfigFile.Set(c);
                string sv; double dv;
                Check(ConfigFile.TryGetString("wledIp", out sv) && sv == "10.0.0.5", "string value", sv);
                Check(ConfigFile.TryGetDouble("ledCount", out dv) && dv == 120, "number value", dv.ToString());
                Check(ConfigFile.TryGetDouble("hdr", out dv) && dv == 0, "boolean reads as 0/1", dv.ToString());
                Check(ConfigFile.TryGetDouble("gamma", out dv) && Math.Abs(dv - 1.3) < 1e-12, "numeric string reads as a number", dv.ToString());
                Check(!ConfigFile.TryGetString("_comment", out sv), "_-prefixed keys are ignored", sv ?? "absent");
                Check(ConfigFile.TryGetString("esc", out sv) && sv == "a\"bA", "string escapes", sv);
                Check(!ConfigFile.TryGetDouble("missing", out dv), "missing key falls back to default", "");
                Check(Throws(() => ConfigFile.Parse("{ \"a\": 1, }")), "trailing comma rejected", "");
                Check(Throws(() => ConfigFile.Parse("{ \"a\": [1] }")), "nested array rejected", "");
                Check(Throws(() => ConfigFile.Parse("{ \"a\": 1 } x")), "trailing content rejected", "");
                Check(Throws(() => ConfigFile.Parse("{ \"a\": nan }")), "bare NaN rejected", "");
                var nanStr = ConfigFile.Parse("{ \"a\": \"NaN\" }");
                ConfigFile.Set(nanStr);
                Check(!ConfigFile.TryGetDouble("a", out dv), "\"NaN\" string is refused as a number", "");

                string example = Path.GetFullPath(Path.Combine(root, "TizenAmbilightZen", "config.example.json"));
                bool exOk = false; string exErr = "";
                try { exOk = ConfigFile.Parse(File.ReadAllText(example)).ContainsKey("wledIp"); }
                catch (Exception e) { exErr = e.Message; }
                Check(exOk, "config.example.json parses and names wledIp", exErr == "" ? example : exErr);

                string missing = Path.Combine(Path.GetTempPath(), "amb-no-such-config.json");
                ConfigFile.Load(missing);
                Check(ConfigFile.Source == "none" && ConfigFile.Count == 0, "missing file loads nothing, no error", ConfigFile.Source);
                string bad = Path.Combine(Path.GetTempPath(), "amb-bad-config-" + Guid.NewGuid().ToString("N") + ".json");
                File.WriteAllText(bad, "{ \"wledIp\": ");
                ConfigFile.Load(bad);
                File.Delete(bad);
                Check(ConfigFile.Source.StartsWith("error:") && ConfigFile.Count == 0,
                      "malformed file is reported and ignored as a whole", ConfigFile.Source);
            }

            // ============================================================ 12. TV power-state parsing
            Console.WriteLine();
            Console.WriteLine("[12] TV local-API PowerState extraction");
            {
                Check(PowerStateProbe.ExtractStringValue("{\"device\":{\"PowerState\": \"standby\"}}", "PowerState") == "standby",
                      "nested PowerState string found", "");
                Check(PowerStateProbe.ExtractStringValue("{\"PowerState\":null,\"Version\":\"2.0\"}", "PowerState") == null,
                      "non-string value returns null, not the next key", "");
                Check(PowerStateProbe.ExtractStringValue("{}", "PowerState") == null, "absent key returns null", "");
            }

            Console.WriteLine();
            Console.WriteLine("[12b] Auto Measure Wait sweep with simulated pictures");
            {
                // simulated TV: settle times >= staleBelow read fresh; scene changes make given steps invalid
                Func<int, Func<int, int, bool>, Func<int, PpiCapture.FreshStep>> tv = (staleBelow, changed) =>
                {
                    var tries = new System.Collections.Generic.Dictionary<int, int>();
                    return d =>
                    {
                        int n; tries.TryGetValue(d, out n); tries[d] = n + 1;
                        bool ok = !changed(d, n);
                        return new PpiCapture.FreshStep { SettleMs = d, Valid = ok, Reads = 96,
                            FreshPct = d >= staleBelow ? 100 : 90, Ambiguous = 0 };
                    };
                };
                int[] fine = { 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10 };
                Check(PpiCapture.RunSweep(fine, tv(13, (d, n) => false), 2, null) == 13, "still picture: shortest clean 13 ms", "");
                Check(PpiCapture.RunSweep(fine, tv(13, (d, n) => d == 19 && n == 0), 2, null) == 13,
                      "scene change once at 19 ms: step repeated, result unchanged", "");
                Check(PpiCapture.RunSweep(fine, tv(13, (d, n) => d == 16), 2, null) == -1,
                      "picture keeps changing at 16 ms: sweep void", "");
                Check(PpiCapture.RunSweep(fine, tv(21, (d, n) => false), 2, null) == -2, "stale already at 20 ms", "");
                Check(PpiCapture.RunSweep(fine, tv(18, (d, n) => false), 2, null) == 18, "stops at the first stale step", "");
                Check(PpiCapture.RunSweep(new[] { 17, 16, 15 }, tv(16, (d, n) => false), 2, null) == 16, "re-check: +1 ms case", "");
                Check(PpiCapture.RunSweep(fine, d => null, 2, null) == -1, "aborted sweep is void", "");
                var amb = new PpiCapture.FreshStep { Valid = true, FreshPct = 100, Reads = 96, Ambiguous = 30 };
                Check(!amb.Clean, "mostly in-between reads are not clean", "");
            }

            Console.WriteLine();
            Console.WriteLine("[12e] Auto Measure Wait: running stale check (S90H Netflix menu)");
            Check(PpiCapture.StaleStep(82, 0, 0) == 0, "20 ms run (0 of 82 off) keeps the value", "");
            Check(PpiCapture.StaleStep(534, 87, 0) == 2, "13 ms run (87 of 534 off) raises by 2 ms", "");
            Check(PpiCapture.StaleStep(300, 5, 0) == 1, "a few early reads (1.7 %) raise by 1 ms", "");
            Check(PpiCapture.StaleStep(300, 2, 0) == 0, "two single early reads are not enough", "");
            Check(PpiCapture.StaleStep(300, 1, 4) == 2, "mostly unclear raises by 2 ms", "");

            Check(!PpiCapture.RaiseForRate(13, 20, 3000, 480), "re-read: 16 % early batches at 13 ms are cheaper than 14 ms", "");
            Check(PpiCapture.RaiseForRate(13, 20, 3000, 2400), "re-read: 80 % early batches make 14 ms worth it", "");
            Check(!PpiCapture.RaiseForRate(19, 20, 3000, 3000), "never above the TV value", "");

            Console.WriteLine("[12g] Game Mode motion check (+1/+2 ms) and the wait by model");
            {
                long W = PpiCapture.MotionWindowReads;
                Check(PpiCapture.MotionStep(W, 0) == 0, "motion: no early reads keeps the wait", "");
                Check(PpiCapture.MotionStep(W, 3) == 0, "motion: 3 early reads (game content at 34 ms on the S90H) keep the wait", "");
                Check(PpiCapture.MotionStep(W, 16) == 1, "motion: 32 ms's rate (2.6 per 1,000) raises by 1 ms", "");
                Check(PpiCapture.MotionStep(W, 90) == 2, "motion: v31's rate (~1.5 %) raises by 2 ms", "");
                // chance of a raise at the S90H's 34 ms rate (2 in 6,800) in one window, Poisson
                double lam = W * 2.0 / 6800, pk = Math.Exp(-lam), cum = 0;
                for (int k = 0; k < 10; k++) { cum += pk; pk *= lam / (k + 1); }
                Check(1 - cum < 1e-4, "motion: a false raise at 34 ms is rarer than 1 in 10,000 windows (~280 h of play)", (1 - cum).ToString("E2"));
                Check(PpiCapture.ModelGameWaitMs("GQ77S90HATXZG") == 34 && PpiCapture.ModelGameWaitMs("QE65S90HAEXXU") == 34 && PpiCapture.ModelGameWaitMs("QE65S95BATXXN") == 0 &&
                      PpiCapture.ModelGameWaitMs("") == 0 && PpiCapture.ModelGameWaitMs("GQ55S90DAEXZG") == 0, "Game Mode wait by model: S90H 34 ms, every other model 0 (= safe 40)", "");
            }

            Console.WriteLine("[12h] Game Mode motion check on a simulated game (same code path as on the TV)");
            {
                // Simulated PS5 game on 10 points, 2 slots, run through the SAME pick / read / hold / count code
                // as on the TV (PpiCapture.TestBatch) at 34 ms. pEarly: chance that a reading returns the colour
                // at the slot's PREVIOUS point (an early read). Content flashes: a point really shows a far
                // colour for 30 ms (game content). Scene cuts move every point.
                Func<double, double, int, int> sim = (pEarly, flashPerSec, seed) =>
                {
                    var rnd = new Random(seed);
                    const int n = 10;
                    var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                    double now = 0;
                    PpiCapture.Clock = () => t0.AddSeconds(now);
                    PpiCapture.TestInit(n);
                    PpiCapture.TestSetGameMode(true);
                    int keepAuto = PpiCapture.AutoSettleMs; PpiCapture.AutoSettleMs = 34;
                    long r0, l0, v0, e0; PpiCapture.TakeMotion(34, 0, out r0, out l0, out v0, out e0);   // start from zero
                    var baseCol = new int[n * 3];
                    Action newScene = () => { for (int i = 0; i < n * 3; i++) baseCol[i] = rnd.Next(0, 1024); };
                    newScene();
                    var flashUntil = new double[n]; var flashCol = new int[n * 3];
                    var prevPt = new int[] { -1, -1 };
                    var pick = new int[16];
                    double nextCut = 3;
                    Func<int, int[]> truth = pt => now < flashUntil[pt]
                        ? new[] { flashCol[pt * 3], flashCol[pt * 3 + 1], flashCol[pt * 3 + 2] }
                        : new[] { baseCol[pt * 3], baseCol[pt * 3 + 1], baseCol[pt * 3 + 2] };
                    Func<int, int, int[]> read = (slot, pt) =>
                    {
                        int[] v = (prevPt[slot] >= 0 && rnd.NextDouble() < pEarly) ? truth(prevPt[slot]) : truth(pt);
                        prevPt[slot] = pt;
                        return new[] { Math.Max(0, Math.Min(1023, v[0] + rnd.Next(-6, 7))), Math.Max(0, Math.Min(1023, v[1] + rnd.Next(-6, 7))), Math.Max(0, Math.Min(1023, v[2] + rnd.Next(-6, 7))) };
                    };
                    int step = -1; long mr = 0, ml, mrv, me;
                    for (int guard = 0; guard < 200000 && step < 0; guard++)
                    {
                        if (now >= nextCut) { newScene(); nextCut = now + 2 + rnd.NextDouble() * 4; }
                        for (int pt = 0; pt < n; pt++)
                            if (rnd.NextDouble() < flashPerSec / n * 0.034 && now >= flashUntil[pt])
                            { flashUntil[pt] = now + 0.03; for (int c = 0; c < 3; c++) flashCol[pt * 3 + c] = rnd.Next(0, 1024); }
                        int w = PpiCapture.TestBatch(read, pick);
                        now += (w + 0.15) / 1000.0;
                        if (PpiCapture.TakeMotion(34, PpiCapture.MotionWindowReads, out mr, out ml, out mrv, out me)) step = PpiCapture.MotionStep(mr, me);
                    }
                    PpiCapture.TestSetGameMode(false);
                    PpiCapture.AutoSettleMs = keepAuto;
                    PpiCapture.Clock = () => DateTime.UtcNow;
                    return step;
                };
                Check(sim(0, 0.5, 11) == 0, "clean game at 34 ms: no raise", "");
                Check(sim(0, 4.0, 13) == 0, "many real game flashes (4/s), no early reads: no raise", "");
                int s1 = sim(0.01, 0.5, 12);
                Check(s1 >= 1, "1 % early reads at 34 ms (e.g. a game the TV handles differently): raised", "step " + s1);
            }

            Console.WriteLine("[12f] Colour Areas (Detailed / Grouped / Dominant)");
            {
                Func<int[][], ZoneColors> mk = cols => { var z = new ZoneColors(cols.Length); for (int i = 0; i < cols.Length; i++) { z.R[i] = (byte)cols[i][0]; z.G[i] = (byte)cols[i][1]; z.B[i] = (byte)cols[i][2]; } return z; };
                var rnd = new Random(3);
                var src = new int[40][];
                for (int i = 0; i < 40; i++) src[i] = new[] { rnd.Next(256), rnd.Next(256), rnd.Next(256) };
                var z0 = mk(src); var ca = new ColourAreas(); ca.Apply(z0, 0);
                bool same = true; for (int i = 0; i < 40; i++) same &= z0.R[i] == src[i][0] && z0.G[i] == src[i][1] && z0.B[i] == src[i][2];
                Check(same, "Detailed leaves every zone exactly as it was", "");
                // 10 blue-ish zones, then 10 orange-ish with one stray white zone in the middle, then dark
                var cols = new int[30][];
                for (int i = 0; i < 10; i++) cols[i] = new[] { 20, 40 + i, 200 + (i % 3) };
                for (int i = 10; i < 20; i++) cols[i] = new[] { 230 - (i % 3), 120, 20 };
                cols[15] = new[] { 250, 250, 250 };
                for (int i = 20; i < 30; i++) cols[i] = new[] { 5, 5, 5 };
                var z1 = mk(cols); new ColourAreas().Apply(z1, 1);
                Check(z1.R[15] < 240 && z1.B[15] < 60, "Grouped: a stray zone takes its neighbours' colour", z1.R[15] + "," + z1.G[15] + "," + z1.B[15]);
                Check(z1.B[9] > 150 && z1.R[10] > 200, "Grouped: the strong blue/orange edge stays", z1.B[9] + " / " + z1.R[10]);
                Check(z1.G[1] == z1.G[2] && z1.B[1] == z1.B[2], "Grouped: similar neighbours become one block", "");
                // Dominant: a block with 3 red zones and 2 grey ones shows red
                var dc = new int[20][];
                for (int i = 0; i < 20; i++) dc[i] = new[] { 90, 90, 90 };
                dc[0] = dc[1] = dc[2] = new[] { 220, 30, 30 };
                var z2 = mk(dc); new ColourAreas().Apply(z2, 2);
                Check(z2.R[3] > 180 && z2.G[3] < 60, "Dominant: the block shows its strongest colour", z2.R[3] + "," + z2.G[3] + "," + z2.B[3]);
            }


            {
                int[] b;
                int[] top = { 18, 21, 141, 139, 400, 420, 410, 430 }, bot = { 17, 60, 63, 19, 19, 20, 358, 272 }, side = { 300, 300, 300, 300, 300, 300, 300, 300 };
                var k = PpiCapture.EvalBars(new[] { top, bot, side, side }, true, true, out b);
                Check(!(k[0] && b[0] > 0) && !(k[1] && b[1] > 0), "game mode: PS5 probe (one-sided top jump) gives no letterbox", b[0] + "/" + b[1]);
                k = PpiCapture.EvalBars(new[] { top, bot, side, side }, true, false, out b);
                Check(k[1] && b[1] == b[0], "film mode still mirrors the clear side", b[0] + "/" + b[1]);
            }

            Check(PpiCapture.ShouldResetBars(false, false, "other app (org.tizen.primevideo)", "hdmi/tv (org.tizen.tv-viewer)"), "Prime -> PS5 (foreground changed, no plane picture) resets the bars", "");
            Check(!PpiCapture.ShouldResetBars(false, false, "other app (org.tizen.primevideo)", "other app (org.tizen.primevideo)"), "same app (film resumes after its menu) keeps the bars", "");
            Check(PpiCapture.ShouldResetBars(true, false, null, null), "plane picture without the bars resets", "");
            Check(!PpiCapture.ShouldResetBars(true, true, null, null), "plane picture confirming the bars (pause) keeps them", "");
            Check(!PpiCapture.ShouldResetBars(false, false, "hdmi/tv (x)", "error: X"), "a failed foreground read changes nothing", "");

            Console.WriteLine("[12d] Streaming glide: fast on real changes, calm on flicker (Balanced, 25 updates/s)");
            {
                double slowA = 0.09, fastA = 0.22, cut = 55, topA = 0.45;
                // a) real cut dark -> bright, with +-6 measurement noise
                var g = new Glide { FixedClock = true };
                var raw = new ZoneColors(1); var o = new ZoneColors(1);
                var rnd = new Random(7);
                Action<int> set = v => { byte b = (byte)Math.Max(0, Math.Min(255, v)); raw.R[0] = b; raw.G[0] = b; raw.B[0] = b; };
                set(20); o.R[0] = o.G[0] = o.B[0] = 20;
                for (int t = 0; t < 10; t++) { set(20 + rnd.Next(-6, 7)); g.Update(raw, o, slowA, fastA, cut, 0, topA); }
                int steps = 0;
                for (; steps < 100; steps++) { set(220 + rnd.Next(-6, 7)); g.Update(raw, o, slowA, fastA, cut, 0, topA); if (o.R[0] >= 200) break; }
                double sec = (steps + 1) * 0.04;
                Check(sec <= 0.40, "a real cut reaches 90 % quickly", sec.ToString("0.00") + " s");
                // b) flickering picture (bright/dark every reading) must not be followed at full speed
                var g2 = new Glide { FixedClock = true };
                set(90); o.R[0] = o.G[0] = o.B[0] = 90;
                int lo = 255, hi = 0;
                for (int t = 0; t < 100; t++)
                {
                    set(t % 2 == 0 ? 160 : 30);
                    g2.Update(raw, o, slowA, fastA, cut, 0, topA);
                    if (t >= 50) { lo = Math.Min(lo, o.R[0]); hi = Math.Max(hi, o.R[0]); }
                }
                Check(hi - lo <= 32, "a picture flickering every reading stays calm", "swing " + (hi - lo));
                // c) still picture with +-12 noise after a cut: settles back to the slow speed
                var g3 = new Glide { FixedClock = true };
                set(20); o.R[0] = o.G[0] = o.B[0] = 20;
                for (int t = 0; t < 50; t++) { set(220); g3.Update(raw, o, slowA, fastA, cut, 0, topA); }
                lo = 255; hi = 0;
                for (int t = 0; t < 100; t++)
                {
                    set(220 + rnd.Next(-12, 13));
                    g3.Update(raw, o, slowA, fastA, cut, 0, topA);
                    if (t >= 20) { lo = Math.Min(lo, o.R[0]); hi = Math.Max(hi, o.R[0]); }
                }
                Check(hi - lo <= 8, "noise after a cut does not keep the fast speed", "swing " + (hi - lo));
            }

            Console.WriteLine("[12c] Streaming black-bar edges (Star Trek on Netflix, S90H)");
            {
                int[] b;
                int[] top = { 15, 13, 12, 26, 509, 457, 499, 543 }, bottom = { 74, 25, 22, 21, 29, 34, 73, 63 };
                int[] dimSide = { 30, 40, 45, 50, 52, 55, 58, 60 };
                var k = PpiCapture.EvalBars(new[] { top, bottom, dimSide, dimSide }, true, out b);
                Check(k[0] && b[0] == 4, "top bar found by its jump (26 -> 509): 4 cells = 12.5 %", b[0].ToString());
                Check(k[1] && b[1] == 4, "unclear bottom takes the top bar (nothing bright inside it)", k[1] + " " + b[1]);
                Check(!k[2] && !k[3], "dim sides are not cropped", "");
                int[] lit = { 300, 310, 320, 330, 340, 350, 360, 370 };
                k = PpiCapture.EvalBars(new[] { top, lit, lit, lit }, true, out b);
                Check(k[1] && b[1] == 0 && k[2] && b[2] == 0, "a bright outer cell means no bar on that side", "");
                k = PpiCapture.EvalBars(new[] { top, bottom, dimSide, dimSide }, false, out b);
                Check(k[0] && !k[1], "dark centre: no mirroring", "");
                int[] pill = { 5, 6, 7, 400, 410, 420, 430, 440 };
                k = PpiCapture.EvalBars(new[] { lit, lit, pill, pill }, true, out b);
                Check(k[2] && k[3] && b[2] == 3 && b[3] == 3, "4:3 pillarbox: both sides with the same jump", "");
                k = PpiCapture.EvalBars(new[] { lit, lit, pill, dimSide }, true, out b);
                Check(!k[2] && !k[3], "one-sided side bar is not believed", "");
                int[] topSub = { 16, 13, 247, 10, 504, 470, 480, 490 };
                k = PpiCapture.EvalBars(new[] { topSub, bottom, dimSide, dimSide }, true, out b);
                Check(k[0] && b[0] == 4, "a lit cell between black cells (subtitle in the bar) is skipped", b[0].ToString());
            }

            Console.WriteLine();
            Console.WriteLine("[13] Samsung RGB-measure API discovery");
            {
                string report;
                var legacy = RgbMeasureApi.Discover(
                    name => name.StartsWith("cs_ve_", StringComparison.Ordinal) ? new IntPtr(1) : IntPtr.Zero,
                    "6.5", out report);
                Check(legacy.Count == 1 && legacy[0].Name == "cs_ve", "Tizen 6.5 legacy family", report);
                var all = RgbMeasureApi.Discover(name => new IntPtr(1), "6.5", out report);
                Check(all.Count == 3 && all[0].Name == "cs_ve", "legacy preference with all exports", "");
                all = RgbMeasureApi.Discover(name => new IntPtr(1), "9.0", out report);
                Check(all[0].Name == "ppi_ve", "preserve reference TV family", "");
                var partial = RgbMeasureApi.Discover(
                    name => name.EndsWith("_get_rgb_measure_pixel", StringComparison.Ordinal) ? IntPtr.Zero : new IntPtr(1),
                    "", out report);
                Check(partial.Count == 0, "partial families never mixed", report);
                var middle = RgbMeasureApi.Discover(
                    name => name.StartsWith("ve_", StringComparison.Ordinal) ? new IntPtr(1) : IntPtr.Zero,
                    "7.0", out report);
                Check(middle.Count == 1 && middle[0].Name == "ve", "Tizen 7 family", report);
                var missing = RgbMeasureApi.Discover(name => IntPtr.Zero, "unknown", out report);
                Check(missing.Count == 0 && report.Contains("condition=False"), "missing exports diagnosed", report);
                all = RgbMeasureApi.Discover(name => new IntPtr(1), "unknown", out report);
                Check(all.Count == 3 && all[0].Name == "ppi_ve", "unknown version uses export discovery", "");
                Check(RgbMeasureApi.ValidCondition(2, 16, 16, 3840, 2160), "valid sampler geometry", "");
                Check(!RgbMeasureApi.ValidCondition(0, 16, 16, 3840, 2160) &&
                      !RgbMeasureApi.ValidCondition(17, 16, 16, 3840, 2160) &&
                      !RgbMeasureApi.ValidCondition(2, 3840, 16, 3840, 2160) &&
                      !RgbMeasureApi.ValidCondition(2, 16, 16, int.MaxValue, 2160),
                      "invalid sampler conditions rejected before position calls", "");
            }
            Console.WriteLine();
            Console.WriteLine("[14] TV settings layer (settings.json) and the settings app model");
            {
                string sv; double dv;
                ConfigFile.Set(ConfigFile.Parse("{ \"wledIp\": \"10.0.0.5\", \"ledCount\": 60 }"));
                ConfigFile.SetUser(ConfigFile.Parse("{ \"wledIp\": \"10.0.0.7\" }"));
                Check(ConfigFile.TryGetString("wledIp", out sv) && sv == "10.0.0.7", "settings.json overrides config.json", sv);
                Check(ConfigFile.TryGetDouble("ledCount", out dv) && dv == 60, "keys not in settings.json fall through", dv.ToString());
                ConfigFile.SetUser(null);
                Check(ConfigFile.TryGetString("wledIp", out sv) && sv == "10.0.0.5", "empty user layer restores config.json", sv);

                string tmp = Path.Combine(Path.GetTempPath(), "amb-settings-" + Guid.NewGuid().ToString("N"));
                string data = Path.Combine(tmp, "data"), res = Path.Combine(tmp, "res");
                Directory.CreateDirectory(data);
                Directory.CreateDirectory(res);
                try
                {
                    string us = Path.Combine(data, UserSettings.FileName);
                    ConfigFile.LoadUser(us);
                    Check(ConfigFile.UserSource == "none" && ConfigFile.UserCount == 0, "missing settings.json is empty, no error", ConfigFile.UserSource);
                    File.WriteAllText(us, "{ \"gamma\": ");
                    ConfigFile.LoadUser(us);
                    Check(ConfigFile.UserSource.StartsWith("error:") && ConfigFile.UserCount == 0,
                          "malformed settings.json is ignored as a whole", ConfigFile.UserSource);

                    var vals = new Dictionary<string, object> { { "wledIp", "192.168.1.50" }, { "alpha", 0.3 }, { "bars", 1.0 } };
                    UserSettings.Write(us, vals);
                    var back = UserSettings.Read(us);
                    Check(back.Count == 3 && (string)back["wledIp"] == "192.168.1.50" && (double)back["alpha"] == 0.3,
                          "settings.json write/read round trip", File.ReadAllText(us).Replace("\n", " "));
                    string ser = UserSettings.Serialize(vals);
                    Check(ser.IndexOf("alpha") < ser.IndexOf("bars") && ser.IndexOf("bars") < ser.IndexOf("wledIp"),
                          "keys written in sorted order", "");
                    Check(Directory.GetFiles(data, "*.tmp").Length == 0, "atomic write leaves no temp file", "");

                    MdnsParse();
                    Check(UserSettings.IsIPv4("192.168.1.50") && UserSettings.IsIPv4("10.0.0.255"), "IPv4 accepted", "");
                    Check(!UserSettings.IsIPv4("256.1.1.1") && !UserSettings.IsIPv4("1.2.3") && !UserSettings.IsIPv4("01.2.3.4") &&
                          !UserSettings.IsIPv4("wled.local") && !UserSettings.IsIPv4("1.2.3.4 ") && !UserSettings.IsIPv4(""),
                          "malformed IPv4 refused", "");

                    {
                        var oldDef = ConfigFile.Parse("{\"_comment\":\"x\",\"wledIp\":\"192.168.1.50\",\"ledCount\":68,\"whiteG\":0.9,\"gamma\":1.5,\"mapReverse\":1}");
                        var relDef = ConfigFile.Parse("{\"wledIp\":\"\",\"ledCount\":73,\"gamma\":1.5}");
                        var user = ConfigFile.Parse("{\"mapReverse\":0}");
                        int carried = UserSettings.CarryLocalDefaults(oldDef, relDef, user);
                        Check(carried == 3 && (string)user["wledIp"] == "192.168.1.50" && (double)user["ledCount"] == 68 &&
                              (double)user["whiteG"] == 0.9 && !user.ContainsKey("gamma") && !user.ContainsKey("_comment") &&
                              (double)user["mapReverse"] == 0,
                              "update from an own-config build to the release keeps the local start values", "" + carried);
                        var user2 = ConfigFile.Parse("{}");
                        var newDef = ConfigFile.Parse("{\"wledIp\":\"192.168.1.50\",\"ledCount\":70}");
                        Check(UserSettings.CarryLocalDefaults(oldDef, newDef, user2) == 0 && user2.Count == 0,
                              "a normal update that changes a default does not freeze the old one", "");
                    }
                    string hb = Path.Combine(data, UserSettings.HeartbeatFileName);
                    Check(UserSettings.ReadHeartbeat(hb, DateTime.UtcNow) == null, "no heartbeat file = settings app closed", "");
                    UserSettings.WriteText(hb, UserSettings.HeartbeatTest);
                    Check(UserSettings.ReadHeartbeat(hb, DateTime.UtcNow) == UserSettings.HeartbeatTest, "fresh heartbeat read", "");
                    Check(UserSettings.ReadHeartbeat(hb, DateTime.UtcNow.AddMilliseconds(UserSettings.HeartbeatFreshMs + 1000)) == null,
                          "stale heartbeat ignored (app killed without cleanup)", "");

                    ZoneLayout.EdgeOverride = null;
                    var before = new ZoneLayout(960, 540, 40, 0.08);
                    Check(!before.IsStale, "new layout is current", "");
                    ZoneLayout.EdgeOverride = new[] { 12, 8, 12, 8 };
                    Check(before.IsStale, "edge override change marks cached layouts stale", "");
                    var ov = new ZoneLayout(960, 540, 40, 0.08);
                    Check(ov.TopCount == 12 && ov.RightCount == 8 && ov.BottomCount == 12 && ov.LeftCount == 8 && !ov.IsStale,
                          "edge override applied when it sums to the total", ov.Describe());
                    var mism = new ZoneLayout(960, 540, 73, 0.08);
                    Check(mism.TopCount == 23 && mism.LeftCount == 13, "override ignored when the total differs", mism.Describe());
                    var tp = ov.TestPattern();
                    Check(tp.R[0] == 255 && tp.G[0] == 0 && tp.G[12] == 255 && tp.R[12] == 0 && tp.B[20] == 255 &&
                          tp.R[39] == 255 && tp.G[39] == 255 && tp.B[39] == 0,
                          "test pattern: top red, right green, bottom blue, left yellow", "");
                    ZoneLayout.EdgeOverride = new[] { 0, 8, 12, 8 };
                    Check(ZoneLayout.EdgeOverride == null, "an edge below 1 disables the override", "");
                    ZoneLayout.EdgeOverride = null;

                    File.Delete(us);
                    File.WriteAllText(Path.Combine(res, "config.json"), "{ \"wledIp\": \"10.0.0.9\", \"gamma\": 2.0 }");
                    var m = new SettingsModel(data, Path.Combine(res, "config.json"));
                    var ip = m.Find("wledIp"); var gamma = m.Find("gamma"); var stale = m.Find("staleMs");
                    var leds = m.Find("ledCount"); var top = m.Find("ledsTop"); var test = m.Find(SettingsModel.TestKey);
                    Check(SettingsModel.MaxLeds == WledOutput.MaxDrgbLeds, "settings app LED cap equals the DRGB cap", "");
                    Check(m.GetString(ip) == "10.0.0.9" && m.GetNumber(gamma) == 2.0, "settings app shows config.json values", "");
                    Check(m.GetNumber(stale) == 6 && m.Format(stale) == "6 s", "defaults shown in display units", m.Format(stale));
                    Check(m.Format(leds) == "Auto (73)" && m.Format(top) == "Auto (23)", "Auto labels show the effective counts",
                          m.Format(leds) + " / " + m.Format(top));
                    Check(m.Clamp(gamma, 1.333) == 1.35 && m.Clamp(gamma, 9) == 4 && m.Clamp(gamma, double.NaN) == 1.5,
                          "values snap to step and range", "");
                    Check(!m.SetString(ip, "999.1.1.1") && !File.Exists(us), "invalid IP refused and not stored", "");
                    Check(m.SetString(ip, "10.0.0.20") && File.Exists(us), "a change is saved immediately", "");
                    Check(m.SetNumber(stale, 3) && (double)UserSettings.Read(us)["staleMs"] == 3000, "scaled value stored in service units", "");
                    Check(m.SetToggle(test, true) && m.GetToggle(test) && !UserSettings.Read(us).ContainsKey(SettingsModel.TestKey),
                          "edge colour test turns on and is never persisted", "");
                    bool togglesOk = true; string bad = "";
                    // Presets show their own values for the items they control, so test every toggle
                    // with all presets on Custom ("0"), then put the presets back.
                    var presetWas = new Dictionary<string, string>();
                    foreach (string pk in new[] { "ppiPreset", "videoPreset", "colourPreset" })
                    {
                        var pi = m.Find(pk);
                        if (pi == null) continue;
                        presetWas[pk] = m.GetString(pi);
                        m.SetString(pi, "0");
                    }
                    foreach (var c in m.Categories)
                        foreach (var it in c.Items)
                        {
                            if (it.Kind != ItemKind.Toggle) continue;
                            bool was = m.GetToggle(it);
                            m.SetToggle(it, false); bool off = !m.GetToggle(it);
                            m.SetToggle(it, true); bool on = m.GetToggle(it);
                            m.SetToggle(it, was);
                            if (!off || !on) { togglesOk = false; bad += it.Key + " "; }
                        }
                    foreach (var kv in presetWas) m.SetString(m.Find(kv.Key), kv.Value);
                    Check(togglesOk, "every toggle switches both off and on", bad);
                    {
                        string[] mustStay = { "outputEnabled", "captureBackend", "wledIp", "ledCount", "wledPort", "ledsTop", "ledsRight",
                            "ledsBottom", "ledsLeft", "mapOffset", "mapReverse", "colourPreset", "adaptiveGamma", "gamma", "saturation",
                            "yellowFix", "whiteR", "whiteG", "whiteB", "videoPreset", "alpha", "spatial", "black", "videoCalm", "videoCut",
                            "hdr", "staleMs", "stillOffMs", "bandFrac", "bars", "targetFps", "ppiPreset", "ppiAlpha", "ppiDespike", "ppiDeadband",
                            "ppiPunch", "ppiCutAlpha", "ppiAlphaCut", "ppiFocusMotion", "ppiBars", "ppiDarkDetail", "ppiSettleMs",
                            "ppiSaturation", "ppiSpatial", "ppiZones", SettingsModel.TestKey, SettingsModel.SmoothTestKey };
                        string missing = "";
                        foreach (string k in mustStay) if (m.Find(k) == null) missing += k + " ";
                        Check(missing.Length == 0, "redesigned pages still hold every stored setting", missing);
                        var adv = m.Find(SettingsModel.AdvancedKey);
                        Check(!m.IsVisible(m.Find("ppiAlpha")) && m.SetToggle(adv, true) && m.IsVisible(m.Find("ppiAlpha")) &&
                              m.SetToggle(adv, false) && m.IsVisible(m.Find("ppiPreset")),
                              "advanced values hidden until Show Advanced Settings is on", "");
                    }
                    {
                        string legacyDir = Path.Combine(Path.GetTempPath(), "amb-legacy-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(legacyDir);
                        File.WriteAllText(Path.Combine(legacyDir, "settings.json"),
                            "{ \"wledIp\": \"10.0.0.7\", \"ppiPreset\": \"1\", \"_edgeTest\": 1 }");
                        string ipWas = m.GetString(ip), presetWas2 = m.GetString(m.Find("ppiPreset"));
                        m.LegacySettingsPath = Path.Combine(legacyDir, "settings.json");
                        int taken = m.ImportLegacy();
                        Check(taken == 2 && m.GetString(ip) == "10.0.0.7" && m.GetString(m.Find("ppiPreset")) == "1" &&
                              !UserSettings.Read(us).ContainsKey(SettingsModel.TestKey),
                              "import takes the original app's settings, never the test switches", taken.ToString());
                        m.LegacySettingsPath = Path.Combine(legacyDir, "missing.json");
                        Check(!m.HasLegacySettings && m.ImportLegacy() == -1, "import without the original app changes nothing", "");
                        m.SetString(ip, ipWas);
                        m.SetString(m.Find("ppiPreset"), presetWas2);
                        Directory.Delete(legacyDir, true);
                    }
                    var hdrBack = UserSettings.Read(us);
                    Check(hdrBack.ContainsKey("hdr") && (double)hdrBack["hdr"] == 1, "toggle on is stored as 1", "");
                    m.SetNumber(m.Find("ledsTop"), 20); m.SetNumber(m.Find("ledsRight"), 10);
                    m.SetNumber(m.Find("ledsBottom"), 20); m.SetNumber(m.Find("ledsLeft"), 10);
                    Check(m.ZoneTotal() == 60 && m.Format(leds) == "Auto (60)" && m.MaxOf(m.Find("mapOffset")) == 59,
                          "explicit edges set the zone total", m.ZoneTotal().ToString());

                    var gw = m.Find("ppiGameSettleMs");
                    Check(m.Stepped(gw, 0, 1) == 10 && m.Stepped(gw, 0, 5) == 10 && m.Stepped(gw, 10, 1) == 11 &&
                          m.Stepped(gw, 10, -1) == 0 && m.Stepped(gw, 12, -5) == 0 && m.Stepped(gw, 60, 1) == 60 && m.Clamp(gw, 5) == 0,
                          "Game Mode Measure Wait: 1-9 ms cannot be chosen (the service ignores them)", "");
                    m.SetNumber(gw, 34); string gw34 = m.Format(gw); m.SetNumber(gw, 7);
                    Check(gw34 == "34 ms" && m.Format(gw) == "Auto" && m.GetNumber(gw) == 0, "Game Mode Measure Wait: 34 is kept, 7 becomes Auto", gw34);
                    string stalePage = null;
                    foreach (var c in m.Categories)
                        foreach (var it in c.Items)
                        {
                            string t = it.Help + " " + (it.ChoiceLabels == null ? "" : string.Join(" ", it.ChoiceLabels)) + " " + (it.Key == "_smoothInfo" ? it.Info(m) : "");
                            foreach (string old in new[] { "Picture/", "under Picture", "in Picture", "rofile" })
                                if (t.Contains(old)) stalePage = it.Key + ": " + old;
                        }
                    Check(stalePage == null, "help texts name no page that no longer exists", stalePage ?? "");

                    var again = new SettingsModel(data, Path.Combine(res, "config.json"));
                    Check(again.GetString(ip) == "10.0.0.20" && again.GetNumber(stale) == 3 && again.ZoneTotal() == 60 &&
                          !again.GetToggle(again.Find(SettingsModel.TestKey)),
                          "values survive an app restart", "");
                    ConfigFile.LoadUser(us);
                    Check(ConfigFile.TryGetString("wledIp", out sv) && sv == "10.0.0.20", "service reads what the app saved", sv);
                    Check(again.Reset() && !File.Exists(us) && again.GetString(ip) == "10.0.0.9" && again.ZoneTotal() == 73,
                          "reset returns to config.json", again.GetString(ip));
                    var status = again.Find("_status");
                    again.ServiceError = "NullReferenceException: boom (during capture library)";
                    Check(status.Info(again).Contains("failed to start") && status.Info(again).Contains("boom"),
                          "a service startup error is shown while the service is not reporting", status.Info(again));
                    again.ServiceError = null;
                    Check(!status.Info(again).Contains("failed"), "no error text without an error file", status.Info(again));
                    again.StatusFresh = true;
                    again.Status["wled_configured"] = true; again.Status["output_enabled"] = true; again.Status["power"] = "on";
                    again.Status["wled_ip"] = "10.0.0.255"; again.Status["send_error"] = "SocketException: Permission denied";
                    Check(status.Info(again).Contains("Applying") && status.Info(again).Contains("10.0.0.9"),
                          "a new WLED address is not reported with the old address's error", status.Info(again));
                    again.Status["wled_ip"] = "10.0.0.9";
                    Check(status.Info(again).Contains("Cannot reach WLED at 10.0.0.9"), "the send error names the address in use", status.Info(again));
                    again.StatusFresh = false; again.Status.Clear();
                    var nodef = new SettingsModel(data, Path.Combine(data, UserSettings.DefaultsFileName));
                    Check(nodef.GetString(nodef.Find("wledIp")) == "" && nodef.GetNumber(nodef.Find("gamma")) == 1.5,
                          "no defaults.json yet (service never ran): built-in defaults", nodef.GetString(nodef.Find("wledIp")));
                }
                finally
                {
                    ConfigFile.SetUser(null);
                    ZoneLayout.EdgeOverride = null;
                    try { Directory.Delete(tmp, true); } catch { }
                }
            }
            OldPictureSource();
            GreyedOutReasons();
            WebPanelTests();
            WebApiTests();
            MqttTests();
            // ---- when the strip may light: menu, film, previews, gaps ----
            {
                // GateRun: "rc:seconds" steps, asked every 0.1 s. Returns when the sampler was due and how long
                // pictures were held dark in the LAST step (-1 = never).
                double due, held;
                GateRun("-1:10 -4:3", out due, out held);
                Check(due >= 0.5 && due <= 0.7, "gate: film after a menu starts the sampler after about 0.5 s", due.ToString());
                GateRun("-1:10 -4:0.3 -1:3", out due, out held);
                Check(due < 0, "gate: a short rc=-4 in a menu does not start the sampler", due.ToString());
                GateRun("-1:10 -4:0.3 -1:2 -4:0.3 -1:2 -4:0.3", out due, out held);
                Check(due < 0, "gate: short rc=-4 with menus between do not add up", due.ToString());
                GateRun("-4:0.2 -1:0.3 -4:0.2 -1:0.3 -4:0.2", out due, out held);
                Check(due >= 0, "gate: a quick rc=-4 / rc=-1 mix still starts the sampler", due.ToString());
                GateRun("-1:10 0:6", out due, out held);
                Check(held > 3.8 && held < 4.2, "gate: a picture right after a menu is held 4 s", held.ToString());
                GateRun("-1:10 0:20 -1:0.6 0:5", out due, out held);
                Check(held < 0, "gate: a short gap in a running video is not held", held.ToString());
                GateRun("-1:10 0:20 -1:2 0:6", out due, out held);
                Check(held > 3.8, "gate: a menu after a video holds again", held.ToString());
                GateRun("-1:10 0:2 -1:0.5 0:3", out due, out held);
                Check(held > 2.8, "gate: previews with short gaps between them stay dark", held.ToString());
                GateRun("-4:60 0:10", out due, out held);
                Check(held < 0, "gate: a paused film stays lit", held.ToString());
                GateRun("0:10", out due, out held);
                Check(held < 0, "gate: a video already running at the start lights at once", held.ToString());
                GateRun("-4:60 -1:0.7 0:3", out due, out held);
                Check(held > 2.8, "gate: a preview just after a film ended is held", held.ToString());
                StillPictureTests();
                LifeSignTests();
                var g = new PlaneGate(); var t0 = new DateTime(2026, 1, 1);
                g.Note(-1, t0); Check(g.MaxWaitMs(t0) == 500, "gate: slow polling in a menu", "");
                g.Note(-4, t0.AddSeconds(5)); Check(g.MaxWaitMs(t0.AddSeconds(5)) == 100, "gate: quick polling while rc=-4 is confirmed", "");
                g.Note(-1, t0.AddSeconds(5.3)); Check(g.MaxWaitMs(t0.AddSeconds(5.3)) == 100, "gate: still quick after a short rc=-1 in between", "");
                Check(g.MaxWaitMs(t0.AddSeconds(8)) == 500, "gate: back to slow polling without a sampler", "");
            }
            Console.WriteLine("==================================================");
            Console.WriteLine("PASSED " + _pass + "   FAILED " + _fail);
            Console.WriteLine("==================================================");
            return _fail == 0 ? 0 : 1;
        }

        static void GateRun(string steps, out double due, out double held)
        {
            var g = new PlaneGate();
            var t = new DateTime(2026, 1, 1);
            due = held = -1;
            foreach (string step in steps.Split(' '))
            {
                string[] p = step.Split(':');
                int rc = int.Parse(p[0]);
                int n = (int)Math.Round(double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture) * 10);
                due = held = -1;
                for (int i = 0; i < n; i++, t = t.AddSeconds(0.1))
                {
                    g.Note(rc, t);
                    if (due < 0 && g.SamplerDue(t)) due = i / 10.0;
                    if (g.HoldDark(t)) held = (i + 1) / 10.0;
                }
            }
        }

        /// <summary>captureBackend "file" (the screenshot path up to 1.4.0) in an old settings.json: Video everywhere.
        /// The service maps it in Config.cs.</summary>
        static void OldPictureSource()
        {
            string dir = Path.Combine(Path.GetTempPath(), "amb-source-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string file = Path.Combine(dir, "settings.json"), defaults = Path.Combine(dir, UserSettings.DefaultsFileName);
                File.WriteAllText(file, "{\"captureBackend\": \"file\", \"requestWidth\": 640, \"ledCount\": 68}");
                var m = new SettingsModel(dir, defaults);
                SettingItem it = m.Find("captureBackend");
                Check(it.Choices.Length == 2 && m.GetString(it) == "video_plane" && m.Format(it) == it.ChoiceLabels[0],
                      "old picture source \"file\" is shown as Video on the TV", m.Format(it));
                var web = new WebSettings(dir, defaults, null);
                Check(web.Values().Contains("\"captureBackend\":[\"video_plane\"") && web.MqttState().Contains("\"captureBackend\":\"" + it.ChoiceLabels[0] + "\""),
                      "old picture source \"file\" is Video in the browser and in Home Assistant", web.MqttState());
                Check(web.Set("captureBackend", "file") != null && web.MqttSet("captureBackend", "Screenshot (legacy)") != null,
                      "the removed picture source can no longer be chosen", "");
                string sampler = web.Set("captureBackend", "ppi");
                m.Sync();
                Check(sampler == null && m.GetString(it) == "ppi" && m.GetNumber(m.Find("ledCount")) == 68, "from there the hardware sampler can be chosen, the other values stay", sampler ?? "");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        /// <summary>A greyed-out setting says why, and names a setting the user finds on the same page.</summary>
        static void GreyedOutReasons()
        {
            string dir = Path.Combine(Path.GetTempPath(), "amb-why-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string defaults = Path.Combine(dir, UserSettings.DefaultsFileName);
                var m = new SettingsModel(dir, defaults);
                Func<string, string> why = k => { Block b = m.BlockOf(m.Find(k)); return b == null ? "" : b.ToString(); };
                Action<string, string> pick = (k, v) => m.SetString(m.Find(k), v);
                pick("colourPreset", "1"); pick("videoPreset", "2"); pick("ppiPreset", "4");
                Check(why("saturation") == "Set by Colour Style: Natural. Choose Custom there to set it yourself." && why("gamma") == why("saturation") &&
                      why("alpha").StartsWith("Set by Style: Balanced.") && why("ppiAlpha").StartsWith("Set by Style: Responsive.") &&
                      why("webPin") == "Web Panel is off. Turn it on first." && why("_apiNewToken") == "Local API is off. Turn it on first." && why("yellowFix") == "",
                      "greyed-out settings say why", why("saturation"));
                int n = 0; string astray = "";
                foreach (var c in m.Categories)
                    foreach (var it in c.Items)
                    {
                        Block b = m.BlockOf(it);
                        if (b == null) continue;
                        n++;
                        if (!c.Items.Exists(o => o != it && !o.Advanced && b.Why.Contains(o.Title))) astray += it.Key + " ";
                    }
                Check(n == 16 && astray == "", "the reason names a setting that is visible on the same page", n + " " + astray);
                string web = new WebSettings(dir, defaults, null).Values();
                Check(web.Contains("\"Set by Colour Style: Natural. Choose") && web.Contains("\"yellowFix\":[0,\"Off\",null,"), "the web panel gets the reason too", "");
                pick("colourPreset", "0"); m.SetToggle(m.Find("adaptiveGamma"), true);
                Check(why("saturation") == "" && why("gamma") == "Auto Brightness is on. Turn it off to use this setting.", "Gamma names Auto Brightness once the style is Custom", why("gamma"));
                m.SetToggle(m.Find("adaptiveGamma"), false);
                Check(why("gamma") == "", "and is free when that is off", "");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        static bool Throws(Action a)
        {
            try { a(); return false; }
            catch { return true; }
        }

        // ---------------------------------------------------------------- web panel

        /// <summary>One raw request; "" when the panel closed without an answer.</summary>
        static string Http(int port, string request)
        {
            using (var c = new System.Net.Sockets.TcpClient())
            {
                c.Connect("127.0.0.1", port);
                c.ReceiveTimeout = 5000;
                var s = c.GetStream();
                byte[] b = System.Text.Encoding.ASCII.GetBytes(request);
                try
                {
                    s.Write(b, 0, b.Length);
                    using (var r = new StreamReader(s)) return r.ReadToEnd();
                }
                catch (IOException) { return ""; }
            }
        }

        static string Get(string path, string cookie, string host = "192.168.1.20:8790")
        {
            return "GET " + path + " HTTP/1.1\r\nHost: " + host + "\r\n" + (cookie != null ? "Cookie: a=b; " + cookie + "\r\n" : "") + "\r\n";
        }

        static string PostPin(string pin)
        {
            string body = "pin=" + pin;
            return "POST /login HTTP/1.1\r\nHost: 192.168.1.20\r\nContent-Length: " + body.Length + "\r\n\r\n" + body;
        }

        static string CookieOf(string answer)
        {
            int i = answer.IndexOf("Set-Cookie: ", StringComparison.Ordinal);
            return i < 0 ? null : answer.Substring(i + 12, answer.IndexOf(';', i) - i - 12);
        }

        static string Post(string path, string cookie, string body, string extra = "X-Panel: 1\r\n")
        {
            return "POST " + path + " HTTP/1.1\r\nHost: 192.168.1.20\r\n" + extra + (cookie != null ? "Cookie: " + cookie + "\r\n" : "") +
                   "Content-Length: " + body.Length + "\r\n\r\n" + body;
        }

        /// <summary>The part of the web panel that changes settings.</summary>
        static void WebWriteTests(int port, string cookie, WebSettings web, string dir, string file)
        {
            Func<string, string, string> set = (k, v) => Http(port, Post("/set", cookie, "key=" + k + "&value=" + Uri.EscapeDataString(v)));
            Func<string, string> code = a => a.Length > 12 ? a.Substring(9, 3) : a;
            string before = File.ReadAllText(file);
            Check(code(Http(port, Post("/set", null, "key=gamma&value=2"))) == "401" && code(Http(port, Post("/set", "ambzen=00", "key=gamma&value=2"))) == "401" &&
                  code(Http(port, Get("/values.json", null))) == "401" && code(Http(port, Get("/menu.json", null))) == "401",
                  "web panel: nothing is shown or changed without a login", "");
            Check(code(Http(port, Post("/set", cookie, "key=gamma&value=2", ""))) == "403", "web panel: a form sent by another web page is refused", "");
            Check(code(Http(port, Get("/set?key=gamma&value=2", cookie))) == "404", "web panel: a link cannot change anything", "");
            string bad = "";
            foreach (string[] kv in new[] {
                new[] { "gamma", "99" }, new[] { "gamma", "-1" }, new[] { "gamma", "NaN" }, new[] { "gamma", "1e400" }, new[] { "gamma", "" }, new[] { "gamma", "1,5" },
                new[] { "hdr", "2" }, new[] { "hdr", "true" }, new[] { "videoPreset", "9" }, new[] { "captureBackend", "../x" }, new[] { "ledCount", "100000" },
                new[] { "wledIp", "8.8.8.8" }, new[] { "wledIp", "127.0.0.1" }, new[] { "wledIp", "evil.example" }, new[] { "wledIp", "" }, new[] { "wledIp", "192.168.1.300" },
                new[] { "webPin", "111111" }, new[] { "_restart", "1" }, new[] { "_status", "x" }, new[] { "_advanced", "1" },
                new[] { "probeEndpoint", "http://8.8.8.8" }, new[] { "controlUrl", "http://8.8.8.8" }, new[] { "webPort", "80" }, new[] { "", "" } })
                if (code(set(kv[0], kv[1])) != "400") bad += kv[0] + "=" + kv[1] + " ";
            Check(bad.Length == 0 && File.ReadAllText(file) == before, "web panel: wrong values, unknown and internal keys are refused, the file stays as it was", bad);

            string values = Http(port, Get("/values.json", cookie)), menu = Http(port, Get("/menu.json", cookie));
            Check(!values.Contains("012345") && !menu.Contains("012345") && !Http(port, Get("/status.json", cookie)).Contains("012345"),
                  "web panel: the PIN is never sent to the browser", "");
            var m = new SettingsModel(dir, Path.Combine(dir, UserSettings.DefaultsFileName));
            string missing = "";
            foreach (var c in m.Categories)
                foreach (var it in c.Items)
                {
                    if (it.Key == SettingsModel.AdvancedKey || it.Key == "_webInfo") continue;
                    if (!menu.Contains("\"key\":\"" + it.Key + "\"")) missing += it.Key + " ";
                    bool stored = it.Kind != ItemKind.Info && it.Kind != ItemKind.Action && it.Key != SettingsModel.WebPinKey;
                    if (stored && !values.Contains("\"" + it.Key + "\":[")) missing += it.Key + "(value) ";
                }
            Check(missing.Length == 0, "web panel: every row of the Settings app is there", missing);

            // the TV app is open with its own copy (m) while the browser saves, and the other way round
            Check(code(set("staleMs", "3")) == "200" && code(set("wledIp", "192.168.1.77")) == "200", "web panel: values are saved", "");
            m.SetToggle(m.Find("hdr"), false);
            var f = UserSettings.Read(file);
            Check((string)f["wledIp"] == "192.168.1.77" && (double)f["staleMs"] == 3000 && (double)f["hdr"] == 0,
                  "web panel and TV app do not overwrite each other's changes", "");
            Check(Http(port, Get("/values.json", cookie)).Contains("\"hdr\":[false"), "web panel: shows what was changed on the TV", "");
            Check(m.Sync() == false && code(set("ledCount", "80")) == "200" && m.Sync() && m.GetNumber(m.Find("ledCount")) == 80, "TV app picks up a change from the browser", "");
            File.WriteAllText(file, "{ broken");
            Check(code(set("hdr", "1")) == "200" && (string)UserSettings.Read(file)["wledIp"] == "192.168.1.77", "web panel: a broken settings file does not lose the other values", "");

            DateTime now = DateTime.UtcNow;
            Check(web.Beat(now) == null, "web panel: no test pattern by itself", "");
            set(SettingsModel.TestKey, "1"); string b1 = web.Beat(DateTime.UtcNow);
            set(SettingsModel.SmoothTestKey, "3"); string b2 = web.Beat(DateTime.UtcNow);
            Check(b1 == "test" && b2 == "smooth:3" && !File.ReadAllText(file).Contains("Test"), "web panel: test patterns, one at a time, never stored", b1 + " " + b2);
            Check(web.Beat(DateTime.UtcNow.AddSeconds(7)) == null, "web panel: the test ends when the page is closed", "");
            web.Status(DateTime.UtcNow.AddSeconds(20));
            Check(web.Beat(DateTime.UtcNow.AddSeconds(20)) == null, "web panel: and does not come back when the page is opened again", "");

            Check(code(set("_reset", "1")) == "200", "web panel: reset", "");
            f = UserSettings.Read(file);
            Check(f.Count == 2 && (string)f["webPin"] == "012345" && (double)f["webPanel"] == 1, "web panel: reset from the browser keeps only the panel and its PIN", f.Count.ToString());

            string second = CookieOf(Http(port, PostPin("012345")));
            Check(code(Http(port, Post("/logout", second, ""))) == "200" && code(Http(port, Get("/values.json", second))) == "401" &&
                  code(Http(port, Get("/values.json", cookie))) == "200", "web panel: log out ends that session only", "");
        }

        static void WebPanelTests()
        {
            Check(UserSettings.IsPin("012345") && !UserSettings.IsPin("12345") && !UserSettings.IsPin("12345a") && !UserSettings.IsPin(null),
                  "web panel: a PIN is six digits", "");
            Func<string, bool> local = a => WebPanel.IsLocalNetwork(System.Net.IPAddress.Parse(a));
            Check(local("192.168.1.5") && local("10.1.2.3") && local("172.16.0.1") && local("172.31.255.1") && local("169.254.1.1") &&
                  !local("172.32.0.1") && !local("8.8.8.8") && !local("192.169.1.1"), "web panel: only home network addresses are served", "");

            int asked = 0;
            var log = new List<string>();
            string wd = Path.Combine(Path.GetTempPath(), "amb-web-" + Guid.NewGuid().ToString("N")), wf = Path.Combine(wd, UserSettings.FileName);
            UserSettings.Write(wf, new Dictionary<string, object> { { "webPanel", 1.0 }, { "webPin", "012345" }, { "wledIp", "192.168.1.9" } });
            var web = new WebSettings(wd, Path.Combine(wd, UserSettings.DefaultsFileName), () => { asked++; return new Dictionary<string, object>
                { { "version", "v9" }, { "wled_configured", true }, { "output_enabled", true }, { "power", "on" }, { "send_fps", 25.0 } }; });
            WebPanel w = WebPanel.Start(0, "012345", web, x => { lock (log) log.Add(x); });
            int port = w.Port;
            string r = Http(port, Get("/", null));
            Check(r.StartsWith("HTTP/1.1 200") && r.Contains("name=pin") && !r.Contains("menu.json"), "web panel: without login only the PIN page", "");
            Check(Http(port, Get("/status.json", null)).StartsWith("HTTP/1.1 401") && asked == 0, "web panel: no status without login", "");
            Check(Http(port, Get("/status.json", "ambzen=00")).StartsWith("HTTP/1.1 401") && asked == 0, "web panel: made-up session refused", "");
            Check(Http(port, Get("/", null, "evil.example")).StartsWith("HTTP/1.1 403"), "web panel: foreign host name refused (DNS rebinding)", "");
            Check(Http(port, Get("/settings.json", null)).StartsWith("HTTP/1.1 401"), "web panel: other paths say nothing without login", "");
            Check(Http(port, "GARBAGE\r\n\r\n").StartsWith("HTTP/1.1 400"), "web panel: garbage request", "");
            Check(Http(port, new string('x', 9000)) == "" && Http(port, "POST /login HTTP/1.1\r\nHost: 1.2.3.4\r\nContent-Length: -5\r\n\r\n") == "",
                  "web panel: oversized or negative length dropped", "");
            Check(CookieOf(Http(port, PostPin("999999"))) == null, "web panel: wrong PIN gives no session", "");
            r = Http(port, PostPin("012345"));
            string cookie = CookieOf(r);
            Check(cookie != null && r.Contains("HttpOnly; SameSite=Strict"), "web panel: right PIN gives a session", "");
            Check(Http(port, Get("/status.json", cookie)).Contains("Running, 25 updates") && asked == 1, "web panel: status after login", "");
            Check(Http(port, Get("/", cookie)).Contains("menu.json"), "web panel: settings page after login", "");
            WebWriteTests(port, cookie, web, wd, wf);

            // a connection that says nothing must not block the next visitor for long
            using (var idle = new System.Net.Sockets.TcpClient())
            {
                idle.Connect("127.0.0.1", port);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                bool ok = Http(port, Get("/", null)).StartsWith("HTTP/1.1 200");
                Check(ok && sw.ElapsedMilliseconds < 2500, "web panel: a silent connection is dropped after about 1 s", sw.ElapsedMilliseconds + " ms");
            }
            for (int i = 0; i < 5; i++) Http(port, PostPin("999999"));
            Check(Http(port, PostPin("012345")).StartsWith("HTTP/1.1 429"), "web panel: login locked after five wrong PINs, for the right one too", "");
            Check(Http(port, Get("/status.json", cookie)).StartsWith("HTTP/1.1 200"), "web panel: the lock leaves open sessions alone", "");
            lock (log) Check(log.Count == 1 && !log[0].Contains("012345"), "web panel: the log never holds the PIN", string.Join("|", log));

            bool taken = false;
            try { WebPanel.Start(port, "012345", web, x => { }).Stop(); } catch (System.Net.Sockets.SocketException) { taken = true; }
            Check(taken, "web panel: a port in use is reported", "");
            w.Stop();
            bool closed = false;
            for (int i = 0; i < 20 && !closed; i++)
                try { using (var c = new System.Net.Sockets.TcpClient()) c.Connect("127.0.0.1", port); System.Threading.Thread.Sleep(50); }
                catch (System.Net.Sockets.SocketException) { closed = true; }
            Check(closed, "web panel: the port is closed after switching off", "");
            try { w = WebPanel.Start(port, "111111", web, x => { }); w.Stop(); taken = false; } catch (Exception) { }
            Check(!taken, "web panel: can be switched on again straight away", "");

            try { Directory.Delete(wd, true); } catch { }

            string dir = Path.Combine(Path.GetTempPath(), "amb-web-" + Guid.NewGuid().ToString("N"));
            try
            {
                var m = new SettingsModel(dir, Path.Combine(dir, UserSettings.DefaultsFileName));
                SettingItem on = m.Find(SettingsModel.WebPanelKey), pin = m.Find(SettingsModel.WebPinKey);
                Check(!m.GetToggle(on) && m.Format(pin) == "Not set", "web panel settings: off by default, no PIN", "");
                m.SetToggle(on, true);
                string first = m.GetString(pin);
                Check(m.GetToggle(on) && UserSettings.IsPin(first), "web panel settings: switching on makes a PIN", "");
                Check(m.SetString(pin, "004200") && !m.SetString(pin, "42"), "web panel settings: own PIN, wrong length refused", "");
                m.SetToggle(on, false); m.SetToggle(on, true);
                var again = new SettingsModel(dir, Path.Combine(dir, UserSettings.DefaultsFileName));
                Check(again.GetString(again.Find(SettingsModel.WebPinKey)) == "004200" && again.GetToggle(again.Find(SettingsModel.WebPanelKey)),
                      "web panel settings: PIN with leading zeros survives", again.GetString(again.Find(SettingsModel.WebPinKey)));
            }
            finally { ConfigFile.SetUser(null); try { Directory.Delete(dir, true); } catch { } }
        }

        static string Api(int port, string method, string path, string token, string body = "", string host = "tv.local:8790")
        {
            return Http(port, method + " " + path + " HTTP/1.1\r\nHost: " + host + "\r\n" + (token != null ? "Authorization: " + token + "\r\n" : "") +
                              "Content-Length: " + body.Length + "\r\n\r\n" + body);
        }

        static void WebApiTests()
        {
            string dir = Path.Combine(Path.GetTempPath(), "amb-api-" + Guid.NewGuid().ToString("N")), file = Path.Combine(dir, UserSettings.FileName);
            WebPanel w = null;
            try
            {
                var m = new SettingsModel(dir, Path.Combine(dir, UserSettings.DefaultsFileName));
                SettingItem on = m.Find(SettingsModel.LocalApiKey);
                Func<string> stored = () => { object v; return UserSettings.Read(file).TryGetValue("apiToken", out v) ? v as string : null; };
                Check(!m.GetToggle(on) && stored() == null, "api: off by default, no token", "");
                m.SetToggle(on, true);
                string token = stored();
                Check(UserSettings.IsToken(token) && token.Length == 32 && m.Format(m.Find("_apiToken")) == token, "api: switching on makes a token and shows it", "");
                m.SetToggle(on, false); m.SetToggle(on, true);
                Check(stored() == token, "api: the token survives off and on", "");
                Check(!UserSettings.IsToken(null) && !UserSettings.IsToken("short") && !UserSettings.IsToken("0123456789abcde\"") && !UserSettings.IsToken(new string('a', 65)), "api: unusable tokens refused", "");

                bool paused = false; var log = new List<string>();
                Func<Dictionary<string, object>> status = () => new Dictionary<string, object> { { "version", "v9" }, { "wled_configured", true },
                    { "output_enabled", true }, { "power", "unknown->assume_on" }, { "paused", paused }, { "send_fps", 25.0 }, { "backend", "video_plane" } };
                var web = new WebSettings(dir, Path.Combine(dir, UserSettings.DefaultsFileName), status);
                var api = new WebApi(token, web, status, p => paused = p, x => { lock (log) log.Add(x); });
                w = WebPanel.Start(0, null, web, x => { }, api);
                int port = w.Port; string ok = "Bearer " + token, a = "/api/ambilight", c = "/api/capture", s = "/api/status";
                Func<string, string> code = r => r.Length > 12 ? r.Substring(9, 3) : r;

                string all = "";
                foreach (string t in new[] { null, "", "Bearer", "Bearer ", "Bearer " + token.Substring(1), "Bearer " + token + "0", token, "Basic " + token })
                    all += code(Api(port, "GET", s, t)) + code(Api(port, "POST", a, t, "{\"enabled\":false}")) + code(Api(port, "POST", c, t, "{\"paused\":true}"));
                Check(all.Replace("401", "") == "" && m.GetToggle(m.Find("outputEnabled")) && !paused, "api: nothing without the right token", all);

                string r1 = Api(port, "GET", s, ok);
                Check(code(r1) == "200" && r1.Contains("\"outputEnabled\":true") && r1.Contains("\"capturePaused\":false") && r1.Contains("\"wledConfigured\":true") &&
                      r1.Contains("\"powerState\":\"unknown\"") && r1.Contains("\"version\":\"v9\"") && !r1.Contains(token), "api: status", r1);
                r1 = Api(port, "POST", a, ok, "{\"enabled\": false}");
                m.Sync();
                Check(code(r1) == "200" && r1.Contains("\"outputEnabled\":false") && !m.GetToggle(m.Find("outputEnabled")), "api: off is stored and answered at once", r1);
                DateTime before = File.GetLastWriteTimeUtc(file); System.Threading.Thread.Sleep(20);
                Check(code(Api(port, "POST", a, ok, "{\"enabled\":false}")) == "200" && File.GetLastWriteTimeUtc(file) == before, "api: off again writes nothing", "");
                Check(Api(port, "POST", a, "bearer " + token, "{\"enabled\":true}").Contains("\"outputEnabled\":true"), "api: on again", "");
                string text = File.ReadAllText(file);
                Check(Api(port, "POST", c, ok, "{\"paused\":true}").Contains("\"capturePaused\":true") && paused &&
                      Api(port, "POST", c, ok, "{\"paused\":false}").Contains("\"capturePaused\":false") && !paused && File.ReadAllText(file) == text, "api: pause and resume, never stored", "");

                all = "";
                foreach (string b in new[] { "", "x", "[]", "{}", "{\"enabled\":1}", "{\"enabled\":\"false\"}", "{\"enabled\":null}", "{\"paused\":false}", "{\"enabled\":false", "enabled=false" })
                    all += code(Api(port, "POST", a, ok, b));
                Check(all.Replace("400", "") == "" && File.ReadAllText(file) == text, "api: wrong bodies refused", all);
                Check(code(Api(port, "GET", a, ok)) == "405" && code(Api(port, "POST", s, ok)) == "405" && code(Api(port, "GET", "/api/x", ok)) == "404", "api: wrong method or address", "");
                Check(code(Http(port, Get("/", null))) == "404" && code(Http(port, PostPin("012345"))) == "404" && code(Api(port, "GET", "/values.json", ok)) == "404",
                      "api: with the panel off there is no page, no login and no settings", "");
                lock (log) Check(log.Count == 5 && !string.Join("", log).Contains(token), "api: changes are logged, the token never", log.Count.ToString());
                w.Stop();

                w = WebPanel.Start(0, "012345", web, x => { }, api);
                port = w.Port;
                string cookie = CookieOf(Http(port, PostPin("012345")));
                Check(code(Api(port, "GET", s, ok)) == "200" && code(Http(port, Get(s, cookie))) == "401" && code(Api(port, "GET", "/values.json", ok, "", "192.168.1.20")) == "401",
                      "api: PIN and token open only their own part", "");
                w.Stop();
                w = WebPanel.Start(0, "012345", web, x => { });
                Check(code(Api(w.Port, "GET", s, ok, "", "192.168.1.20")) == "401", "api: off while the panel is on", "");
                cookie = CookieOf(Http(w.Port, PostPin("012345")));
                w.SetApi(api); string swOn = code(Api(w.Port, "GET", s, ok));
                w.SetApi(null); string swOff = code(Api(w.Port, "GET", s, ok, "", "192.168.1.20"));
                Check(swOn == "200" && swOff == "401" && code(Http(w.Port, Get("/values.json", cookie))) == "200", "api: switching it leaves the browser logged in", swOn + swOff);
                m.RenewApiToken();
                Check(stored() != token && UserSettings.IsToken(stored()), "api: new token", "");
            }
            finally { if (w != null) w.Stop(); ConfigFile.SetUser(null); try { Directory.Delete(dir, true); } catch { } }
        }

        // ---------------------------------------------------------------- MQTT, against a broker of a few lines

        sealed class FakeBroker : IDisposable
        {
            readonly System.Net.Sockets.TcpListener _l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            System.Net.Sockets.NetworkStream _c;
            readonly byte _answer;
            public readonly List<string> Got = new List<string>();      // "topic payload", CONNECT, SUBSCRIBE, DISCONNECT
            public readonly Dictionary<string, string> Kept = new Dictionary<string, string>(StringComparer.Ordinal);
            public int Port, Connections;

            public FakeBroker(byte answer = 0)
            {
                _answer = answer;
                _l.Start();
                Port = ((System.Net.IPEndPoint)_l.LocalEndpoint).Port;
                new System.Threading.Thread(() => { try { while (true) Serve(); } catch { } }) { IsBackground = true }.Start();
            }

            void Serve()
            {
                using (var t = _l.AcceptTcpClient())
                    try
                    {
                        _c = t.GetStream();
                        while (true)
                        {
                            int type = _c.ReadByte(), n = 0, b, sh = 0;
                            if (type < 0) return;
                            do { b = _c.ReadByte(); n |= (b & 127) << sh; sh += 7; } while (b > 127);
                            var p = new byte[n];
                            for (int at = 0; at < n;) at += _c.Read(p, at, n - at);
                            string s = Encoding.UTF8.GetString(p);
                            lock (Got)
                            {
                                if (type == 0x10) { Got.Add("CONNECT " + s); Connections++; _c.Write(new byte[] { 0x20, 2, 0, _answer }); }
                                else if (type == 0x82) { Got.Add("SUBSCRIBE " + s.Substring(4, n - 5)); _c.Write(new byte[] { 0x90, 3, p[0], p[1], 0 }); }
                                else if (type == 0xC0) _c.Write(new byte[] { 0xD0, 0 });
                                else if (type == 0xE0) Got.Add("DISCONNECT");
                                else if (type >> 4 == 3)
                                {
                                    int len = p[0] << 8 | p[1];
                                    string topic = Encoding.UTF8.GetString(p, 2, len), text = Encoding.UTF8.GetString(p, 2 + len, n - 2 - len);
                                    Got.Add(topic + " " + text);
                                    if ((type & 1) != 0) Kept[topic] = text;
                                }
                            }
                        }
                    }
                    catch (Exception e) when (e is IOException || e is ObjectDisposedException) { }   // Drop() closes it under us
            }

            public void Tell(string topic, string text, bool retained = false)
            {
                byte[] t = Encoding.UTF8.GetBytes(topic), x = Encoding.UTF8.GetBytes(text);
                var b = new List<byte> { (byte)(retained ? 0x31 : 0x30) };
                int n = 2 + t.Length + x.Length;
                do { b.Add((byte)(n % 128 | (n > 127 ? 128 : 0))); n /= 128; } while (n > 0);
                b.Add(0); b.Add((byte)t.Length); b.AddRange(t); b.AddRange(x);
                _c.Write(b.ToArray());
            }

            public string Last(string topic) { string s; lock (Got) return Kept.TryGetValue(topic, out s) ? s : ""; }
            public void Drop() { _c.Close(); }
            public void Dispose() { _l.Stop(); try { _c.Close(); } catch { } }
        }

        static bool Soon(Func<bool> f, int ms = 4000)
        {
            for (int t = 0; t < ms; t += 20) { if (f()) return true; System.Threading.Thread.Sleep(20); }
            return f();
        }

        static void MqttTests()
        {
            string dir = Path.Combine(Path.GetTempPath(), "amb-mqtt-" + Guid.NewGuid().ToString("N")), file = Path.Combine(dir, UserSettings.FileName);
            string defaults = Path.Combine(dir, UserSettings.DefaultsFileName);
            MqttBridge b = null;
            var log = new List<string>();
            try
            {
                var m = new SettingsModel(dir, defaults);
                Func<string, string> stored = k => { object v; return UserSettings.Read(file).TryGetValue(k, out v) ? Convert.ToString(v, CultureInfo.InvariantCulture) : null; };
                Check(!m.GetToggle(m.Find(SettingsModel.MqttKey)) && stored("mqttId") == null, "mqtt: off by default", "");
                m.SetToggle(m.Find(SettingsModel.MqttKey), true);
                string id = stored("mqttId");
                m.SetToggle(m.Find(SettingsModel.MqttKey), false); m.SetToggle(m.Find(SettingsModel.MqttKey), true);
                Check(UserSettings.IsMqttId(id) && stored("mqttId") == id, "mqtt: switching on makes an id that stays", id);
                Check(!UserSettings.IsMqttId("a/b") && !UserSettings.IsMqttId("#") && !UserSettings.IsMqttId("") && UserSettings.IsMqttId("tv"), "mqtt: unusable ids refused", "");

                var web = new WebSettings(dir, defaults, () => new Dictionary<string, object>());
                const string pw = "Pa \u00df\"\\w0rt";
                Check(web.Set("mqttPassword", pw) == null && stored("mqttPassword") == pw && !web.Values().Contains("w0rt") && web.Values().Contains("\"mqttPassword\":[\"\",\"Set\""),
                      "mqtt: the panel stores the password and never shows it", "");
                Check(web.Set("mqttUser", " x") != null && web.Set("mqttUser", "a\nb") != null && web.Set("mqttUser", new string('a', 129)) != null && web.Set("mqttUser", "amb") == null,
                      "mqtt: unusable names refused", "");
                Check(web.Set("mqttHost", "8.8.8.8") != null && MqttBridge.Problem(new MqttBridge.Options { Host = "8.8.8.8" }) != "" &&
                      MqttBridge.Problem(new MqttBridge.Options { Host = "" }) != "" && MqttBridge.Problem(new MqttBridge.Options { Host = "192.168.1.2" }) == "",
                      "mqtt: only a broker in the home network", "");

                bool paused = false, on = true;
                Func<Dictionary<string, object>> status = () => new Dictionary<string, object> { { "version", "v9" }, { "wled_configured", true }, { "output_enabled", on },
                    { "power", "on" }, { "paused", paused }, { "send_fps", 25.0 }, { "backend", "video_plane" }, { "web_url", "http://192.168.1.20:8790" } };
                string root = "tizenambilightzen/" + id + "/", disc = "homeassistant/device/tizenambilightzen_" + id + "/config";
                using (var br = new FakeBroker())
                {
                    b = MqttBridge.Start(new MqttBridge.Options { Host = "127.0.0.1", Port = br.Port, User = "amb", Password = pw, Id = id },
                                         new WebSettings(dir, defaults, null), status, p => paused = p, x => { lock (log) log.Add(x); });
                    Check(Soon(() => br.Last(root + "availability") == "online") && Soon(() => b.State == "Connected."), "mqtt: connects", b.State);
                    string d = br.Last(disc), s = br.Last(root + "state");
                    lock (br.Got)
                    {
                        Check(br.Got[0].Contains("offline") && br.Got[0].Contains(root + "availability") && br.Got[0].EndsWith(pw), "mqtt: login and last will", "");
                        Check(br.Got[1] == "SUBSCRIBE " + root + "set/+" && br.Got[2].StartsWith(disc) && br.Got[br.Got.Count - 1] == root + "availability online",
                              "mqtt: device first, available last", string.Join("|", br.Got.ConvertAll(x => x.Substring(0, Math.Min(30, x.Length)))));
                    }
                    string missing = "", leaked = "";
                    foreach (var c in m.Categories)
                        foreach (var it in c.Items)
                        {
                            bool there = d.Contains("/set/" + it.Key.TrimStart('_') + "\"");
                            bool access = it.Kind == ItemKind.Ip || it.Kind == ItemKind.Pin || it.Kind == ItemKind.Text || it.Key == "webPanel" || it.Key == "apiEnabled" ||
                                          it.Key.StartsWith("mqtt") || it.Key == SettingsModel.AdvancedKey || it.Kind == ItemKind.Info || it.Kind == ItemKind.Action;
                            if (there && access) leaked += it.Key + " ";
                            if (!there && !access) missing += it.Key + " ";
                        }
                    Check(missing == "" && leaked == "", "mqtt: every light setting, no access setting", "missing " + missing + "leaked " + leaked);
                    Check(!d.Contains("w0rt") && !s.Contains("mqtt") && !s.Contains("wledIp") && !d.Contains("8790"), "mqtt: no secret and no panel address goes out", "");

                    foreach (string k in new[] { "wledIp", "webPanel", "webPin", "apiEnabled", "mqttEnabled", "mqttHost", "mqttPassword", "_reset", "reset", "advanced", "nonsense", "" })
                        br.Tell(root + "set/" + k, "1");
                    br.Tell(root + "set/gamma", "9"); br.Tell(root + "set/hdr", "ON"); br.Tell(root + "set/colourPreset", "Loud"); br.Tell(root + "set/paused", "x");
                    br.Tell(root + "set/hdr", "0", true);                       // retained: an old one
                    br.Tell(root + "set/bars", new string('0', 5000));          // too long, read past
                    br.Tell(root + "set/yellowFix", "0.2"); br.Tell(root + "set/yellowFix", "0.35");
                    br.Tell(root + "set/colourPreset", "Vivid");
                    Check(Soon(() => stored("colourPreset") == "2" && stored("yellowFix") == "0.35"), "mqtt: values are stored, the newest wins", "");
                    Check(stored("webPanel") == null && stored("webPin") == null && stored("wledIp") == null && stored("apiEnabled") == null && stored("gamma") == null && stored("hdr") == null &&
                          stored("bars") == null && stored("mqttEnabled") == "1" && !paused, "mqtt: access, wrong and retained values change nothing", "");
                    Check(Soon(() => { string x = br.Last(root + "state"); return x.Contains("\"colourPreset\":\"Vivid\"") && x.Contains("\"gamma\":1.3") && x.Contains("\"dim\":[\"adaptiveGamma\""); }),
                          "mqtt: the state shows the style's values and which have no effect", br.Last(root + "state"));
                    DateTime at = File.GetLastWriteTimeUtc(file);
                    br.Tell(root + "set/yellowFix", "0.35"); br.Tell(root + "set/colourPreset", "Vivid"); br.Tell(root + "set/outputEnabled", "1"); br.Tell(root + "set/paused", "1");
                    Check(Soon(() => br.Last(root + "status").Contains("\"paused\":1")) && paused && File.GetLastWriteTimeUtc(file) == at, "mqtt: pause works, repeated values write nothing", br.Last(root + "status"));
                    br.Tell(root + "set/paused", "0");
                    m.Sync(); m.SetNumber(m.Find("ledCount"), 60);
                    Check(Soon(() => br.Last(root + "state").Contains("\"ledCount\":60")) && br.Last(disc).Contains("\"max\":59,"), "mqtt: a change on the TV arrives, ranges too", "");
                    br.Tell(root + "set/smoothTest", "Chaser (Streaming)");
                    Check(Soon(() => b.Beat(DateTime.UtcNow) == "smooth:2") && stored("smoothTest") == null, "mqtt: test pattern", b.Beat(DateTime.UtcNow));
                    br.Tell(root + "set/smoothTest", "Off");
                    Check(Soon(() => b.Beat(DateTime.UtcNow) == null), "mqtt: test pattern off", "");

                    // two threads, one file: neither may lose the other's change
                    for (int i = 0; i < 30; i++) { br.Tell(root + "set/mapOffset", i.ToString()); web.Set("whiteB", i % 2 == 0 ? "0.8" : "0.9"); web.Set("staleMs", i.ToString()); System.Threading.Thread.Sleep(7); }
                    Check(Soon(() => stored("mapOffset") == "29") && stored("whiteB") == "0.9" && stored("staleMs") == "29000", "mqtt: panel and MQTT at once lose nothing", File.ReadAllText(file).Replace("\n", ""));

                    br.Drop();
                    Check(Soon(() => b.State != "Connected.", 3000), "mqtt: notices a lost connection", b.State);
                    Check(Soon(() => br.Connections == 2 && b.State == "Connected.", 9000), "mqtt: comes back by itself", b.State);
                    b.Stop();
                    Check(Soon(() => b.Done) && br.Last(root + "availability") == "offline" && br.Got[br.Got.Count - 1] == "DISCONNECT", "mqtt: says goodbye", "");
                }
                using (var br = new FakeBroker(5))
                {
                    b = MqttBridge.Start(new MqttBridge.Options { Host = "127.0.0.1", Port = br.Port, User = "amb", Password = "x", Id = id }, new WebSettings(dir, defaults, null), status, p => { }, x => { });
                    Check(Soon(() => b.State.Contains("user name or password")), "mqtt: wrong password is named", b.State);
                    b.Stop();
                    Check(Soon(() => b.Done, 1000), "mqtt: stops while waiting to try again", "");
                }
                lock (log) Check(!string.Join("", log).Contains("w0rt"), "mqtt: the password is never logged", "");
            }
            finally { if (b != null) b.Stop(); try { Directory.Delete(dir, true); } catch { } }
        }

        /// <summary>The WLED search reads answers from any device on the network.</summary>
        static void MdnsParse()
        {
            byte[] q = WledSearch.Query(WledSearch.Service, true);
            Check(WledSearch.Parse(q, q.Length, "10.0.0.2") == null, "mdns: a question is no answer", "");
            var b = new List<byte>(q);
            b[2] = 0x84; b[7] = 1; b[11] = 3;                                       // 1 answer, 3 additional
            Action<int[], int, byte[]> rr = (name, type, data) =>
            {
                foreach (int x in name) b.Add((byte)x);
                b.AddRange(new byte[] { 0, (byte)type, 0x80, 1, 0, 0, 0, 120, 0, (byte)data.Length });
                b.AddRange(data);
            };
            int inst = b.Count + 12;
            rr(new[] { 0xC0, 12 }, 12, new byte[] { 2, (byte)'t', (byte)'v', 0xC0, 12 });
            int host = b.Count + 18;
            rr(new[] { 0xC0, inst }, 33, new byte[] { 0, 0, 0, 0, 0, 80, 1, (byte)'h', 0 });
            rr(new[] { 0xC0, host }, 1, new byte[] { 10, 0, 0, 9 });
            rr(new[] { 0xC0, inst }, 16, System.Text.Encoding.ASCII.GetBytes("\x08mac=a1b2"));
            byte[] m = b.ToArray();
            var l = WledSearch.Parse(m, m.Length, "10.0.0.2");
            Check(l != null && l.Count == 1 && l[0].Name == "tv" && l[0].Ip == "10.0.0.9" && l[0].Sender == "10.0.0.2" && l[0].Mac == "a1b2",
                  "mdns: name, address and id are read", l == null || l.Count == 0 ? "nothing" : l[0].Name + " " + l[0].Ip + " " + l[0].Mac);
            Func<string, string, int> near = (a, k) => WledSearch.Neighbours(System.Net.IPAddress.Parse(a), System.Net.IPAddress.Parse(k)).Count;
            Check(near("192.168.1.20", "255.255.255.0") == 253 && near("172.20.10.3", "255.255.255.240") == 13 && near("10.1.2.3", "255.0.0.0") == 253 &&
                  near("8.8.8.8", "255.255.255.0") == 0, "search: only the own home network is asked", "");
            var w = WledSearch.Info("HTTP/1.1 200 OK\r\n\r\n{\"ver\":\"0.15.0\",\"leds\":{\"count\":68},\"name\":\"TV\",\"udpport\":21324,\"brand\":\"WLED\",\"mac\":\"a1b2\"}", "10.0.0.9");
            Check(w != null && w.Name == "TV" && w.Mac == "a1b2" && WledSearch.Info("<html>router \"ver\"</html>", "x") == null &&
                  WledSearch.Info("{\"ver\":\"1\",\"name\":\"x\"}", "x") == null, "search: WLED is told from other devices", "");
            string bad = null;
            var rnd = new Random(5);
            for (int i = 0; i < 20000 && bad == null; i++)
            {
                var c = (byte[])m.Clone();
                for (int k = rnd.Next(1, 5); k > 0; k--) c[rnd.Next(4, c.Length)] = (byte)rnd.Next(256);
                try { WledSearch.Parse(c, rnd.Next(c.Length + 1), "x"); }
                catch (Exception e) { bad = e.GetType().Name; }
            }
            Check(bad == null, "mdns: broken answers do no harm", bad ?? "");
        }
    }
}
