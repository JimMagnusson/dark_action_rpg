using System;
using System.IO;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

namespace DitherPipeline.World
{
    /// <summary>Read-only view of the exposure grid, passed into jobs.</summary>
    public struct ExposureGrid
    {
        [ReadOnly] public NativeArray<byte> data;
        public int3 dims;
        public float3 min;
        public float cell;
        public int valid;

        /// <summary>Sky visibility in [0, 1] at a world position (trilinear). 1 when no bake exists.</summary>
        public float Sample(float3 world)
        {
            if (valid == 0) return 1f;
            float3 g = (world - min) / cell - 0.5f;
            if (g.y >= dims.y - 1) return 1f;
            // Below the baked region (a deep shaft): keep the bottom row's value and fade it out with depth.
            float below = max(0f, -g.y * cell);
            float deep = lerp(1f, DeepExposure, saturate(below / DeepFadeDistance));
            g = clamp(g, 0f, (float3)(dims - 1) - 0.001f);
            int3 i = (int3)floor(g);
            float3 f = g - i;
            float c000 = At(i), c100 = At(i + new int3(1, 0, 0)), c010 = At(i + new int3(0, 1, 0)), c110 = At(i + new int3(1, 1, 0));
            float c001 = At(i + new int3(0, 0, 1)), c101 = At(i + new int3(1, 0, 1)), c011 = At(i + new int3(0, 1, 1)), c111 = At(i + new int3(1, 1, 1));
            float x00 = lerp(c000, c100, f.x), x10 = lerp(c010, c110, f.x), x01 = lerp(c001, c101, f.x), x11 = lerp(c011, c111, f.x);
            return lerp(lerp(x00, x10, f.y), lerp(x01, x11, f.y), f.z) * (1f / 255f) * deep;
        }

        /// <summary>Exposure left at the bottom of a deep shaft, and the depth below the bake it takes to get there.</summary>
        public const float DeepExposure = 0.05f, DeepFadeDistance = 600f;

        float At(int3 i)
        {
            i = clamp(i, 0, dims - 1);
            return data[(i.y * dims.z + i.z) * dims.x + i.x];
        }
    }

    /// <summary>
    /// PEAK-style occlusion bake: a coarse occupancy grid of the whole bounded world, then rays from every
    /// cell near a surface to see how much sky it can see. Baked once per seed (a second or two in Burst)
    /// and cached on disk. Drives darkness with depth, plant placement, mist and anything else that
    /// cares about "how enclosed is this spot".
    /// </summary>
    public class AbyssExposure : IDisposable
    {
        public NativeArray<byte> occupancy; // 1 = rock
        public NativeArray<byte> exposure;  // 0..255 sky visibility
        public int3 dims;
        public float3 min;
        public float cell;
        public double bakeMs;
        public bool fromCache;

        public ExposureGrid Grid => new ExposureGrid { data = exposure, dims = dims, min = min, cell = cell, valid = exposure.IsCreated ? 1 : 0 };

        public static string CachePath(AbyssSettings s) =>
            Path.Combine(Application.persistentDataPath, $"abyss_exposure_{s.seed}_{s.ShapeHash():x8}.bin");

