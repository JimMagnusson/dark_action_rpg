using System.Runtime.CompilerServices;
using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

namespace DitherPipeline.World
{
    /// <summary>
    /// Large features on the pit wall, placed procedurally: the wall is divided into cells along its
    /// circumference (arc length s) and down its depth, and a hash of each cell decides whether it holds a
    /// feature and its shape. Each feature stays within 0.8 of a cell of its cell's centre band, so a point
    /// only needs its own cell and the nearer neighbour in each direction (4 cells per grid).
    ///
    /// Relief (buttresses and bays) moves the wall radius in and out. Solids are added to the rock:
    /// shelves (flat-topped plateaus jutting out of the wall, undercut beneath, optionally carrying a spire)
    /// and pillars (tall columns standing off the wall, tapering to a point below, braced to the wall by
    /// an arm). Coordinates per feature: u = arc length along the wall, v = metres out from the wall into the pit.
    /// </summary>
    public static class AbyssWall
    {
        const float TwoPi = 6.28318530718f;
        const uint ReliefSalt = 0xB077u, ShelfSalt = 0x5E1Fu, PillarSalt = 0x9111u;

        public struct Grid
        {
            public int n;        // cells around the circumference
            public float cw, ch; // cell size along the wall and down (m)
            public int i0, r0, di, dr;

            public Grid(in AbyssParams p, float2 cell, float s, float t, float radius)
            {
                float circ = TwoPi * radius;
                n = max(1, (int)round(circ / max(cell.x, 1f)));
                cw = circ / n;
                ch = max(cell.y, 1f);
                float fs = s / cw, ft = t / ch;
                i0 = (int)floor(fs);
                r0 = (int)floor(ft);
                di = fs - i0 < 0.5f ? -1 : 1;
                dr = ft - r0 < 0.5f ? -1 : 1;
            }

