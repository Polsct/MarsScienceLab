// Runtime shortest-path C-space planner for the Perseverance Sample Handling Arm (SHA).
// Global multi-branch Viterbi DP + 16-neighbor fine-grid A*
// + visibility string-pulling + adaptive shallow/deep transfer lift.
using System.Collections.Generic;
using UnityEngine;

namespace MSLPerseverance
{
    internal class ShaStep
    {
        public string label;
        public float lift, shoulder, elbow, hold;
    }

    internal class ShaOpSpec
    {
        public string label;
        public Vector2 target;
        public float lift, hold;
        public int payload;
        public ShaOpSpec(string l, Vector2 t, float lf, float h, int p)
        {
            label = l; target = t; lift = lf; hold = h; payload = p;
        }
    }

    internal class ShaPlanner
    {
        public const int PAYLOAD_EMPTY = 0, PAYLOAD_COVER = 1, PAYLOAD_TUBE = 2;

        public Vector2 shoulder, zax;
        public float l1, l2, th10Rad, th20Rad, shMin, shMax, elMin, elMax;
        public float liftCarousel, liftStation, liftProcess, liftSeal, liftCover, liftEmpty, liftCoverTransit, liftTubeTransit;
        public float bayX0, bayY0, bayX1, bayY1;
        public Vector3 dropoffPos;
        public Vector2[] opening;
        public readonly Dictionary<string, Vector2> stations = new Dictionary<string, Vector2>();

        const float GRID_STEP = 3f;
        const float LINE_STEP = 0.25f;
        int nSh, nEl;
        bool[,] gridShallow, gridDeep;
        bool gridsBuilt;

        // Hotspot 16: PlanSequence's Viterbi DP re-plans the same legs over and over (the same
        // station pairs recur across ops, sequences and demo runs), and every PlanPlanar call
        // used to allocate its ~14k-cell gScore/prev arrays and the heap fresh. Waypoints are a
        // pure function of (q0, q1, shallow), so they are cached per pair and the A* scratch
        // arrays and heap are reused. The lift / time selection in PlanLeg is recomputed from
        // the cached waypoints (tr / lr are module fields and may change between runs).
        struct LegKey : System.IEquatable<LegKey>
        {
            public readonly float x0, y0, x1, y1;
            public readonly bool shallow;
            public LegKey(float a, float b, float c, float d, bool s) { x0 = a; y0 = b; x1 = c; y1 = d; shallow = s; }
            public bool Equals(LegKey k) { return x0 == k.x0 && y0 == k.y0 && x1 == k.x1 && y1 == k.y1 && shallow == k.shallow; }
            public override bool Equals(object o) { return o is LegKey && Equals((LegKey)o); }
            public override int GetHashCode()
            {
                unchecked
                {
                    int h = 17;
                    h = h * 31 + x0.GetHashCode();
                    h = h * 31 + y0.GetHashCode();
                    h = h * 31 + x1.GetHashCode();
                    h = h * 31 + y1.GetHashCode();
                    return h * 31 + (shallow ? 1 : 0);
                }
            }
        }
        readonly Dictionary<LegKey, List<Vector2>> legCache = new Dictionary<LegKey, List<Vector2>>();
        float[] gScoreBuf;
        int[] prevBuf;
        readonly List<HeapItem> heapBuf = new List<HeapItem>(256);

        static readonly int[] dI = new int[] { -1, 1, 0, 0, -1, -1, 1, 1, -2, -2, 2, 2, -1, -1, 1, 1 };
        static readonly int[] dJ = new int[] { 0, 0, -1, 1, -1, 1, -1, 1, -1, 1, -1, 1, -2, 2, -2, 2 };
        static readonly float[] dCost = new float[16];
        static ShaPlanner()
        {
            for (int k = 0; k < 16; k++)
            {
                int ai = Mathf.Abs(dI[k]), aj = Mathf.Abs(dJ[k]);
                dCost[k] = (Mathf.Max(ai, aj) + .015f * Mathf.Min(ai, aj)) * GRID_STEP;
            }
        }


