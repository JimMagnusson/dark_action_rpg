using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

namespace DitherPipeline.World
{
    /// <summary>
    /// Tiers: broad floors of rock spanning the bell, one every tierSpacing metres below tierFirstDepth.
    /// Each is a slab with a rolling top (hills) and a rough underside, joined to the bell wall, and cut by:
    /// a light well (an irregular opening near the axis, shifted per tier so the drops do not line up),
    /// winding chasms (warped noise lines, gated so some regions are unbroken forest floor) and big drop
    /// holes. Edges are measured as approximate horizontal distances, so lips are cliffs and the slab thins
    /// towards them.
    ///
    /// On top of the slabs come placed features, worked out once per seed on the main thread (BuildFeatures)
    /// and carried in AbyssParams.tierFeatures, so the field stays a pure function of (params, position):
    /// natural rock bridges across chasms, connector spires (a rock column standing in an opening of one tier
    /// on the floor of the next, wound with a walkable spiral ledge and tied to the upper lip by a bridge), and
    /// skylights (shafts through the bell's ceiling that let daylight down onto the first tier).
    /// The per-column parts (slab edge, top, bridge cross-section, nearest spire and skylight) are cached in
    /// AbyssColumn, so a voxel only pays for a few arithmetic operations.
    /// </summary>
    public static class AbyssTiers
    {
        public const int MaxTiers = 4;
        /// <summary>float4 records per feature in AbyssParams.tierFeatures.</summary>
        public const int BridgeStride = 3, SpireStride = 2, SkylightStride = 1;
        const float BridgeEnd = 14f;   // how far a bridge reaches into the slab past each anchor (m)
        const float TwoPi = 6.28318530718f;

        public static float TierY(in AbyssParams p, int k) => p.rimY - p.tierFirstDepth - k * p.tierSpacing;

        public static float2 Offset(in AbyssParams p, int k) => p.oTier + new float2(k * 17.31f, k * -11.93f);

        /// <summary>Which tier a height belongs to (nearest), or -1.</summary>
        public static int TierAt(in AbyssParams p, float y)
        {
            if (p.tierCount <= 0) return -1;
            int k = (int)round((p.rimY - p.tierFirstDepth - y) / max(p.tierSpacing, 1f));
            return k >= 0 && k < p.tierCount ? k : -1;
        }

        /// <summary>The bottom tier of the layer is its floor: fewer chasms and holes (the well still leads on down).</summary>
        static float Openness(in AbyssParams p, int k) => k == p.tierCount - 1 ? p.bottomOpenness : 1f;

        static float Well(in AbyssParams p, float2 o, float2 xz)
        {
            float2 wc = new float2(noise.snoise(o * 0.37f), noise.snoise(o * 0.53f + 3.1f)) * p.wellShift;
            float2 wq = xz - wc;
            float wr = length(wq);
            float2 wdir = wr > 1e-3f ? wq / wr : new float2(1f, 0f);
            float wellR = p.wellRadius * (1f + 0.35f * WorldNoise.Fbm(wdir * 1.4f + o, 3));
            return wr - wellR;
        }

        /// <summary>Chasm distance (negative inside) before gating, and the gate (0 = no chasm here, 1 = full).</summary>
        public static float Chasm(in AbyssParams p, int k, float2 xz, out float gate)
        {
            float2 o = Offset(p, k);
            float2 cq = xz * p.chasmFreq + o * 3.7f;
            float2 warp = new float2(noise.snoise(cq * 0.5f + 7.7f), noise.snoise(cq * 0.5f - 4.4f)) * 0.6f;
            float cn = noise.snoise(cq + warp);
            float halfW = p.chasmWidth * 0.5f * (0.45f + WorldNoise.Fbm01(xz * p.chasmFreq * 1.3f + o * 0.9f, 2));
            float cov = p.chasmCoverage * Openness(p, k);
            gate = smoothstep(1f - cov - 0.12f, 1f - cov + 0.12f, WorldNoise.Fbm01(xz * p.chasmFreq * 0.35f + o * 1.3f, 2));
            return abs(cn) / (p.chasmFreq * 2.2f) - halfW;
        }