            /// <summary>Cell k of the 4 candidates: unwrapped index i (for continuous positions), row, and the hash state.</summary>
            public bool Candidate(in AbyssParams p, int k, uint salt, out int i, out int row, out uint st)
            {
                i = i0 + (k & 1) * di;
                row = r0 + (k >> 1) * dr;
                int iw = ((i % n) + n) % n;
                st = WorldHash.Hash(iw, row, p.seed, salt);
                return row >= 0;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float R(ref uint st) => WorldHash.NextFloat(ref st);

        /// <summary>Angle of a direction around the pit (0 .. 2 pi).</summary>
        public static float Angle(float2 dir)
        {
            float a = atan2(dir.y, dir.x);
            return a < 0f ? a + TwoPi : a;
        }

        /// <summary>True if features can affect this column at all (cheap reject for the pit's middle and the rock behind the wall).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Near(in AbyssParams p, in AbyssColumn c, float wall) =>
            p.features != 0 && c.r > wall - p.featureReach - p.buttressDepth && c.r < wall + p.bayDepth + 30f;

        /// <summary>Wall radius offset at height y: + for bays (recessed), - for buttresses (bulging into the pit).</summary>
        public static float Relief(in AbyssParams p, in AbyssColumn c, float y)
        {
            float t = p.rimY - y;
            if (t <= 0f) return 0f;
            float rn = AbyssField.NominalRadius(p, y), s = c.angle * rn;
            var g = new Grid(p, p.reliefCell, s, t, rn);
            float off = 0f;
            for (int k = 0; k < 4; k++)
            {
                if (!g.Candidate(p, k, ReliefSalt, out int i, out int row, out uint st)) continue;
                float roll = R(ref st);
                float uc = (i + 0.3f + 0.4f * R(ref st)) * g.cw;
                float tc = (row + 0.3f + 0.4f * R(ref st)) * g.ch;
                bool bay = R(ref st) < p.bayShare;
                float halfW = lerp(0.35f, 0.8f, R(ref st)) * g.cw;
                float halfH = lerp(0.35f, 0.8f, R(ref st)) * g.ch;
                float depth = lerp(0.5f, 1f, R(ref st)) * (bay ? p.bayDepth : p.buttressDepth);
                if (roll >= p.reliefChance) continue;
                float x = (s - uc) / halfW, z = (t - tc) / halfH;
                float pu = saturate(1f - x * x);
                float pz = saturate(1f - z * z);
                off += (bay ? depth : -depth) * pu * pu * pz;
            }
            // No relief at the rim lip or on the floor.
            return off * smoothstep(0f, 60f, t) * smoothstep(0f, 60f, y - c.floorY);
        }

        /// <summary>
        /// Density of the shelves, spires and pillars at pos (positive inside), -1e6 if none is near.
        /// wallR is the relief-adjusted wall radius at this height. noiseMask: where rock noise may roughen
        /// the surface (sides and undersides, not the flat tops).
        /// </summary>
        public static float Solids(in AbyssParams p, in AbyssColumn c, float3 pos, float wallR, out float noiseMask)
        {
            noiseMask = 0f;
            float best = -1e6f;
            float v = wallR - c.r;
            if (v > p.featureReach || v < -20f) return best;
            float y = pos.y, t = p.rimY - y;
            if (t <= 0f) return best;
            float rn = AbyssField.NominalRadius(p, y), s = c.angle * rn;

            // Shelves, some with a spire on top.
            var g = new Grid(p, p.shelfCell, s, t, rn);
            for (int k = 0; k < 4; k++)
            {
                if (!g.Candidate(p, k, ShelfSalt, out int i, out int row, out uint st)) continue;
                float roll = R(ref st);
                float uc = (i + 0.3f + 0.4f * R(ref st)) * g.cw;
                float topY = p.rimY - (row + 0.3f + 0.4f * R(ref st)) * g.ch;
                float L = lerp(p.shelfAlong.x, p.shelfAlong.y, R(ref st));
                float W = lerp(p.shelfOut.x, p.shelfOut.y, R(ref st));
                float T = lerp(p.shelfThickness.x, p.shelfThickness.y, R(ref st));
                float2 nOff = new float2(R(ref st), R(ref st)) * 97f;
                float spireRoll = R(ref st);
                float su = uc + (R(ref st) - 0.5f) * L * 0.8f;
                float sv = W * lerp(0.3f, 0.6f, R(ref st));
                float sR = lerp(p.spireRadius.x, p.spireRadius.y, R(ref st));
                float sH = lerp(p.spireHeight.x, p.spireHeight.y, R(ref st));
                if (roll >= p.shelfChance || topY < c.floorY + 40f) continue;

                float du = s - uc;
                if (abs(du) > L * 1.35f + 4f || y > topY + sH + 4f || y < topY - T * 2.3f - 4f) continue;
                float ex = du / L, ev = v / W;
                float e = sqrt(ex * ex + ev * ev);
                float2 nq = new float2(du, v) * 0.03f + nOff;
                e *= 1f + 0.22f * noise.snoise(nq);
                float top = topY + 0.7f * noise.snoise(nq * 2.1f);
                // Underside: deepest at the middle and where it meets the wall, so it reads as rock grown out of it.
                float under = T * pow(saturate(1f - e * e), 0.7f) * (1f + 1.3f * saturate(1f - v / W)) + 1.5f;
                float d = min((1f - e) * min(L, W), min(top - y, y - (top - under)));
                float topMask = saturate((top - y - 1.5f) / 5f);

                if (spireRoll < p.spireChance)
                {
                    float dist = length(new float2(s - su, v - sv));
                    float kH = saturate((y - top) / sH);
                    float rad = sR * (1.25f - 0.5f * kH);
                    float ds = min(rad - dist, min(top + sH - y, y - (top - 6f)));
                    if (ds > d)
                    {
                        topMask = saturate((top + sH - y - 1.5f) / 5f);
                        d = AbyssField.SMax(d, ds, 4f);
                    }
                }
                if (d > best)
                {
                    best = d;
                    noiseMask = (1f - smoothstep(4f, 20f, abs(d))) * topMask;
                }
            }

            // Pillars standing off the wall: a flat top, tapering to a point below, braced by an arm.
            if (p.pillars != 0)
            {
                g = new Grid(p, p.pillarCell, s, t, rn);
                for (int k = 0; k < 4; k++)
                {
                    if (!g.Candidate(p, k, PillarSalt, out int i, out int row, out uint st)) continue;
                    float roll = R(ref st);
                    float uc = (i + 0.3f + 0.4f * R(ref st)) * g.cw;
                    float topY = p.rimY - (row + 0.3f + 0.4f * R(ref st)) * g.ch;
                    float rad0 = lerp(p.pillarRadius.x, p.pillarRadius.y, R(ref st));
                    float gap = lerp(p.pillarGap.x, p.pillarGap.y, R(ref st));
                    float len = lerp(p.pillarLength.x, p.pillarLength.y, R(ref st));
                    float armK = lerp(0.35f, 0.75f, R(ref st));
                    float phase = R(ref st) * 40f;
                    if (roll >= p.pillarChance) continue;
                    float bottom = max(topY - len, c.floorY + 40f);
                    if (topY - bottom < 60f) continue;

                    float du = s - uc;
                    if (abs(du) > rad0 * 1.4f + 8f || y > topY + 4f || y < bottom - 4f) continue;
                    float pv = gap + rad0;
                    float dist = length(new float2(du, v - pv));
                    float kk = saturate((topY - y) / (topY - bottom));
                    float rad = rad0 * lerp(1f, 0.1f, smoothstep(0.55f, 1f, kk)) * (1f + 0.07f * sin(kk * 23f + phase));
                    float d = min(rad - dist, min(topY - y, y - bottom));
                    // Arm back to the wall.
                    float armY = lerp(topY, bottom, armK);
                    float dv = clamp(v, -8f, pv);
                    float arm = rad0 * 0.5f - length(new float3(du, v - dv, (y - armY) * 1.3f));
                    d = AbyssField.SMax(d, arm, 8f);
                    if (d > best)
                    {
                        best = d;
                        noiseMask = (1f - smoothstep(4f, 20f, abs(d))) * saturate((topY - y - 1.5f) / 5f);
                    }
                }
            }
            return best;
        }

        /// <summary>A shelf top near depthBelowRim (for previews and tests): its centre top and the wall direction.</summary>
        public static bool FindShelf(in AbyssParams p, float depthBelowRim, int skip, out Vector3 top, out Vector3 outward, out float width)
        {
            int row = (int)floor(depthBelowRim / max(p.shelfCell.y, 1f));
            int found = 0;
            for (int dr = 0; dr < 6; dr++)
            {
                int r = row + dr;
                float rn = AbyssField.NominalRadius(p, p.rimY - (r + 0.5f) * max(p.shelfCell.y, 1f));
                var g = new Grid(p, p.shelfCell, 0f, 0f, rn);
                for (int i = 0; i < g.n; i++)
                {
                    uint st = WorldHash.Hash(i, r, p.seed, ShelfSalt);
                    float roll = R(ref st);
                    float uc = (i + 0.3f + 0.4f * R(ref st)) * g.cw;
                    float topY = p.rimY - (r + 0.3f + 0.4f * R(ref st)) * g.ch;
                    R(ref st);
                    float W = lerp(p.shelfOut.x, p.shelfOut.y, R(ref st));
                    if (roll >= p.shelfChance || topY < p.pitFloorY + 60f || W < (p.shelfOut.x + p.shelfOut.y) * 0.5f) continue;
                    if (found++ < skip) continue;
                    float a = uc / rn;
                    float2 dir = new float2(cos(a), sin(a));
                    var col = AbyssField.Column(p, dir * rn);
                    float rr = AbyssField.WallRadius(p, col, topY) + Relief(p, col, topY) - W * 0.45f;
                    float y = AbyssField.SurfaceY(p, dir * rr, topY + 30f, topY - 60f);
                    top = new Vector3(dir.x * rr, y, dir.y * rr);
                    outward = new Vector3(dir.x, 0f, dir.y);
                    width = W;
                    return true;
                }
            }
            top = default; outward = Vector3.forward; width = 0f;
            return false;
        }

        /// <summary>A pillar near depthBelowRim: its top centre and the wall direction.</summary>
        public static bool FindPillar(in AbyssParams p, float depthBelowRim, out Vector3 top, out Vector3 outward, out float length)
        {
            int row0 = (int)floor(depthBelowRim / max(p.pillarCell.y, 1f));
            for (int dr = 0; dr < 4; dr++)
            {
                int r = row0 + dr;
                float rn = AbyssField.NominalRadius(p, p.rimY - (r + 0.5f) * max(p.pillarCell.y, 1f));
                var g = new Grid(p, p.pillarCell, 0f, 0f, rn);
                for (int i = 0; i < g.n; i++)
                {
                    uint st = WorldHash.Hash(i, r, p.seed, PillarSalt);
                    float roll = R(ref st);
                    float uc = (i + 0.3f + 0.4f * R(ref st)) * g.cw;
                    float topY = p.rimY - (r + 0.3f + 0.4f * R(ref st)) * g.ch;
                    float rad0 = lerp(p.pillarRadius.x, p.pillarRadius.y, R(ref st));
                    float gap = lerp(p.pillarGap.x, p.pillarGap.y, R(ref st));
                    float len = lerp(p.pillarLength.x, p.pillarLength.y, R(ref st));
                    if (roll >= p.pillarChance || topY - len < p.pitFloorY + 100f) continue;
                    float a = uc / rn;
                    float2 dir = new float2(cos(a), sin(a));
                    var col = AbyssField.Column(p, dir * rn);
                    float rr = AbyssField.WallRadius(p, col, topY) + Relief(p, col, topY) - gap - rad0;
                    top = new Vector3(dir.x * rr, topY, dir.y * rr);
                    outward = new Vector3(dir.x, 0f, dir.y);
                    length = len;
                    return true;
                }
            }
            top = default; outward = Vector3.forward; length = 0f;
            return false;
        }
    }
}