        public static ShaPlanner Load(ConfigNode n)
        {
            ShaPlanner p = new ShaPlanner();
            p.shoulder = MSL.Modules.V2(n.GetValue("shoulder")); p.zax = MSL.Modules.V2(n.GetValue("zax"));
            p.l1 = MSL.Modules.Number(n.GetValue("l1")); p.l2 = MSL.Modules.Number(n.GetValue("l2"));
            p.th10Rad = MSL.Modules.Number(n.GetValue("th10")) * Mathf.Deg2Rad;
            p.th20Rad = MSL.Modules.Number(n.GetValue("th20")) * Mathf.Deg2Rad;
            p.shMin = MSL.Modules.Number(n.GetValue("shMin")); p.shMax = MSL.Modules.Number(n.GetValue("shMax"));
            p.elMin = MSL.Modules.Number(n.GetValue("elMin")); p.elMax = MSL.Modules.Number(n.GetValue("elMax"));
            p.liftCarousel = MSL.Modules.Number(n.GetValue("liftCarousel"));
            p.liftStation = MSL.Modules.Number(n.GetValue("liftStation"));
            p.liftProcess = n.HasValue("liftProcess") ? MSL.Modules.Number(n.GetValue("liftProcess")) : p.liftStation;
            p.liftSeal = n.HasValue("liftSeal") ? MSL.Modules.Number(n.GetValue("liftSeal")) : p.liftProcess;
            p.liftCover = MSL.Modules.Number(n.GetValue("liftCover"));
            p.liftEmpty = MSL.Modules.Number(n.GetValue("liftEmpty"));
            p.liftCoverTransit = MSL.Modules.Number(n.GetValue("liftCoverTransit"));
            p.liftTubeTransit = MSL.Modules.Number(n.GetValue("liftTubeTransit"));
            string[] bb = n.GetValue("bayBounds").Split(',');
            p.bayX0 = MSL.Modules.Number(bb[0]); p.bayY0 = MSL.Modules.Number(bb[1]); p.bayX1 = MSL.Modules.Number(bb[2]); p.bayY1 = MSL.Modules.Number(bb[3]);
            p.dropoffPos = MSL.Modules.Vec(n.GetValue("dropoffPosition"));
            string[] opParts = n.GetValue("opening").Split(';');
            List<Vector2> op = new List<Vector2>(opParts.Length);
            for (int i = 0; i < opParts.Length; i++) { if (opParts[i].Trim().Length > 0) op.Add(MSL.Modules.V2(opParts[i])); }
            p.opening = op.ToArray();
            foreach (ConfigNode sn in n.GetNodes("STATION"))
                p.stations[sn.GetValue("name")] = MSL.Modules.V2(sn.GetValue("pos"));
            p.nSh = Mathf.FloorToInt((p.shMax - p.shMin) / GRID_STEP) + 1;
            p.nEl = Mathf.FloorToInt((p.elMax - p.elMin) / GRID_STEP) + 1;
            return p;
        }

        internal void FK(float shDeg, float elDeg, out Vector2 eb, out Vector2 ee)
        {
            float t1 = th10Rad + shDeg * Mathf.Deg2Rad;
            float t2 = t1 + th20Rad + elDeg * Mathf.Deg2Rad;
            eb = new Vector2(shoulder.x + l1 * Mathf.Cos(t1), shoulder.y + l1 * Mathf.Sin(t1));
            ee = new Vector2(eb.x + l2 * Mathf.Cos(t2), eb.y + l2 * Mathf.Sin(t2));
        }