        /// <summary>Approximate horizontal distance (m) to the nearest opening in tier k: positive on the slab, negative over a hole.</summary>
        public static float Edge(in AbyssParams p, int k, float2 xz)
        {
            float2 o = Offset(p, k);
            float edge = Well(p, o, xz);
            if (p.chasmCoverage > 0f)
            {
                float chasm = Chasm(p, k, xz, out float gate);
                edge = min(edge, chasm + (1f - gate) * 400f);
            }
            if (p.holeCoverage > 0f)
            {
                float hn = WorldNoise.Fbm(xz * p.holeFreq + o * 2.3f, 2);
                float thr = lerp(0.75f, 0.05f, saturate(p.holeCoverage * Openness(p, k)));
                edge = min(edge, (thr - hn) / (p.holeFreq * 1.8f));
            }
            return edge;
        }

        /// <summary>Height of tier k's top surface (ignoring holes, mesas, rivers and ponds): broad relief snapped into
        /// terraces. In some regions the step is a gentle ramp, in others a cliff (riser = 1 on the cliff).</summary>
        public static float TopY(in AbyssParams p, int k, float2 xz) => TopY(p, k, xz, out _);

        public static float TopY(in AbyssParams p, int k, float2 xz, out float riser)
        {
            float2 o = Offset(p, k);
            float h = p.tierRelief * WorldNoise.Fbm(xz * 0.0021f + o * 0.7f, 3);
            riser = 0f;
            if (p.terraceStep > 1f)
            {
                float sharp = lerp(0.5f, 0.93f, WorldNoise.Noise01(xz * 0.0035f + o * 1.9f));
                float s = h / p.terraceStep + 0.35f * noise.snoise(xz * 0.011f + o * 2.3f);
                float i = floor(s), f = s - i;
                h = (i + smoothstep(sharp, 1f, f)) * p.terraceStep;
                riser = smoothstep(sharp - 0.08f, sharp, f) * smoothstep(0.75f, 0.9f, sharp);
            }
            return TierY(p, k) + h + p.tierHills * WorldNoise.Fbm(xz * 0.01f + o * 1.3f, 2);
        }

        static float Thickness(in AbyssParams p, int k, float2 xz, float edge)
        {
            float2 o = Offset(p, k);
            float th = lerp(p.tierThickness.x, p.tierThickness.y, WorldNoise.Fbm01(xz * 0.006f + o * 1.7f, 2));
            return th * lerp(0.45f, 1f, saturate(edge / 60f));
        }

        /// <summary>Vertical span a tier's rock can occupy (slab underside to the tallest mesa top).</summary>
        public static void TierRange(in AbyssParams p, int k, out float lo, out float hi)
        {
            float y = TierY(p, k);
            lo = y - p.tierRelief - p.terraceStep - p.tierHills - p.tierThickness.y - 60f;
            hi = y + p.tierRelief + p.terraceStep + p.tierHills + max(p.mesaHeight.y, 0f) + 30f;
        }

        /// <summary>The tallest mesa of tier k near xz: its 2D signed distance (positive inside) and top height.</summary>
        static void Mesa(in AbyssParams p, int k, float2 xz, out float w, out float top)
        {
            w = -1e3f; top = 0f;
            if (p.mesaChance <= 0f) return;
            float2 cell = p.mesaCell;
            float2 g = xz / cell - 0.5f;
            int2 i0 = (int2)floor(g);
            for (int j = 0; j < 4; j++)
            {
                int2 ci = i0 + new int2(j & 1, j >> 1);
                uint st = WorldHash.Hash(ci.x, ci.y, p.seed, 0x3E5Au + (uint)k * 7919u);
                if (WorldHash.NextFloat(ref st) >= p.mesaChance) continue;
                float2 centre = ((float2)ci + 0.5f + (new float2(WorldHash.NextFloat(ref st), WorldHash.NextFloat(ref st)) - 0.5f) * 0.5f) * cell;
                float r = lerp(p.mesaRadius.x, p.mesaRadius.y, WorldHash.NextFloat(ref st));
                float2 q = xz - centre;
                float dist = length(q);
                if (dist > r * 1.3f + 4f) continue;
                float a = atan2(q.y, q.x);
                float p1 = WorldHash.NextFloat(ref st) * 6.2831853f, p2 = WorldHash.NextFloat(ref st) * 6.2831853f;
                float rr = r * (1f + 0.17f * sin(3f * a + p1) + 0.08f * sin(5f * a + p2) + 0.04f * sin(11f * a + p1 * 3f));
                float d = rr - dist;
                if (d <= w) continue;
                float hgt = lerp(p.mesaHeight.x, p.mesaHeight.y, WorldHash.NextFloat(ref st));
                bool stepped = WorldHash.NextFloat(ref st) < 0.45f;
                float ground = TopY(p, k, centre);
                // Stepped mesas: a lower ring around a higher core, a second level to climb onto.
                float level = stepped ? lerp(0.55f, 1f, 1f - smoothstep(rr * 0.55f - 3f, rr * 0.55f + 3f, dist)) : 1f;
                w = d;
                top = ground + hgt * level;
            }
        }

