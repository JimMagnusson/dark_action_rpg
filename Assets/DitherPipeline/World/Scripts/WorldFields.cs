using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace DitherPipeline.World
{
    /// <summary>
    /// Deterministic integer hashing. Every placement decision in the world comes from
    /// Hash(cell, seed, salt), so any cell can be evaluated on its own, in any order, on any thread.
    /// </summary>
    public static class WorldHash
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Mix(uint h)
        {
            h ^= h >> 16; h *= 0x7FEB352Du;
            h ^= h >> 15; h *= 0x846CA68Bu;
            h ^= h >> 16;
            return h;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Hash(int x, int z, uint seed, uint salt)
        {
            uint h = Mix(seed * 0x9E3779B9u + salt * 0x85EBCA6Bu + 0x632BE5ABu);
            h = Mix(h ^ ((uint)x * 0x27D4EB2Du));
            h = Mix(h ^ ((uint)z * 0x165667B1u));
            return h;
        }

        /// <summary>Uniform float in [0, 1) from the top 24 bits.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ToFloat01(uint h) => (h >> 8) * (1f / 16777216f);

        /// <summary>Steps a hash-derived state; use for several independent values from one cell.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Next(ref uint state)
        {
            state = Mix(state + 0x9E3779B9u);
            return state;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float NextFloat(ref uint state) => ToFloat01(Next(ref state));

        /// <summary>A per-seed offset into noise space, so each field and each seed reads different noise.</summary>
        public static float2 SeedOffset(uint seed, uint salt)
        {
            uint h = Hash(0, 0, seed, salt);
            return new float2((h & 0xFFFF) / 65535f, (h >> 16) / 65535f) * 2000f - 1000f;
        }
    }

    public static class WorldNoise
    {
        /// <summary>Fractal simplex noise, roughly in [-1, 1].</summary>
        public static float Fbm(float2 p, int octaves)
        {
            float sum = 0f, amp = 1f, norm = 0f;
            for (int i = 0; i < octaves; i++)
            {
                sum += noise.snoise(p) * amp;
                norm += amp;
                amp *= 0.5f;
                p = p * 2.03f + new float2(17.31f, -9.17f);
            }
            return sum / norm;
        }

        public static float Fbm01(float2 p, int octaves) => saturate(Fbm(p, octaves) * 0.5f + 0.5f);

        public static float Noise01(float2 p) => saturate(noise.snoise(p) * 0.5f + 0.5f);

        /// <summary>Ridged multifractal in [0, 1]: sharp crests, good for mountain chains.</summary>
        public static float Ridged(float2 p, int octaves)
        {
            float sum = 0f, amp = 0.5f, weight = 1f, norm = 0f;
            for (int i = 0; i < octaves; i++)
            {
                float n = 1f - abs(noise.snoise(p));
                n *= n * weight;
                weight = saturate(n * 2f);
                sum += n * amp;
                norm += amp;
                amp *= 0.5f;
                p = p * 2.1f + new float2(-5.3f, 11.7f);
            }
            return sum / norm;
        }
    }

    /// <summary>A flattened, cleared building site (ruins, graveyards...). Sites never overlap.</summary>
    public struct StructureSite
    {
        public float2 center;
        public float height;      // flattened ground height
        public float flatRadius;  // fully flat inside this radius
        public float blendRadius; // blends back to natural terrain over this distance
        public float clearRadius; // no scatter inside this radius
        public float yaw;         // facing, radians
        public int type;          // StructureType
        public uint seed;
    }

    /// <summary>Everything the world knows about one point. All of it is computed, nothing is stored.</summary>
    public struct FieldSample
    {
        public float height;         // final terrain height
        public float waterSurface;   // water level of the nearest river or lake
        public float waterDepth;     // waterSurface - height; > 0 means under water
        public float riverDist;      // metres from the river's edge (negative inside the river)
        public float pathDist;       // metres from the path's edge (negative on the path)
        public float forest;         // 0..1 forest coverage
        public float clearing;       // 0..1 clearing inside forests
        public float grass;          // 0..1 grass coverage
        public float structure;      // 0..1 flatten weight of a structure site
        public float structureClear; // 1 inside a site's clear radius
    }

    /// <summary>Blittable copy of the noise settings (built from WorldGenSettings) for Burst jobs.</summary>
    public struct WorldFieldParams
    {
        public uint seed;
        // per-field noise offsets (derived from the seed)
        public float2 oCont, oHills, oMount, oMountMask, oRiver, oWarpA, oWarpB, oLake, oPath, oPathWarpA, oPathWarpB, oPathPresence, oForest, oClearing, oGrass;

        public float baseHeight, continentFrequency, continentAmplitude;
        public float hillFrequency, hillAmplitude; public int hillOctaves;
        public float mountainFrequency, mountainAmplitude, mountainMaskFrequency, mountainMaskLow, mountainMaskHigh;

        public float riverFrequency, riverHalfWidth, bankWidth, valleyWidth, riverDepth, waterDrop;
        public float riverWarpFrequency, riverWarpAmplitude, lakeFrequency, lakeThreshold, lakeWiden;

        public float pathFrequency, pathHalfWidth, pathWarpFrequency, pathWarpAmplitude, pathPresenceFrequency, pathPresenceThreshold;

        public float forestFrequency, forestLow, forestHigh, clearingFrequency, clearingThreshold;
        public float grassFrequency, grassLow, grassHigh;
    }

    /// <summary>
    /// The world's rules: pure functions of (x, z) and the seed. Used by the chunk jobs (Burst),
    /// the scatter, the editor map and gameplay queries, so they always agree.
    /// </summary>
    public static class WorldFields
    {
        /// <summary>Converts |noise| near a zero crossing to metres (simplex noise slope is roughly 2 per unit).</summary>
        public const float GradScale = 2.0f;

        public static float Forest(in WorldFieldParams p, float2 pos)
            => smoothstep(p.forestLow, p.forestHigh, WorldNoise.Fbm01(pos * p.forestFrequency + p.oForest, 3));

        /// <summary>Terrain height only (what slopes and placement need).</summary>
        public static float Height(in WorldFieldParams p, float2 pos, NativeArray<StructureSite> sites)
        {
            Evaluate(p, pos, sites, false, out var s);
            return s.height;
        }

        public static FieldSample Sample(in WorldFieldParams p, float2 pos, NativeArray<StructureSite> sites)
        {
            Evaluate(p, pos, sites, true, out var s);
            return s;
        }

        /// <summary>Height gradient (dh/dx, dh/dz) by central differences.</summary>
        public static float2 Gradient(in WorldFieldParams p, float2 pos, NativeArray<StructureSite> sites, float e = 0.75f)
        {
            float hx = Height(p, pos + new float2(e, 0f), sites) - Height(p, pos - new float2(e, 0f), sites);
            float hz = Height(p, pos + new float2(0f, e), sites) - Height(p, pos - new float2(0f, e), sites);
            return new float2(hx, hz) / (2f * e);
        }

        public static float SlopeDegrees(float2 gradient) => degrees(atan(length(gradient)));

        static void Evaluate(in WorldFieldParams p, float2 pos, NativeArray<StructureSite> sites, bool full, out FieldSample s)
        {
            s = default;

            // ---- Rivers: where a domain-warped noise crosses zero. The warp makes them meander;
            //      a separate lake noise widens them into lakes.
            float2 warp = new float2(noise.snoise(pos * p.riverWarpFrequency + p.oWarpA),
                                     noise.snoise(pos * p.riverWarpFrequency + p.oWarpB)) * p.riverWarpAmplitude;
            float rn = noise.snoise((pos + warp) * p.riverFrequency + p.oRiver);
            float lake = WorldNoise.Noise01(pos * p.lakeFrequency + p.oLake);
            float halfWidth = p.riverHalfWidth + p.lakeWiden * smoothstep(p.lakeThreshold, p.lakeThreshold + 0.12f, lake);
            s.riverDist = abs(rn) / (p.riverFrequency * GradScale) - halfWidth;

            // ---- Height: slow continental swell + hills + masked ridged mountains. Hills and mountains
            //      fade out towards rivers, so rivers run through flat valley floors and stay level.
            float cont = p.baseHeight + WorldNoise.Fbm(pos * p.continentFrequency + p.oCont, 3) * p.continentAmplitude;
            float hills = WorldNoise.Fbm01(pos * p.hillFrequency + p.oHills, p.hillOctaves) * p.hillAmplitude;
            float mask = smoothstep(p.mountainMaskLow, p.mountainMaskHigh,
                                    WorldNoise.Noise01(pos * p.mountainMaskFrequency + p.oMountMask));
            float mount = mask > 0f ? WorldNoise.Ridged(pos * p.mountainFrequency + p.oMount, 4) * p.mountainAmplitude * mask : 0f;
            float valley = smoothstep(0f, p.valleyWidth, s.riverDist);
            float land = cont + (hills + mount) * valley;

            s.waterSurface = cont - p.waterDrop;
            float bed = s.waterSurface - p.riverDepth;
            float bank = smoothstep(-halfWidth * 0.6f, p.bankWidth, s.riverDist);
            float h = lerp(bed, land, bank);

            // ---- Structure sites flatten the ground under them.
            for (int i = 0; i < sites.Length; i++)
            {
                var site = sites[i];
                float d = distance(pos, site.center);
                float w = 1f - smoothstep(site.flatRadius, site.flatRadius + site.blendRadius, d);
                if (w > s.structure)
                {
                    s.structure = w;
                    h = lerp(h, site.height, w);
                }
                if (d < site.clearRadius) s.structureClear = 1f;
            }

            s.height = h;
            s.waterDepth = s.waterSurface - h;
            if (!full) return;

            // ---- Paths: another warped zero crossing, only where a presence noise allows it.
            float2 pw = new float2(noise.snoise(pos * p.pathWarpFrequency + p.oPathWarpA),
                                   noise.snoise(pos * p.pathWarpFrequency + p.oPathWarpB)) * p.pathWarpAmplitude;
            float pn = noise.snoise((pos + pw) * p.pathFrequency + p.oPath);
            float presence = WorldNoise.Noise01(pos * p.pathPresenceFrequency + p.oPathPresence);
            s.pathDist = presence > p.pathPresenceThreshold
                ? abs(pn) / (p.pathFrequency * GradScale) - p.pathHalfWidth
                : 1000f;

            s.forest = Forest(p, pos);
            s.clearing = smoothstep(p.clearingThreshold, p.clearingThreshold + 0.06f,
                                    WorldNoise.Noise01(pos * p.clearingFrequency + p.oClearing));
            s.grass = smoothstep(p.grassLow, p.grassHigh, WorldNoise.Fbm01(pos * p.grassFrequency + p.oGrass, 2));
        }
    }
}
