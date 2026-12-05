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
    /// towards them. Pure function of (params, position), like the rest of AbyssField.
    /// </summary>
    public static class AbyssTiers
    {
        public static float TierY(in AbyssParams p, int k) => p.rimY - p.tierFirstDepth - k * p.tierSpacing;

        public static float2 Offset(in AbyssParams p, int k) => p.oTier + new float2(k * 17.31f, k * -11.93f);

        /// <summary>Which tier a height belongs to (nearest), or -1.</summary>
        public static int TierAt(in AbyssParams p, float y)
        {
            if (p.tierCount <= 0) return -1;
            int k = (int)round((p.rimY - p.tierFirstDepth - y) / max(p.tierSpacing, 1f));
            return k >= 0 && k < p.tierCount ? k : -1;
        }

        /// <summary>Approximate horizontal distance (m) to the nearest opening in tier k: positive on the slab, negative over a hole.</summary>
        public static float Edge(in AbyssParams p, int k, float2 xz)
        {
            float2 o = Offset(p, k);

            // Light well: an irregular opening near the axis, shifted per tier.
            float2 wc = new float2(noise.snoise(o * 0.37f), noise.snoise(o * 0.53f + 3.1f)) * p.wellShift;
            float2 wq = xz - wc;
            float wr = length(wq);
            float2 wdir = wr > 1e-3f ? wq / wr : new float2(1f, 0f);
            float wellR = p.wellRadius * (1f + 0.35f * WorldNoise.Fbm(wdir * 1.4f + o, 3));
            float edge = wr - wellR;

            // Chasms: warped noise zero-lines, wider in places, only where the gate lets them through.
            if (p.chasmCoverage > 0f)
            {
                float2 cq = xz * p.chasmFreq + o * 3.7f;
                float2 warp = new float2(noise.snoise(cq * 0.5f + 7.7f), noise.snoise(cq * 0.5f - 4.4f)) * 0.6f;
                float cn = noise.snoise(cq + warp);
                float halfW = p.chasmWidth * 0.5f * (0.45f + WorldNoise.Fbm01(xz * p.chasmFreq * 1.3f + o * 0.9f, 2));
                float gate = smoothstep(1f - p.chasmCoverage - 0.12f, 1f - p.chasmCoverage + 0.12f, WorldNoise.Fbm01(xz * p.chasmFreq * 0.35f + o * 1.3f, 2));
                float chasm = abs(cn) / (p.chasmFreq * 2.2f) - halfW;
                edge = min(edge, chasm + (1f - gate) * 400f);
            }

            // Big drop holes.
            if (p.holeCoverage > 0f)
            {
                float hn = WorldNoise.Fbm(xz * p.holeFreq + o * 2.3f, 2);
                float thr = lerp(0.75f, 0.05f, saturate(p.holeCoverage));
                edge = min(edge, (thr - hn) / (p.holeFreq * 1.8f));
            }
            return edge;
        }

        /// <summary>Height of tier k's top surface (ignoring holes).</summary>
        public static float TopY(in AbyssParams p, int k, float2 xz)
        {
            float2 o = Offset(p, k);
            return TierY(p, k) + p.tierHills * WorldNoise.Fbm(xz * 0.0035f + o * 0.7f, 3);
        }

        /// <summary>Slab density at height y (positive inside), -1e6 away from any tier. noiseMask: rock noise allowed (sides and underside).</summary>
        public static float Density(in AbyssParams p, in AbyssColumn c, float y, out float noiseMask)
        {
            noiseMask = 0f;
            int k = TierAt(p, y);
            if (k < 0) return -1e6f;
            float baseY = TierY(p, k);
            if (y > baseY + p.tierHills + 8f || y < baseY - p.tierHills - p.tierThickness.y - 16f) return -1e6f;

            float edge = Edge(p, k, c.xz);
            if (edge < -40f) return -1e6f;
            float2 o = Offset(p, k);
            float top = TopY(p, k, c.xz);
            // Thicker in places, thinning towards the lips so edges read as cliffs over a void.
            float th = lerp(p.tierThickness.x, p.tierThickness.y, WorldNoise.Fbm01(c.xz * 0.006f + o * 1.7f, 2));
            th *= lerp(0.45f, 1f, saturate(edge / 60f));
            float d = min(edge, min(top - y, y - (top - th)));
            noiseMask = (1f - smoothstep(4f, 20f, abs(d))) * saturate((top - y - 1.5f) / 5f);
            return d;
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