        /// <summary>A river channel (0..1) and a pond bowl (0..1) on tier k.</summary>
        public static void Water(in AbyssParams p, int k, float2 xz, out float river, out float pond)
        {
            float2 o = Offset(p, k);
            river = 0f; pond = 0f;
            if (p.riverCoverage > 0f)
            {
                float2 q = xz * p.riverFreq + o * 5.1f;
                float2 warp = new float2(noise.snoise(q * 0.6f + 2.2f), noise.snoise(q * 0.6f - 6.1f)) * 0.5f;
                float dist = abs(noise.snoise(q + warp)) / (p.riverFreq * 2.2f);
                float gate = smoothstep(1f - p.riverCoverage - 0.1f, 1f - p.riverCoverage + 0.1f, WorldNoise.Noise01(xz * p.riverFreq * 0.3f + o * 4.4f));
                river = (1f - smoothstep(p.riverHalfWidth * 0.6f, p.riverHalfWidth * 1.4f, dist)) * gate;
            }
            if (p.pondCoverage > 0f)
            {
                float pn = WorldNoise.Fbm01(xz * 0.0065f + o * 3.1f, 2);
                float t0 = 1f - p.pondCoverage;
                pond = smoothstep(t0, t0 + 0.08f, pn);
            }
        }

        // ------------------------------------------------------------------ per column

        public static void ClearColumn(ref AbyssColumn c)
        {
            c.tEdge = -1e3f; c.tTop = 0f; c.tTh = 0f;
            c.bW = -1e3f; c.bTop = 0f; c.bTh = 0f;
            c.tRiser = 0f; c.tMesaW = -1e3f; c.tMesaTop = 0f; c.tWater = AbyssField.NoWater;
            c.tierRiver = 0f; c.waterY2 = AbyssField.NoWater;
            c.spire = -1; c.spireDist = 1e4f; c.spireAngle = 0f;
            c.sky = 1e4f; c.skyBottom = 1e5f;
        }

