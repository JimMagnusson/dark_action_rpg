using System.Runtime.CompilerServices;
using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace DitherPipeline.World
{
    /// <summary>All generation parameters for the Abyss world (blittable, passed to Burst jobs).</summary>
    [System.Serializable]
    public struct AbyssParams
    {
        public uint seed;
        public float2 oWarp, oWarp2, oPit, oHills, oBelt, oTerrace, oMount, oCanyon, oCanyonGate, oFloor, oForest, oSheer;
        public float3 oLedge, oRock, oRock2;

        // The pit.
        public float pitRadius, pitShapeAmp, rimY, pitFloorY, floorNoise, talus, lakeY;
        public float ledgeSpacing, ledgeWidth, ledgeVar, undercut, sheerLedge;
        public float wallNoiseAmp, wallNoiseScale, wallNoiseStretch;

        // The bell: below a narrow throat at the mouth the pit flares out to bellRadius (a domed ceiling).
        public float bellRadius, bellThroat, bellFlare;

        // Tiers (AbyssTiers): broad floors across the bell, cut by a central light well, chasms and drop holes.
        public int tierCount;
        public float tierFirstDepth, tierSpacing, tierHills, wellRadius, wellShift;
        public float2 tierThickness, oTier;
        public float chasmFreq, chasmWidth, chasmCoverage, holeFreq, holeCoverage;
        // Tier landscapes: terraced relief, mesas, rivers and ponds.
        public float tierRelief, terraceStep, mesaChance, riverFreq, riverHalfWidth, tierRiverDepth, riverCoverage, pondCoverage, pondDepth, bottomOpenness;
        public float2 mesaCell, mesaRadius, mesaHeight;

        // Placed tier features (AbyssTiers.BuildFeatures, derived from everything else): bridges, connector spires, skylights.
        public int bridgeCount, spireCount, skylightCount;
        public float spirePitch, spireLedgeThickness;
        [System.NonSerialized] public Unity.Collections.FixedList4096Bytes<float4> tierFeatures;

        // The spiral path down the wall.
        public float spiralPitch, spiralWidth, spiralThickness, spiralStartAngle;
        public int spiral;   // 0 = no path (also no headroom carve, no scatter exclusion)

        // Radial zones.
        public float plateauHills, beltStart, beltEnd, beltHeight, terraceSpacing, terraceSharpness;
        public float mountainStart, mountainEnd, mountainHeight, edgeStart, edgeEnd, edgeHeight, maxHeight;
        public float warpAmp, warpScale;

        // Canyons and rivers.
        public float canyonFreq, canyonWidth, canyonSlope, riverWidth, riverDepth;

        // Wall features (AbyssWall): relief, shelves with spires, pillars standing off the wall.
        public int features, pillars;   // 0 = off
        public float featureReach;      // farthest any feature reaches out from the wall (m)
        public float2 reliefCell; public float reliefChance, bayShare, buttressDepth, bayDepth;
        public float2 shelfCell; public float shelfChance; public float2 shelfAlong, shelfOut, shelfThickness;
        public float spireChance; public float2 spireRadius, spireHeight;
        public float2 pillarCell; public float pillarChance; public float2 pillarRadius, pillarGap, pillarLength;
    }

    /// <summary>Everything about one (x, z) column that does not depend on height. Computed once per column.</summary>
    public struct AbyssColumn
    {
        public float2 xz, dir;
        public float r;            // distance from the pit's axis
        public float h;            // surface height outside the pit
        public float pitR0;        // pit radius at the rim, at this angle
        public float sheer;        // 0 = wide ledges, 1 = sheer wall (angular)
        public float floorY;       // pit floor height
        public float riser;        // 0..1, steep terrace / canyon wall: gets 3D rock noise
        public float river;        // 0..1 river channel
        public float waterY;       // water surface, or NoWater
        public float forest;       // 0..1
        public float angle;        // around the pit (radians, 0 .. 2 pi), for wall features
        public float bellR0;       // bell radius at this angle (same outline as the mouth, scaled)

        // Tiers (AbyssTiers.FillColumn), indexed by tier: slab edge distance (-1e3 = none), top height, thickness;
        // the best bridge cross-section (2D signed distance, top, thickness).
        public float4 tEdge, tTop, tTh, bW, bTop, bTh;
        public float4 tRiser, tMesaW, tMesaTop, tWater;   // terrace riser 0..1, mesa 2D distance / top, water surface per tier (NoWater = none)
        public float tierRiver;        // 0..1 river channel on the highest tier at this column (for the stone colour)
        public float waterY2;          // second water surface: tier rivers and ponds (the first is rivers on the surface and the floor lake)
        public int spire;              // index of the nearest connector spire record in tierFeatures, -1 = none
        public float spireDist, spireAngle;
        public float sky, skyBottom;   // distance outside the nearest skylight shaft (negative inside), and its bottom
    }

    /// <summary>
    /// The Abyss: a 3D density field (positive = rock, negative = air, roughly metres to the surface).
    /// A radial layout of forest rim, terraced cliff belt, mountain ring and world wall is cut by a
    /// noisy sinkhole with stepped ledges, undercuts, 3D-noise overhangs, pillars and a spiral path.
    /// Pure functions of (params, position): any chunk can be evaluated on its own, on any thread.
    /// </summary>
    public static class AbyssField
    {
        public const float NoWater = -100000f;
        const float TwoPi = 6.28318530718f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float SMin(float a, float b, float k)
        {
            float h = max(k - abs(a - b), 0f) / k;
            return min(a, b) - h * h * k * 0.25f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float SMax(float a, float b, float k) => -SMin(-a, -b, k);

        public static AbyssColumn Column(in AbyssParams p, float2 xz, bool tiers = true, float yLo = -1e9f, float yHi = 1e9f)
        {
            AbyssColumn c = default;
            c.xz = xz;
            float r0 = length(xz);
            c.r = r0;
            c.dir = r0 > 1e-3f ? xz / r0 : new float2(1f, 0f);
            float2 dir = c.dir;

            // Warped radius: zone borders wander instead of forming perfect rings.
            float2 wq = xz * p.warpScale;
            float2 warp = new float2(WorldNoise.Fbm(wq + p.oWarp, 3), WorldNoise.Fbm(wq + p.oWarp2, 3)) * p.warpAmp;
            float rw = length(xz + warp);

            // Pit outline (noise on the unit circle, so it is periodic in angle).
            c.pitR0 = p.pitRadius * (1f + p.pitShapeAmp * WorldNoise.Fbm(dir * 1.3f + p.oPit, 3));
            c.sheer = smoothstep(-0.25f, 0.35f, noise.snoise(dir * 1.1f + p.oSheer));

            // Forest rim plateau.
            float h = p.rimY + p.plateauHills * WorldNoise.Fbm(xz * 0.004f + p.oHills, 4);
            // Shallow dip towards the rim so the lip reads from a distance.
            h -= 3f * (1f - smoothstep(0f, 60f, r0 - c.pitR0));

            // Terraced cliff belt: noisy base height snapped into flat steps with steep risers.
            float beltT = smoothstep(p.beltStart, p.beltEnd, rw);
            float riser = 0f;
            if (beltT > 0f)
            {
                float hb = p.beltHeight * beltT * (0.65f + 0.7f * WorldNoise.Fbm01(xz * 0.0028f + p.oBelt, 4));
                float s = max(0f, hb / p.terraceSpacing + 0.45f * beltT * noise.snoise(xz * 0.011f + p.oTerrace));
                float i = floor(s), f = s - i;
                float ft = smoothstep(p.terraceSharpness, 1f, f);
                h += (i + ft) * p.terraceSpacing;
                riser = smoothstep(p.terraceSharpness - 0.1f, p.terraceSharpness, f) * saturate(beltT * 3f);
            }

            // Jagged mountain ring, then the world wall.
            float mT = smoothstep(p.mountainStart, p.mountainEnd, rw);
            if (mT > 0f)
            {
                float ridge = WorldNoise.Ridged(xz * 0.0032f + p.oMount, 5);
                h += p.mountainHeight * mT * (0.3f + 0.7f * ridge);
                riser = max(riser, mT * smoothstep(0.55f, 0.8f, ridge));
            }
            float eT = smoothstep(p.edgeStart, p.edgeEnd, rw);
            h = max(h, p.rimY + p.edgeHeight * eT * eT);

            // Radiating canyons with rivers that run to the pit and spill over its rim.
            c.waterY = NoWater;
            float zone = smoothstep(c.pitR0 - 30f, c.pitR0 + 20f, r0) * (1f - smoothstep(p.mountainEnd, p.edgeStart + 80f, rw));
            if (zone > 0f)
            {
                // Angle of the warped position: canyons meander instead of running dead straight.
                float2 wdir = normalizesafe(xz + warp * 1.6f, dir);
                float cn = noise.snoise(wdir * p.canyonFreq + p.oCanyon);
                float gate = smoothstep(0.0f, 0.3f, noise.snoise(dir * 0.6f + p.oCanyonGate));
                float dist = abs(cn) * r0 / (p.canyonFreq * 2f); // ~metres from the canyon's centre line
                float canyon = (1f - smoothstep(p.canyonWidth * 0.55f, p.canyonWidth, dist)) * zone * gate;
                if (canyon > 0f)
                {
                    float floorH = p.rimY - 2f + max(0f, rw - p.beltStart) * p.canyonSlope;
                    float carved = min(h, floorH);
                    riser = max(riser, canyon * (1f - canyon) * 4f * step(floorH + 6f, h));
                    h = lerp(h, carved, canyon);
                    float river = (1f - smoothstep(p.riverWidth * 0.5f, p.riverWidth, dist)) * zone * gate;
                    river *= smoothstep(c.pitR0 + 4f, c.pitR0 + 14f, r0);
                    c.river = river;
                    h -= p.riverDepth * river;
                    if (river > 0.02f) c.waterY = floorH - p.riverDepth * 0.4f;
                }
            }
            c.h = min(h, p.maxHeight);
            c.riser = riser;

            // Pit floor: rubble hills, talus slopes against the walls, a lake in the hollows.
            c.bellR0 = c.pitR0 * max(1f, p.bellRadius / max(p.pitRadius, 1f));
            float rr = r0 / max(c.bellR0, 1f);
            c.floorY = p.pitFloorY + p.floorNoise * WorldNoise.Fbm(xz * 0.008f + p.oFloor, 3) + p.talus * smoothstep(0.55f, 1f, rr);
            if (r0 < c.bellR0 + 10f) c.waterY = max(c.waterY, p.lakeY);

            c.forest = WorldNoise.Fbm01(xz * 0.006f + p.oForest, 3);

            c.angle = AbyssWall.Angle(dir);
            if (tiers) AbyssTiers.FillColumn(p, ref c, yLo, yHi);
            else AbyssTiers.ClearColumn(ref c);
            return c;
        }

        /// <summary>
        /// Pit radius at height y. The shaft keeps its rim radius all the way down (no funnel). Every ledgeSpacing
        /// metres a ledge juts out from the wall: a near-flat top at the band boundary and an underside that tapers
        /// back into the wall, so each one is a grapple point and a place to land. Ledges come in broken arcs
        /// (a noise per band and angle decides where they exist), narrower on sheer walls; between ledges the wall
        /// is recessed by the undercut.
        /// </summary>
        /// <summary>0 in the throat under the mouth, 1 once the bell has flared out to its full radius.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float BellT(in AbyssParams p, float y) => smoothstep(p.bellThroat, p.bellThroat + max(p.bellFlare, 1f), p.rimY - y);

        /// <summary>The wall radius at height y before ledges and relief: the mouth outline, flaring out to the bell.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float WallRadius(in AbyssParams p, in AbyssColumn c, float y) => lerp(c.pitR0, c.bellR0, BellT(p, y));

        /// <summary>Nominal (outline-free) wall radius at height y: the scale wall features are laid out at.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float NominalRadius(in AbyssParams p, float y) => lerp(p.pitRadius, max(p.pitRadius, p.bellRadius), BellT(p, y));

        public static float PitRadius(in AbyssParams p, in AbyssColumn c, float y) => PitRadius(p, c, y, WallRadius(p, c, y));

        public static float PitRadius(in AbyssParams p, in AbyssColumn c, float y, float wall)
        {
            float t = max(0f, p.rimY - y);
            float s = t / p.ledgeSpacing;
            float i = floor(s), f = s - i;
            if (i < 1f) return wall;      // no ledge right at the rim lip

            float3 q = new float3(c.dir.x * 1.7f + p.oLedge.x, c.dir.y * 1.7f + p.oLedge.y, i * 0.73f + p.oLedge.z);
            float arc = smoothstep(-0.15f, 0.3f, noise.snoise(q));
            float var = noise.snoise(q * 2.3f + 11.1f);
            float width = max(0f, p.ledgeWidth + p.ledgeVar * var) * lerp(p.sheerLedge, 1f, 1f - c.sheer) * arc;
            float ledge = width * smoothstep(0f, 0.03f, f) * (1f - smoothstep(0.07f, 0.34f, f));
            float recess = smoothstep(0.4f, 0.55f, f) * (1f - smoothstep(0.8f, 0.97f, f));
            return wall - ledge + p.undercut * recess;
        }

        /// <summary>Signed vertical distance info for the spiral path: shelf density (positive inside the shelf).</summary>
        public static float SpiralShelf(in AbyssParams p, in AbyssColumn c, float y, float pitR, out float headroom) => SpiralShelf(p, c, y, pitR, out headroom, out _);

        /// <summary>Shelf density (positive inside the shelf), a 0..1 mask for "just above the path", and the carve:
        /// positive inside the guaranteed-headroom box above the shelf (forced to air).</summary>
        public static float SpiralShelf(in AbyssParams p, in AbyssColumn c, float y, float pitR, out float headroom, out float carve)
        {
            headroom = 0f;
            carve = -1e6f;
            if (p.spiral == 0) return -1e6f;
            float a = atan2(c.dir.y, c.dir.x) - p.spiralStartAngle;
            a -= TwoPi * floor(a / TwoPi);
            float s = (p.rimY - y) / p.spiralPitch - a / TwoPi;
            float k = round(s);
            float e = (s - k) * p.spiralPitch; // > 0: below the shelf's top surface
            float topY = p.rimY - (k + a / TwoPi) * p.spiralPitch;
            if (k < 0f || topY < c.floorY - 4f) return -1e6f;
            float inShelf = c.r - (pitR - p.spiralWidth);
            // Keep the wall noise from bulging over the path.
            headroom = saturate((inShelf + 6f) / 6f) * (1f - smoothstep(6f, 9f, -e)) * (1f - smoothstep(p.spiralThickness, p.spiralThickness + 3f, e));
            // Guaranteed headroom: a 3.2 m tall box of air over the whole width of the shelf.
            carve = min(min(inShelf + 0.5f, -e), 3.2f + e);
            float vertical = p.spiralThickness * 0.5f - abs(e - p.spiralThickness * 0.5f);
            return min(inShelf, vertical);
        }

        public static float Density(in AbyssParams p, in AbyssColumn c, float3 pos)
        {
            float y = pos.y;
            float d = c.h - y;

            // The pit: a smooth intersection with "outside the shaft".
            float wall = WallRadius(p, c, y);
            bool near = AbyssWall.Near(p, c, wall);
            float relief = near ? AbyssWall.Relief(p, c, y) : 0f;
            float pitR = PitRadius(p, c, y, wall) + relief;
            d = SMin(d, c.r - pitR, 6f);

            // Floor.
            d = SMax(d, c.floorY - y, 10f);

            float wallMask = 1f - smoothstep(12f, 40f, abs(c.r - pitR));

            // Shelves, spires and pillars. Near them their own mask decides where rock noise goes (not on the flat tops).
            float featureMask = 0f, influence = 0f;
            if (near)
            {
                float solid = AbyssWall.Solids(p, c, pos, wall + relief, out featureMask);
                if (solid > -1e5f)
                {
                    d = SMax(d, solid, 5f);
                    influence = smoothstep(-10f, 2f, solid);
                }
            }

            // Tier floors across the bell.
            float tier = AbyssTiers.Density(p, c, y, out float tierMask);
            if (tier > -1e5f)
            {
                d = SMax(d, tier, 6f);
                float ti = smoothstep(-10f, 2f, tier);
                if (ti > influence) { influence = ti; featureMask = tierMask; }
            }

            // Connector spires between tiers: a core (with rock noise) and a spiral ledge (added after the noise).
            float spireLedge = -1e6f, spireHead = 0f;
            if (c.spire >= 0)
            {
                float core = AbyssTiers.Spire(p, c, y, out spireLedge, out spireHead);
                if (core > -1e5f)
                {
                    d = SMax(d, core, 8f);
                    float si = smoothstep(-10f, 2f, core);
                    if (si > influence) { influence = si; featureMask = 1f - smoothstep(4f, 20f, abs(core)); }
                }
            }

            // Skylights: shafts through the bell's ceiling, from the surface down into the bell.
            if (c.sky < 40f && y > c.skyBottom - 20f)
            {
                d = SMin(d, max(c.sky, c.skyBottom - y), 8f);
                wallMask = max(wallMask, (1f - smoothstep(10f, 30f, abs(c.sky))) * step(c.skyBottom, y));
            }

            // Spiral shelf (added after the noise so the path stays clean).
            float headroom, carve;
            float shelf = SpiralShelf(p, c, y, pitR, out headroom, out carve);

            // 3D rock noise on steep faces only: overhangs, alcoves and horizontal strata.
            if (y > p.rimY + 12f) wallMask = 0f;
            float mask = lerp(max(wallMask, c.riser), featureMask, influence) * (1f - headroom) * (1f - spireHead);
            if (mask > 0f && abs(d) < p.wallNoiseAmp + 6f)
            {
                float3 q = pos * p.wallNoiseScale;
                q.y *= p.wallNoiseStretch;
                float n = noise.snoise(q + p.oRock) * 0.65f + noise.snoise(q * 2.7f + p.oRock2) * 0.35f;
                d += p.wallNoiseAmp * n * mask;
            }

            if (shelf > -1e5f)
            {
                d = min(d, -carve);   // carve the headroom (only bites where carve > 0)
                d = max(d, shelf);
            }
            if (spireLedge > -1e5f) d = max(d, spireLedge);
            return d;
        }

        /// <summary>Convenience: full density at a point (computes the column; slow for many points).</summary>
        public static float Density(in AbyssParams p, float3 pos)
        {
            var c = Column(p, pos.xz);
            return Density(p, c, pos);
        }

        /// <summary>Highest solid surface at (x, z) below startY (marching down, then bisecting).</summary>
        public static float SurfaceY(in AbyssParams p, float2 xz, float startY = 520f, float minY = -100000f)
        {
            var c = Column(p, xz);
            float prevY = startY;
            float prevD = Density(p, c, new float3(xz.x, prevY, xz.y));
            if (prevD > 0f) return startY;
            for (float y = startY - 1f; y >= minY; y -= 1f)
            {
                float d = Density(p, c, new float3(xz.x, y, xz.y));
                if (d > 0f)
                {
                    float lo = y, hi = prevY;
                    for (int i = 0; i < 12; i++)
                    {
                        float mid = (lo + hi) * 0.5f;
                        if (Density(p, c, new float3(xz.x, mid, xz.y)) > 0f) lo = mid; else hi = mid;
                    }
                    return (lo + hi) * 0.5f;
                }
                prevY = y;
                prevD = d;
            }
            return minY;
        }

        /// <summary>Top of the spiral path at angle a (radians from its start), and its centre radius.</summary>
        public static float SpiralTopY(in AbyssParams p, float turnsFromStart) => p.rimY - turnsFromStart * p.spiralPitch;
    }
}