        float EdgeRoom(Vector2 pt)
        {
            float bestSq = 1e18f; bool inside = false;
            int n = opening.Length;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                Vector2 a = opening[j], b = opening[i];
                if (((a.y > pt.y) != (b.y > pt.y)) && (pt.x < a.x + (pt.y - a.y) * (b.x - a.x) / (b.y - a.y))) inside = !inside;
                float dx = b.x - a.x, dy = b.y - a.y, l2s = dx * dx + dy * dy;
                float t = l2s < 1e-12f ? 0f : Mathf.Clamp01(((pt.x - a.x) * dx + (pt.y - a.y) * dy) / l2s);
                float qx = a.x + t * dx - pt.x, qy = a.y + t * dy - pt.y;
                float d2 = qx * qx + qy * qy;
                if (d2 < bestSq) bestSq = d2;
            }
            float d = Mathf.Sqrt(bestSq);
            return inside ? d : -d;
        }

        internal static float SegDist(Vector2 a, Vector2 b, Vector2 p)
        {
            float vx = b.x - a.x, vy = b.y - a.y, l2s = vx * vx + vy * vy;
            float t = l2s < 1e-12f ? 0f : Mathf.Clamp01(((p.x - a.x) * vx + (p.y - a.y) * vy) / l2s);
            float dx = a.x + t * vx - p.x, dy = a.y + t * vy - p.y;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        internal bool PoseClear(float shDeg, float elDeg, bool shallow)
        {
            Vector2 eb, ee; FK(shDeg, elDeg, out eb, out ee);
            if (eb.x < 799f || eb.x > 981f || eb.y < 127f || eb.y > 537f) return false;
            if (ee.x < 807f || ee.x > 977f || ee.y < 131f || ee.y > 533f) return false;
            if ((ee - zax).sqrMagnitude < 34f * 34f) return false;
            if ((eb - zax).sqrMagnitude < 50f * 50f) return false;
            if (SegDist(shoulder, eb, zax) < 33.5f) return false;
            if (SegDist(eb, ee, zax) < 30f) return false;
            float rmEE = EdgeRoom(ee);
            if (rmEE < (shallow ? 20f : 13.5f)) return false;
            if (shallow)
            {
                if (EdgeRoom(eb) < 20.5f) return false;
                if (eb.x < bayX0 + 21f || eb.x > bayX1 - 21f || eb.y < bayY0 + 21f || eb.y > bayY1 - 21f) return false;
            }
            return true;
        }

        bool LineValid(Vector2 q0, Vector2 q1, bool shallow)
        {
            float span = Mathf.Max(Mathf.Abs(q1.x - q0.x), Mathf.Abs(q1.y - q0.y));
            int stepsN = Mathf.Max(2, Mathf.CeilToInt(span / LINE_STEP));
            for (int k = 0; k <= stepsN; k++)
            {
                float u = (float)k / stepsN;
                if (!PoseClear(q0.x + (q1.x - q0.x) * u, q0.y + (q1.y - q0.y) * u, shallow)) return false;
            }
            return true;
        }

        static float PlanarCost(Vector2 a, Vector2 b, float tr)
        {
            float ds = Mathf.Abs(b.x - a.x), de = Mathf.Abs(b.y - a.y);
            return (Mathf.Max(ds, de) + .015f * Mathf.Min(ds, de)) / tr;
        }

        void EnsureGrids()
        {
            if (gridsBuilt) return;
            gridShallow = new bool[nSh, nEl];
            gridDeep = new bool[nSh, nEl];
            for (int i = 0; i < nSh; i++)
            {
                float sh = shMin + i * GRID_STEP;
                for (int j = 0; j < nEl; j++)
                {
                    float el = elMin + j * GRID_STEP;
                    bool d = PoseClear(sh, el, false);
                    gridDeep[i, j] = d;
                    gridShallow[i, j] = d && PoseClear(sh, el, true);
                }
            }
            gridsBuilt = true;
        }

        List<Vector2> ValidBranches(Vector2 target, bool isHome)
        {
            List<Vector2> sols = new List<Vector2>();
            if (isHome) { sols.Add(Vector2.zero); return sols; }
            float dx = target.x - shoulder.x, dy = target.y - shoulder.y, d = Mathf.Sqrt(dx * dx + dy * dy);
            if (d > l1 + l2 - 1e-4f || d < Mathf.Abs(l1 - l2) + 1e-4f) return sols;
            float cosA = Mathf.Clamp((l1 * l1 + d * d - l2 * l2) / (2f * l1 * d), -1f, 1f);
            float alpha = Mathf.Acos(cosA), phi = Mathf.Atan2(dy, dx);
            for (int s = -1; s <= 1; s += 2)
            {
                float t1 = phi + s * alpha;
                float ex = shoulder.x + l1 * Mathf.Cos(t1), ey = shoulder.y + l1 * Mathf.Sin(t1);
                float t2w = Mathf.Atan2(target.y - ey, target.x - ex);
                float shRaw = (t1 - th10Rad) * Mathf.Rad2Deg;
                float elRaw = ((t2w - t1) - th20Rad) * Mathf.Rad2Deg;
                List<float> shs = WrapInLim(shRaw, shMin, shMax);
                List<float> els = WrapInLim(elRaw, elMin, elMax);
                for (int a = 0; a < shs.Count; a++)
                    for (int b = 0; b < els.Count; b++)
                    {
                        float sv = shs[a], ev = els[b];
                        if (PoseClear(sv, ev, true) && PoseClear(sv, ev, false))
                            sols.Add(new Vector2(sv, ev));
                    }
            }
            return sols;
        }

        static List<float> WrapInLim(float deg, float lo, float hi)
        {
            List<float> res = new List<float>();
            float m = (deg - lo) % 360f; if (m < 0f) m += 360f;
            float a = lo + m;
            while (a <= hi + 1e-4f) { if (a >= lo - 1e-4f) res.Add(Mathf.Clamp(a, lo, hi)); a += 360f; }
            return res;
        }

        bool NearestGrid(Vector2 q, bool shallow, out int bi, out int bj)
        {
            bool[,] g = shallow ? gridShallow : gridDeep;
            int i0 = Mathf.RoundToInt((q.x - shMin) / GRID_STEP);
            int j0 = Mathf.RoundToInt((q.y - elMin) / GRID_STEP);
            bi = -1; bj = -1; float best = 1e18f;
            for (int rad = 0; rad <= 4; rad++)
            {
                for (int di = -rad; di <= rad; di++)
                    for (int dj = -rad; dj <= rad; dj++)
                    {
                        int i = i0 + di, j = j0 + dj;
                        if (i < 0 || i >= nSh || j < 0 || j >= nEl || !g[i, j]) continue;
                        Vector2 qq = new Vector2(shMin + i * GRID_STEP, elMin + j * GRID_STEP);
                        float t = Mathf.Max(Mathf.Abs(qq.x - q.x), Mathf.Abs(qq.y - q.y));
                        if (t < best && LineValid(q, qq, shallow)) { best = t; bi = i; bj = j; }
                    }
                if (bi >= 0) return true;
            }
            return false;
        }

        List<Vector2> StringPull(List<Vector2> raw, bool shallow)
        {
            List<Vector2> pts = new List<Vector2>(); pts.Add(raw[0]);
            int idx = 0, n = raw.Count;
            while (idx < n - 1)
            {
                int nxt = n - 1;
                while (nxt > idx + 1 && !LineValid(raw[idx], raw[nxt], shallow)) nxt--;
                pts.Add(raw[nxt]); idx = nxt;
            }
            if (pts.Count >= 3)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    bool changed = false;
                    int i = 0;
                    while (i + 2 < pts.Count)
                    {
                        Vector2 a = pts[i], b = pts[i + 1], c = pts[i + 2];
                        if (LineValid(a, c, shallow)) { pts.RemoveAt(i + 1); changed = true; continue; }
                        Vector2 m = (a + c) * .5f, bestB = b;
                        float lo = 0f, hi = 1f;
                        for (int it = 0; it < 5; it++)
                        {
                            float mid = .5f * (lo + hi);
                            Vector2 cand = b + (m - b) * mid;
                            if (LineValid(a, cand, shallow) && LineValid(cand, c, shallow)) { bestB = cand; lo = mid; }
                            else hi = mid;
                        }
                        if ((bestB - b).sqrMagnitude > 1e-6f) { pts[i + 1] = bestB; changed = true; }
                        i++;
                    }
                    if (!changed) break;
                }
            }
            pts.RemoveAt(0);
            return pts;
        }

        // Min-heap for A*
        struct HeapItem { public float f; public int node; }
        static void HeapPush(List<HeapItem> h, HeapItem x)
        {
            h.Add(x); int i = h.Count - 1;
            while (i > 0) { int p = (i - 1) >> 1; if (h[p].f <= h[i].f) break; HeapItem t = h[p]; h[p] = h[i]; h[i] = t; i = p; }
        }
        static HeapItem HeapPop(List<HeapItem> h)
        {
            HeapItem top = h[0]; int last = h.Count - 1; h[0] = h[last]; h.RemoveAt(last);
            int i = 0, n = h.Count;
            while (true)
            {
                int l = i * 2 + 1, r = l + 1, s = i;
                if (l < n && h[l].f < h[s].f) s = l;
                if (r < n && h[r].f < h[s].f) s = r;
                if (s == i) break;
                HeapItem t = h[i]; h[i] = h[s]; h[s] = t; i = s;
            }
            return top;
        }

        List<Vector2> PlanPlanar(Vector2 q0, Vector2 q1, bool shallow, float tr, out float timeSec)
        {
            if (Mathf.Max(Mathf.Abs(q1.x - q0.x), Mathf.Abs(q1.y - q0.y)) < 1e-3f) { timeSec = 0f; return new List<Vector2> { q1 }; }
            LegKey key = new LegKey(q0.x, q0.y, q1.x, q1.y, shallow);
            List<Vector2> cached;
            if (legCache.TryGetValue(key, out cached))
            {
                // cached leg: the waypoints are the same; the time is recomputed from them
                // (tr may differ from the run that planned it). null: the leg is unreachable.
                if (cached == null) { timeSec = 1e18f; return null; }
                timeSec = 0f;
                Vector2 walk = q0;
                for (int k = 0; k < cached.Count; k++) { timeSec += PlanarCost(walk, cached[k], tr); walk = cached[k]; }
                return cached;
            }
            if (LineValid(q0, q1, shallow))
            {
                timeSec = PlanarCost(q0, q1, tr);
                List<Vector2> straight = new List<Vector2> { q1 };
                legCache[key] = straight;
                return straight;
            }
            EnsureGrids();
            int si, sj, gi, gj;
            if (!NearestGrid(q0, shallow, out si, out sj) || !NearestGrid(q1, shallow, out gi, out gj)) { timeSec = 1e18f; legCache[key] = null; return null; }
            bool[,] g = shallow ? gridShallow : gridDeep;
            int total = nSh * nEl;
            // Hotspot 16: the A* scratch is reused (grown, never shrunk) instead of a fresh
            // ~14k-cell allocation per call
            if (gScoreBuf == null || gScoreBuf.Length < total) { gScoreBuf = new float[total]; prevBuf = new int[total]; }
            float[] gScore = gScoreBuf;
            int[] prev = prevBuf;
            for (int k = 0; k < total; k++) { gScore[k] = 1e18f; prev[k] = -1; }
            int startId = si * nEl + sj, goalId = gi * nEl + gj;
            gScore[startId] = 0f;
            List<HeapItem> pq = heapBuf;
            pq.Clear();
            HeapPush(pq, new HeapItem { f = Mathf.Max(Mathf.Abs(si - gi), Mathf.Abs(sj - gj)) * GRID_STEP, node = startId });
            bool found = false;
            while (pq.Count > 0)
            {
                HeapItem cur = HeapPop(pq);
                int u = cur.node;
                if (u == goalId) { found = true; break; }
                float gu = gScore[u];
                int ui = u / nEl, uj = u - ui * nEl;
                if (cur.f > gu + Mathf.Max(Mathf.Abs(ui - gi), Mathf.Abs(uj - gj)) * GRID_STEP + 1e-3f) continue;
                for (int k = 0; k < 16; k++)
                {
                    int di = dI[k], dj = dJ[k], vi = ui + di, vj = uj + dj;
                    if (vi < 0 || vi >= nSh || vj < 0 || vj >= nEl || !g[vi, vj]) continue;
                    if (Mathf.Abs(di) == 2 || Mathf.Abs(dj) == 2)
                    {
                        int mi1 = ui + (Mathf.Abs(di) == 2 ? di / 2 : 0), mj1 = uj + (Mathf.Abs(dj) == 2 ? dj / 2 : 0);
                        int mi2 = vi - (Mathf.Abs(di) == 2 ? di / 2 : 0), mj2 = vj - (Mathf.Abs(dj) == 2 ? dj / 2 : 0);
                        if (!g[mi1, mj1] || !g[mi2, mj2]) continue;
                    }
                    int v = vi * nEl + vj;
                    float ng = gu + dCost[k];
                    if (ng < gScore[v])
                    {
                        gScore[v] = ng; prev[v] = u;
                        float h = Mathf.Max(Mathf.Abs(vi - gi), Mathf.Abs(vj - gj)) * GRID_STEP;
                        HeapPush(pq, new HeapItem { f = ng + h, node = v });
                    }
                }
            }
            if (!found) { timeSec = 1e18f; legCache[key] = null; return null; }
            List<Vector2> raw = new List<Vector2>();
            raw.Add(q1);
            int curN = goalId;
            while (curN >= 0)
            {
                int ci = curN / nEl, cj = curN - ci * nEl;
                raw.Add(new Vector2(shMin + ci * GRID_STEP, elMin + cj * GRID_STEP));
                if (curN == startId) break;
                curN = prev[curN];
            }
            raw.Add(q0);
            raw.Reverse();
            List<Vector2> wps = StringPull(raw, shallow);
            legCache[key] = wps;
            float tot = 0f; Vector2 prevQ = q0;
            for (int k = 0; k < wps.Count; k++) { tot += PlanarCost(prevQ, wps[k], tr); prevQ = wps[k]; }
            timeSec = tot;
            return wps;
        }

        List<Vector2> PlanLeg(Vector2 q0, float lift0, Vector2 q1, float lift1, int payload, float tr, float lr, out float chosenLift, out float totalSec)
        {
            if (Mathf.Max(Mathf.Abs(q1.x - q0.x), Mathf.Abs(q1.y - q0.y)) < 1e-3f)
            {
                chosenLift = lift1; totalSec = Mathf.Abs(lift1 - lift0) / lr; return new List<Vector2>();
            }
            float bestSec = 1e18f; chosenLift = liftTubeTransit; List<Vector2> bestWps = null;
            int nCand = payload == PAYLOAD_TUBE ? 1 : 2;
            for (int c = 0; c < nCand; c++)
            {
                bool shallow = (payload != PAYLOAD_TUBE && c == 0);
                float lTr = payload == PAYLOAD_TUBE ? liftTubeTransit : (c == 0 ? (payload == PAYLOAD_EMPTY ? liftEmpty : liftCoverTransit) : liftTubeTransit);
                float tPl;
                List<Vector2> wps = PlanPlanar(q0, q1, shallow, tr, out tPl);
                if (wps == null) continue;
                float tTot = (Mathf.Abs(lTr - lift0) + Mathf.Abs(lift1 - lTr)) / lr + tPl;
                if (tTot < bestSec) { bestSec = tTot; chosenLift = lTr; bestWps = wps; }
            }
            totalSec = bestSec;
            return bestWps;
        }

        public List<ShaStep> PlanSequence(List<ShaOpSpec> ops, float tr, float lr)
        {
            return PlanSequence(ops, tr, lr, 0f, Vector2.zero);
        }

        public List<ShaStep> PlanSequence(List<ShaOpSpec> ops, float tr, float lr, float startLift, Vector2 startQ)
        {
            int n = ops.Count;
            List<List<Vector2>> branches = new List<List<Vector2>>(n + 1);
            float[] lifts = new float[n + 1];
            branches.Add(new List<Vector2> { startQ });
            lifts[0] = startLift;
            for (int k = 0; k < n; k++)
            {
                List<Vector2> b = ValidBranches(ops[k].target, ops[k].label == "home");
                if (b.Count == 0) return null;
                branches.Add(b);
                lifts[k + 1] = ops[k].lift;
            }
            float[][] dp = new float[n + 1][];
            int[][] back = new int[n + 1][];
            List<Vector2>[][][] wpsCache = new List<Vector2>[n + 1][][];
            float[][][] liftCache = new float[n + 1][][];
            dp[0] = new float[] { 0f }; back[0] = new int[] { -1 };
            for (int k = 1; k <= n; k++)
            {
                int mPrev = branches[k - 1].Count, mCur = branches[k].Count;
                dp[k] = new float[mCur]; back[k] = new int[mCur];
                wpsCache[k] = new List<Vector2>[mPrev][];
                liftCache[k] = new float[mPrev][];
                for (int i = 0; i < mPrev; i++) { wpsCache[k][i] = new List<Vector2>[mCur]; liftCache[k][i] = new float[mCur]; }
                for (int j = 0; j < mCur; j++)
                {
                    float best = 1e18f; int bestI = -1;
                    for (int i = 0; i < mPrev; i++)
                    {
                        if (dp[k - 1][i] > 1e17f) continue;
                        float lTr, tLeg;
                        List<Vector2> wps = PlanLeg(branches[k - 1][i], lifts[k - 1], branches[k][j], lifts[k], ops[k - 1].payload, tr, lr, out lTr, out tLeg);
                        wpsCache[k][i][j] = wps; liftCache[k][i][j] = lTr;
                        if (wps != null && dp[k - 1][i] + tLeg < best) { best = dp[k - 1][i] + tLeg; bestI = i; }
                    }
                    dp[k][j] = best; back[k][j] = bestI;
                }
            }
            int bestLast = 0; float bestFinal = 1e18f;
            for (int j = 0; j < dp[n].Length; j++) if (dp[n][j] < bestFinal) { bestFinal = dp[n][j]; bestLast = j; }
            if (bestFinal > 1e17f) return null;
            int[] chosen = new int[n + 1]; chosen[n] = bestLast;
            for (int k = n; k >= 1; k--) chosen[k - 1] = back[k][chosen[k]];

            List<ShaStep> outSteps = new List<ShaStep>();
            float curLift = startLift; Vector2 curQ = startQ;
            for (int k = 1; k <= n; k++)
            {
                ShaOpSpec op = ops[k - 1];
                int i = chosen[k - 1], j = chosen[k];
                List<Vector2> wps = wpsCache[k][i][j];
                float lTr = liftCache[k][i][j];
                if (wps != null && wps.Count > 0)
                {
                    if (Mathf.Abs(curLift - lTr) > 1e-3f)
                    {
                        outSteps.Add(new ShaStep { label = "moving", lift = lTr, shoulder = curQ.x, elbow = curQ.y, hold = 0f });
                        curLift = lTr;
                    }
                    for (int w = 0; w < wps.Count; w++)
                    {
                        Vector2 wp = wps[w];
                        outSteps.Add(new ShaStep { label = "moving", lift = lTr, shoulder = wp.x, elbow = wp.y, hold = 0f });
                        curQ = wp;
                    }
                }
                outSteps.Add(new ShaStep { label = op.label, lift = op.lift, shoulder = curQ.x, elbow = curQ.y, hold = op.hold });
                curLift = op.lift;
            }
            return outSteps;
        }
    }
}