        /// <summary>Fills the tier part of a column: per tier the slab (edge, top, thickness, riser), the tallest mesa,
        /// water, and the best bridge cross-section; the nearest connector spire and skylight. Tiers whose rock cannot
        /// reach [yLo, yHi] (the chunk being built) are skipped.</summary>
        public static void FillColumn(in AbyssParams p, ref AbyssColumn c, float yLo = -1e9f, float yHi = 1e9f)
        {
            ClearColumn(ref c);
            bool inside = c.r < c.bellR0 + 60f;
            int n = min(p.tierCount, MaxTiers);
            if (inside)
            {
                for (int k = 0; k < n; k++)
                {
                    TierRange(p, k, out float lo, out float hi);
                    if (hi < yLo || lo > yHi) continue;
                    float e = Edge(p, k, c.xz);
                    c.tEdge[k] = e;
                    if (e < -40f) continue;
                    float top = TopY(p, k, c.xz, out float riser);
                    Water(p, k, c.xz, out float river, out float pond);
                    float lip = saturate((e - 6f) / 10f);               // no water right at a lip (it pours over instead)
                    river *= saturate(e / 4f);
                    pond *= lip * (1f - riser);
                    float wet = max(river, pond);
                    if (wet > 0.02f)
                    {
                        float surface = top - 1.2f;
                        top -= max(p.tierRiverDepth * river, p.pondDepth * pond);
                        if (wet > 0.15f) c.tWater[k] = surface;
                    }
                    c.tTop[k] = top;
                    c.tTh[k] = Thickness(p, k, c.xz, e) + max(p.tierRiverDepth, p.pondDepth) * wet;
                    c.tRiser[k] = riser;
                    Mesa(p, k, c.xz, out float mw, out float mtop);
                    if (mw > -20f && e > -20f) { c.tMesaW[k] = mw; c.tMesaTop[k] = mtop; }
                    if (c.waterY2 < AbyssField.NoWater + 1f && c.tWater[k] > AbyssField.NoWater + 1f && !(mw > 0f && mtop > top))
                    {
                        c.waterY2 = c.tWater[k];
                        c.tierRiver = river;
                    }
                }
            }

            int at = 0;
            for (int b = 0; inside && b < p.bridgeCount; b++, at += BridgeStride)
            {
                float4 f0 = p.tierFeatures[at], f1 = p.tierFeatures[at + 1], f2 = p.tierFeatures[at + 2];
                float2 a = f0.xy, ab = f0.zw - f0.xy;
                float len = length(ab);
                float2 dir = ab / max(len, 1e-3f);
                float2 q = c.xz - a;
                float u = dot(q, dir);
                float v = dot(q, new float2(-dir.y, dir.x));
                if (u < -BridgeEnd - 2f || u > len + BridgeEnd + 2f || abs(v) > f1.z * 1.3f + 4f) continue;
                float t = saturate(u / len);
                float m = 1f - (2f * t - 1f) * (2f * t - 1f);
                float halfW = lerp(f1.z, f1.w, m) * (1f + 0.16f * sin(u * 0.07f + b * 1.7f));
                float w = min(halfW - abs(v), min(u + BridgeEnd, len + BridgeEnd - u));
                int k = (int)f2.w;
                if (k < 0 || k >= MaxTiers || w <= c.bW[k]) continue;
                c.bW[k] = w;
                c.bTop[k] = lerp(f1.x, f1.y, t) + f2.z * m;
                c.bTh[k] = lerp(f2.x, f2.y, m);
            }

            at = p.bridgeCount * BridgeStride;
            for (int s = 0; inside && s < p.spireCount; s++, at += SpireStride)
            {
                float4 f0 = p.tierFeatures[at];
                float2 q = c.xz - f0.xy;
                float dist = length(q);
                if (dist > f0.z * 1.4f + f0.w + 12f || dist > c.spireDist) continue;
                c.spire = at;
                c.spireDist = dist;
                float a = atan2(q.y, q.x);
                c.spireAngle = a < 0f ? a + TwoPi : a;
            }

            at = p.bridgeCount * BridgeStride + p.spireCount * SpireStride;
            for (int s = 0; s < p.skylightCount; s++, at += SkylightStride)
            {
                float4 f = p.tierFeatures[at];
                float2 q = c.xz - f.xy;
                float dist = length(q);
                if (dist > f.z * 1.5f + 40f) continue;
                float a = atan2(q.y, q.x);
                float rr = f.z * (1f + 0.14f * sin(3f * a + s * 2.3f) + 0.07f * sin(7f * a + s));
                float d = dist - rr;
                if (d < c.sky) { c.sky = d; c.skyBottom = f.w; }
            }
        }

        // ------------------------------------------------------------------ per voxel

        /// <summary>Slab, mesa and bridge density at height y over all tiers (positive inside), -1e6 away from any.
        /// noiseMask: rock noise allowed (sides, undersides and terrace cliffs, not walkable tops).</summary>
        public static float Density(in AbyssParams p, in AbyssColumn c, float y, out float noiseMask)
        {
            noiseMask = 0f;
            float best = -1e6f;
            int n = min(p.tierCount, MaxTiers);
            for (int k = 0; k < n; k++)
            {
                float edge = c.tEdge[k], bw = c.bW[k];
                if (edge < -40f && bw < -20f) continue;
                float top = c.tTop[k], th = c.tTh[k];
                bool slab = edge >= -40f;
                bool mesa = slab && c.tMesaW[k] > -20f;
                bool bridge = bw >= -20f;
                float hi = slab ? top : -1e6f, lo = slab ? top - th : 1e6f;
                if (mesa) hi = max(hi, c.tMesaTop[k]);
                if (bridge) { hi = max(hi, c.bTop[k]); lo = min(lo, c.bTop[k] - c.bTh[k]); }
                if (y > hi + 12f || y < lo - 12f) continue;

                float d = -1e6f, topRef = top;
                if (slab) d = min(edge, min(top - y, y - (top - th)));
                if (mesa)
                {
                    float mt = c.tMesaTop[k];
                    float md = min(min(c.tMesaW[k], edge + 8f), min(mt - y, y - (top - th)));
                    if (md > d && mt > top) topRef = mt;
                    d = AbyssField.SMax(d, md, 6f);
                }
                if (bridge)
                {
                    float bt = c.bTop[k];
                    float bd = min(bw, min(bt - y, y - (bt - c.bTh[k])));
                    if (bd > d) topRef = bt;
                    d = AbyssField.SMax(d, bd, 4f);
                }
                if (d <= best) continue;
                best = d;
                float near = 1f - smoothstep(4f, 20f, abs(d));
                noiseMask = near * max(saturate((topRef - y - 1.5f) / 5f), c.tRiser[k] * (topRef == top ? 1f : 0f));
            }
            return best;
        }