        public static AbyssExposure BakeOrLoad(AbyssSettings s, bool useCache = true)
        {
            var e = new AbyssExposure();
            e.cell = s.exposureCell;
            s.ExposureBounds(out e.min, out e.dims);
            int nxz = e.dims.x;
            int total = e.dims.x * e.dims.y * e.dims.z;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            string path = CachePath(s);
            if (useCache && File.Exists(path))
            {
                try
                {
                    var bytes = File.ReadAllBytes(path);
                    if (bytes.Length == total * 2)
                    {
                        e.occupancy = new NativeArray<byte>(total, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                        e.exposure = new NativeArray<byte>(total, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                        NativeArray<byte>.Copy(bytes, 0, e.occupancy, 0, total);
                        NativeArray<byte>.Copy(bytes, total, e.exposure, 0, total);
                        e.fromCache = true;
                        e.bakeMs = sw.Elapsed.TotalMilliseconds;
                        return e;
                    }
                }
                catch (Exception ex) { Debug.LogWarning("[Abyss] Exposure cache unreadable, re-baking: " + ex.Message); }
            }

            e.occupancy = new NativeArray<byte>(total, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            e.exposure = new NativeArray<byte>(total, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            var dirs = RayDirections(Mathf.Max(4, s.exposureRays));
            var shafts = ShaftDirections(Mathf.Max(0, s.shaftRays), s.shaftCone, s.shaftDirection);
            var occJob = new OccupancyJob { p = s.BuildParams(), dims = e.dims, min = e.min, cell = e.cell, occupancy = e.occupancy };
            var h = occJob.Schedule(nxz * nxz, 16);
            var expJob = new ExposureJob { dims = e.dims, cell = e.cell, occupancy = e.occupancy, dirs = dirs, shafts = shafts, shaftStrength = s.shaftStrength, exposure = e.exposure };
            h = expJob.Schedule(total, 256, h);
            h.Complete();
            dirs.Dispose();
            shafts.Dispose();
            e.bakeMs = sw.Elapsed.TotalMilliseconds;

            if (useCache)
            {
                try
                {
                    var bytes = new byte[total * 2];
                    NativeArray<byte>.Copy(e.occupancy, 0, bytes, 0, total);
                    NativeArray<byte>.Copy(e.exposure, 0, bytes, total, total);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, bytes);
                }
                catch (Exception ex) { Debug.LogWarning("[Abyss] Could not write exposure cache: " + ex.Message); }
            }
            return e;
        }

        /// <summary>Cosine-weighted upper-hemisphere directions (Fibonacci spiral): a plain average is the sky-view factor.</summary>
        static NativeArray<float3> RayDirections(int n)
        {
            var dirs = new NativeArray<float3>(n, Allocator.TempJob);
            float golden = PI * (3f - sqrt(5f));
            for (int i = 0; i < n; i++)
            {
                float u = (i + 0.5f) / n;          // uniform on the disk -> cosine-weighted on the hemisphere
                float r = sqrt(u);
                float a = i * golden;
                float y = sqrt(max(0f, 1f - u));
                dirs[i] = normalize(new float3(r * cos(a), max(y, 0.04f), r * sin(a)));
            }
            return dirs;
        }

        /// <summary>Direct light: directions spread evenly over a cone (half angle in degrees) around the light, which is tilted
        /// from straight up by dir.x degrees towards compass heading dir.y.</summary>
        static NativeArray<float3> ShaftDirections(int n, float cone, Vector2 dir)
        {
            var dirs = new NativeArray<float3>(n, Allocator.TempJob);
            float tilt = dir.x * Mathf.Deg2Rad, head = dir.y * Mathf.Deg2Rad;
            float3 axis = normalize(new float3(sin(tilt) * sin(head), cos(tilt), sin(tilt) * cos(head)));
            float3 t = normalize(cross(axis, abs(axis.x) < 0.9f ? new float3(1, 0, 0) : new float3(0, 0, 1)));
            float3 b = cross(axis, t);
            float golden = PI * (3f - sqrt(5f));
            float tanC = tan(Mathf.Clamp(cone, 0.5f, 45f) * Mathf.Deg2Rad);
            for (int i = 0; i < n; i++)
            {
                float r = sqrt((i + 0.5f) / n) * tanC;
                float a = i * golden;
                dirs[i] = normalize(axis + (t * cos(a) + b * sin(a)) * r);
            }
            return dirs;
        }

        public void Dispose()
        {
            if (occupancy.IsCreated) occupancy.Dispose();
            if (exposure.IsCreated) exposure.Dispose();
        }

        [BurstCompile(CompileSynchronously = true)]
        struct OccupancyJob : IJobParallelFor
        {
            [ReadOnly] public AbyssParams p;
            public int3 dims;
            public float3 min;
            public float cell;
            [NativeDisableParallelForRestriction, WriteOnly] public NativeArray<byte> occupancy;

            public void Execute(int column)
            {
                int x = column % dims.x, z = column / dims.x;
                float2 xz = min.xz + (new float2(x, z) + 0.5f) * cell;
                var c = AbyssField.Column(p, xz);
                for (int y = 0; y < dims.y; y++)
                {
                    float wy = min.y + (y + 0.5f) * cell;
                    occupancy[(y * dims.z + z) * dims.x + x] = (byte)(AbyssField.Density(p, c, new float3(xz.x, wy, xz.y)) > 0f ? 1 : 0);
                }
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct ExposureJob : IJobParallelFor
        {
            public int3 dims;
            public float cell;
            [ReadOnly] public NativeArray<byte> occupancy;
            [ReadOnly] public NativeArray<float3> dirs;
            [ReadOnly] public NativeArray<float3> shafts;
            public float shaftStrength;
            [WriteOnly] public NativeArray<byte> exposure;

            byte Occ(int3 i) => occupancy[(i.y * dims.z + i.z) * dims.x + i.x];

            public void Execute(int index)
            {
                int x = index % dims.x;
                int z = (index / dims.x) % dims.z;
                int y = index / (dims.x * dims.z);
                var me = new int3(x, y, z);
                byte self = Occ(me);

                // Only cells next to a surface matter; elsewhere: rock = 0, open air = 255.
                bool mixed = false;
                for (int dy = -1; dy <= 1 && !mixed; dy++)
                    for (int dz = -1; dz <= 1 && !mixed; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int3 n = me + new int3(dx, dy, dz);
                            if (any(n < 0) || any(n >= dims)) continue;
                            if (Occ(n) != self) { mixed = true; break; }
                        }
                if (!mixed) { exposure[index] = (byte)(self != 0 ? 0 : 255); return; }

                float3 start = (float3)me + 0.5f;
                int open = 0;
                for (int r = 0; r < dirs.Length; r++)
                    if (Open(start, dirs[r])) open++;
                float sky = open / (float)dirs.Length;
                if (shafts.Length > 0)
                {
                    int lit = 0;
                    for (int r = 0; r < shafts.Length; r++)
                        if (Open(start, shafts[r])) lit++;
                    sky = max(sky, lit / (float)shafts.Length * shaftStrength);
                }
                exposure[index] = (byte)clamp((int)round(sky * 255f), 0, 255);
            }

            /// <summary>True when a ray from a cell reaches the sky (leaves the grid other than through the bottom).</summary>
            bool Open(float3 start, float3 d)
            {
                for (float t = 1.2f; t < max(110f, dims.y * 1.3f); t += 0.7f)
                {
                    int3 c = (int3)floor(start + d * t);
                    if (c.y >= dims.y || c.x < 0 || c.z < 0 || c.x >= dims.x || c.z >= dims.z) return true; // sky
                    if (c.y < 0 || Occ(c) != 0) return false;
                }
                return true;
            }
        }
    }
}