        /// <summary>Connector spire: the core's density (with rock noise), the spiral ledge's density (applied after the
        /// noise so the path stays clean) and a 0..1 mask that keeps the noise off the ledge and the air above it.</summary>
        public static float Spire(in AbyssParams p, in AbyssColumn c, float y, out float ledge, out float headroom)
        {
            ledge = -1e6f; headroom = 0f;
            if (c.spire < 0) return -1e6f;
            float4 f0 = p.tierFeatures[c.spire], f1 = p.tierFeatures[c.spire + 1];
            float r = f0.z, outW = f0.w, top = f1.x, bot = f1.y;
            if (y > top + 6f || y < bot - 30f) return -1e6f;
            float h01 = saturate((top - y) / max(top - bot, 1f));
            float rr = r * (1f + 0.4f * h01 * h01 * h01) * (1f + 0.06f * sin(c.spireAngle * 5f + y * 0.05f));
            float core = min(rr - c.spireDist, top - y);

            // The ledge winds down clockwise from the top: one turn per spirePitch metres.
            float pitch = p.spirePitch;
            float a = c.spireAngle / TwoPi;
            float s = (top - y) / pitch - a + f1.z;
            float turn = round(s);
            float e = (s - turn) * pitch;                         // > 0: below the ledge's top surface
            float ledgeTop = top - (turn + a - f1.z) * pitch;
            if (ledgeTop <= top + 0.5f && ledgeTop > bot + 1f)
            {
                float inLedge = (rr + outW) - c.spireDist;
                float th = p.spireLedgeThickness;
                ledge = min(inLedge, th * 0.5f - abs(e - th * 0.5f));
                headroom = saturate((inLedge + 6f) / 6f) * (1f - smoothstep(6f, 9f, -e)) * (1f - smoothstep(th, th + 3f, e));
                // Headroom: no core bulge into the 3.5 m over the ledge.
                float carve = min(min(min(inLedge + 0.5f, -e), 3.5f + e), c.spireDist - rr + 1f);
                if (carve > 0f) core = min(core, -carve);
            }
            return core;
        }

        // ------------------------------------------------------------------ placement (main thread, once per seed)

        [System.Serializable]
        public struct FeatureSettings
        {
            public int bridgesPerTier, spiresPerTier, skylights;
            public float bridgeMaxLength, bridgeSpacing;
            public float2 bridgeHalfWidth, bridgeThickness;   // (middle, ends)
            public float bridgeArch;
            public float2 spireRadius;
            public float spireLedgeWidth, spireGap;
            public float2 skylightRadius;
        }

        /// <summary>Places bridges, spires and skylights for these params (deterministic per seed) and writes them into p.</summary>
        public static void BuildFeatures(ref AbyssParams p, in FeatureSettings fs)
        {
            var list = new FixedList4096Bytes<float4>();
            int cap = list.Capacity;
            int n = min(p.tierCount, MaxTiers);
            float bell = p.bellRadius;
            var bridges = new System.Collections.Generic.List<(float4, float4, float4)>();

            // Bridges across chasms: jittered candidates, snapped onto the chasm's centre line, anchored on solid slab both sides.
            for (int k = 0; k < n; k++)
            {
                var mids = new System.Collections.Generic.List<float2>();
                float cell = 110f;
                int span = (int)ceil(bell / cell);
                for (int gz = -span; gz <= span && mids.Count < fs.bridgesPerTier; gz++)
                    for (int gx = -span; gx <= span && mids.Count < fs.bridgesPerTier; gx++)
                    {
                        uint st = WorldHash.Hash(gx, gz, p.seed, 0xB21Du + (uint)k * 131u);
                        float2 c0 = (new float2(gx, gz) + new float2(WorldHash.NextFloat(ref st), WorldHash.NextFloat(ref st))) * cell;
                        if (length(c0) > bell * 0.85f) continue;
                        float ch = Chasm(p, k, c0, out float gate);
                        if (gate < 0.6f || ch > 45f) continue;
                        // Across-chasm direction from the gradient of the chasm distance (it grows towards either lip),
                        // then step to halfway between the two lips.
                        const float h = 3f;
                        float2 mid = c0, nrm = 0f;
                        bool ok = true;
                        for (int it = 0; it < 3 && ok; it++)
                        {
                            float2 gm = new float2(Chasm(p, k, mid + new float2(h, 0f), out _) - Chasm(p, k, mid - new float2(h, 0f), out _),
                                                   Chasm(p, k, mid + new float2(0f, h), out _) - Chasm(p, k, mid - new float2(0f, h), out _)) / (2f * h);
                            if (lengthsq(gm) < 0.04f) { ok = false; break; }
                            nrm = normalize(gm);
                            float cm = Chasm(p, k, mid, out _);
                            if (cm > -2f) { mid -= nrm * (cm + 6f); continue; }   // still on the slab: step into the chasm first
                            float near = Lip(p, k, mid, nrm, 200f), far = Lip(p, k, mid, -nrm, 200f);
                            mid += nrm * (near - far) * 0.5f;
                        }
                        if (!ok) continue;
                        float cmid = Chasm(p, k, mid, out float gmid);
                        if (cmid > -6f || gmid < 0.6f) continue;
                        float l1 = Lip(p, k, mid, nrm, 200f), l2 = Lip(p, k, mid, -nrm, 200f);
                        float gap = l1 + l2;
                        if (gap > fs.bridgeMaxLength || gap < 18f) continue;
                        float2 a = mid - nrm * (l2 + 4f), b = mid + nrm * (l1 + 4f);
                        if (length(a) > bell * 0.85f || length(b) > bell * 0.85f) continue;
                        // Anchors on real slab (not a hole or the well), and the middle really over air.
                        if (Edge(p, k, a + -nrm * 10f) < 8f || Edge(p, k, b + nrm * 10f) < 8f || Edge(p, k, mid) > -5f) continue;
                        bool close = false;
                        foreach (var o in mids) if (distance(o, mid) < fs.bridgeSpacing) { close = true; break; }
                        if (close) continue;
                        mids.Add(mid);
                        float hw = lerp(fs.bridgeHalfWidth.x, fs.bridgeHalfWidth.y, WorldHash.NextFloat(ref st) * 0.3f);
                        bridges.Add((new float4(a, b),
                                     new float4(TopY(p, k, a - nrm * 6f), TopY(p, k, b + nrm * 6f), fs.bridgeHalfWidth.y, hw),
                                     new float4(fs.bridgeThickness.y, fs.bridgeThickness.x, fs.bridgeArch * (0.4f + WorldHash.NextFloat(ref st)), k)));
                    }
            }

            // Connector spires: standing in an opening of tier k near its lip, on the floor of tier k + 1, tied to the lip by a bridge.
            var spires = new System.Collections.Generic.List<(float4, float4)>();
            for (int k = 0; k + 1 < n; k++)
            {
                var placed = new System.Collections.Generic.List<float2>();
                float cell = 90f;
                int span = (int)ceil(bell / cell);
                uint order = WorldHash.Hash(k, 7, p.seed, 0x5917u);
                for (int i = 0; i < (2 * span + 1) * (2 * span + 1) && placed.Count < fs.spiresPerTier; i++)
                {
                    // Visit cells in a scrambled order so the first spires are not all on one side.
                    uint hv = WorldHash.Mix(order + (uint)i * 0x9E3779B9u);
                    int gx = (int)(hv % (uint)(2 * span + 1)) - span, gz = (int)((hv >> 12) % (uint)(2 * span + 1)) - span;
                    uint st = WorldHash.Hash(gx, gz, p.seed, 0x5918u + (uint)k * 31u);
                    float2 c0 = (new float2(gx, gz) + new float2(WorldHash.NextFloat(ref st), WorldHash.NextFloat(ref st))) * cell;
                    float r = lerp(fs.spireRadius.x, fs.spireRadius.y, WorldHash.NextFloat(ref st));
                    float reach = r * 1.4f + fs.spireLedgeWidth;
                    if (length(c0) > bell * 0.8f - reach) continue;
                    float e = Edge(p, k, c0);
                    float want = -(r + fs.spireGap);
                    if (e > want + 10f || e < want - 30f) continue;       // in an opening, near its lip
                    if (Edge(p, k + 1, c0) < reach + 15f) continue;       // stands on solid floor below
                    bool clear = true;
                    foreach (var o in placed) if (distance(o, c0) < 450f) { clear = false; break; }
                    foreach (var br in bridges) if (distance(c0, (br.Item1.xy + br.Item1.zw) * 0.5f) < reach + 60f) { clear = false; break; }
                    if (!clear) continue;
                    const float h = 3f;
                    float2 g = new float2(Edge(p, k, c0 + new float2(h, 0f)) - Edge(p, k, c0 - new float2(h, 0f)),
                                          Edge(p, k, c0 + new float2(0f, h)) - Edge(p, k, c0 - new float2(0f, h))) / (2f * h);
                    if (lengthsq(g) < 0.04f) continue;
                    float2 nrm = normalize(g);
                    float lip = Lip(p, k, c0, nrm, 160f);
                    if (lip > r + fs.spireGap + 40f) continue;
                    float2 anchor = c0 + nrm * (lip + 6f);
                    if (Edge(p, k, anchor + nrm * 8f) < 6f) continue;
                    float top = TopY(p, k, anchor);
                    float bot = TopY(p, k + 1, c0) - 8f;
                    placed.Add(c0);
                    spires.Add((new float4(c0, r, fs.spireLedgeWidth), new float4(top, bot, WorldHash.NextFloat(ref st), k)));
                    // The tie bridge: from inside the spire's top out to the lip, flat and solid.
                    float2 from = c0 + nrm * (r * 0.4f);
                    bridges.Add((new float4(from, anchor),
                                 new float4(top, top, fs.bridgeHalfWidth.y * 0.9f, fs.bridgeHalfWidth.x * 1.1f),
                                 new float4(fs.bridgeThickness.y, fs.bridgeThickness.x * 1.2f, 0.5f, k)));
                }
            }

            // Skylights: shafts through the bell's domed ceiling, away from the mouth and from rivers.
            var skies = new System.Collections.Generic.List<float4>();
            if (fs.skylights > 0 && p.bellRadius > p.pitRadius + 200f)
            {
                uint st = WorldHash.Hash(3, 9, p.seed, 0x5C71u);
                float a0 = WorldHash.NextFloat(ref st) * TwoPi;
                for (int i = 0; i < fs.skylights * 4 && skies.Count < fs.skylights; i++)
                {
                    float a = a0 + (skies.Count + WorldHash.NextFloat(ref st) * 0.6f) * TwoPi / fs.skylights + i * 0.37f;
                    float2 dir = new float2(cos(a), sin(a));
                    var col = AbyssField.Column(p, dir * p.pitRadius, false);
                    float r = lerp(fs.skylightRadius.x, fs.skylightRadius.y, WorldHash.NextFloat(ref st));
                    float lo = col.pitR0 + r * 1.3f + 110f, hi = col.bellR0 * 0.78f - r;
                    if (hi < lo) continue;
                    float2 c0 = dir * lerp(lo, hi, WorldHash.NextFloat(ref st));
                    bool wet = false;
                    for (int j = 0; j < 8 && !wet; j++)
                    {
                        float b = j * TwoPi / 8f;
                        var cc = AbyssField.Column(p, c0 + new float2(cos(b), sin(b)) * (r * 1.4f + 20f), false);
                        wet = cc.waterY > AbyssField.NoWater + 1f && cc.waterY > p.rimY - 60f || cc.river > 0.01f;
                    }
                    if (wet) continue;
                    bool clear = true;
                    foreach (var o in skies) if (distance(o.xy, c0) < o.z + r + 250f) { clear = false; break; }
                    if (!clear) continue;
                    // The shaft ends just under the ceiling: where the bell wall has flared out past it.
                    var sc = AbyssField.Column(p, c0, false);
                    float bottom = p.rimY - p.bellThroat - p.bellFlare;
                    for (float y = p.rimY - 10f; y > p.rimY - p.bellThroat - p.bellFlare; y -= 4f)
                        if (AbyssField.WallRadius(p, sc, y) > length(c0) + r * 1.3f + 25f) { bottom = y - 15f; break; }
                    skies.Add(new float4(c0, r, bottom));
                }
            }

            // Pack: bridges, then spires, then skylights (whatever fits).
            p.bridgeCount = p.spireCount = p.skylightCount = 0;
            foreach (var b in bridges)
            {
                if (list.Length + BridgeStride > cap) break;
                list.Add(b.Item1); list.Add(b.Item2); list.Add(b.Item3);
                p.bridgeCount++;
            }
            foreach (var s in spires)
            {
                if (list.Length + SpireStride > cap) break;
                list.Add(s.Item1); list.Add(s.Item2);
                p.spireCount++;
            }
            foreach (var s in skies)
            {
                if (list.Length + SkylightStride > cap) break;
                list.Add(s);
                p.skylightCount++;
            }
            p.tierFeatures = list;
        }

        /// <summary>Distance from a point inside a chasm/opening along dir to where the tier's slab starts (m), capped at max.</summary>
        static float Lip(in AbyssParams p, int k, float2 from, float2 dir, float max)
        {
            float prev = 0f;
            for (float t = 4f; t <= max; t += 4f)
            {
                if (Edge(p, k, from + dir * t) > 0f)
                {
                    float lo = prev, hi = t;
                    for (int i = 0; i < 5; i++)
                    {
                        float m = (lo + hi) * 0.5f;
                        if (Edge(p, k, from + dir * m) > 0f) hi = m; else lo = m;
                    }
                    return hi;
                }
                prev = t;
            }
            return max;
        }

        // ------------------------------------------------------------------ feature queries (previews, tests)

        public static int BridgeCount(in AbyssParams p) => p.bridgeCount;

        /// <summary>Bridge i: its two anchors (on top of the slab) and its tier.</summary>
        public static void Bridge(in AbyssParams p, int i, out Vector3 a, out Vector3 b, out int tier)
        {
            float4 f0 = p.tierFeatures[i * BridgeStride], f1 = p.tierFeatures[i * BridgeStride + 1], f2 = p.tierFeatures[i * BridgeStride + 2];
            a = new Vector3(f0.x, f1.x, f0.y);
            b = new Vector3(f0.z, f1.y, f0.w);
            tier = (int)f2.w;
        }

        /// <summary>Spire i: centre (x, top, z), radius, bottom height and the tier it hangs from.</summary>
        public static void Spire(in AbyssParams p, int i, out Vector3 top, out float radius, out float bottom, out int tier)
        {
            int at = p.bridgeCount * BridgeStride + i * SpireStride;
            float4 f0 = p.tierFeatures[at], f1 = p.tierFeatures[at + 1];
            top = new Vector3(f0.x, f1.x, f0.y);
            radius = f0.z;
            bottom = f1.y;
            tier = (int)f1.w;
        }

        /// <summary>Skylight i: centre (x, z), radius.</summary>
        public static void Skylight(in AbyssParams p, int i, out Vector2 centre, out float radius)
        {
            float4 f = p.tierFeatures[p.bridgeCount * BridgeStride + p.spireCount * SpireStride + i];
            centre = new Vector2(f.x, f.y);
            radius = f.z;
        }

        /// <summary>A spot on top of tier k at roughly the given distance from the axis (for previews and tests).</summary>
        public static bool FindTop(in AbyssParams p, int k, float radius, float startAngle, out Vector3 position)
        {
            for (int i = 0; i < 64; i++)
            {
                float a = startAngle + i * (Mathf.PI * 2f / 64f);
                float2 xz = new float2(cos(a), sin(a)) * radius;
                if (Edge(p, k, xz) < 25f) continue;
                var col = AbyssField.Column(p, xz);
                if (col.r > AbyssField.WallRadius(p, col, TierY(p, k)) - 30f) continue;
                float top = TopY(p, k, xz);
                float y = AbyssField.SurfaceY(p, xz, top + 25f, top - 40f);
                if (y <= top - 39f) continue;
                position = new Vector3(xz.x, y, xz.y);
                return true;
            }
            position = default;
            return false;
        }
    }
}
