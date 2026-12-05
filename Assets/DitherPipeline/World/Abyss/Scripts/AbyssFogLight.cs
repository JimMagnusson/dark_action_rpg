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
    /// <summary>
    /// Light in the air, for the volumetric fog. The exposure bake only lights cells next to a surface
    /// (open air is just "255"), so this is a second, coarser bake over the same occupancy grid: every
    /// cell (factor x the exposure cell, 32 m by default) casts a few rays along the light direction
    /// (R = direct light: shafts under the well and the skylights) and a few over the sky (G = sky light:
    /// how enclosed the air is). Laid out x, y, z (x fastest) so it uploads straight into a Texture3D.
    /// Baked in Burst in about a second and cached on disk next to the exposure cache.
    /// </summary>
    public class AbyssFogLight : IDisposable
    {
        public NativeArray<byte> data; // RG pairs
        public int3 dims;
        public float3 min;
        public float cell;
        public double bakeMs;
        public bool fromCache;

        public const int DirectRays = 7, SkyRays = 10;

        public static string CachePath(AbyssSettings s, int factor) =>
            Path.Combine(Application.persistentDataPath, $"abyss_foglight_{s.seed}_{s.ShapeHash():x8}_{factor}.bin");

        /// <summary>Loads the cached bake, or bakes from the exposure occupancy. With no exposure given (the edit-mode preview
        /// drops it after building) the exposure is loaded from its own cache for the bake and released again.</summary>
        public static AbyssFogLight BakeOrLoad(AbyssSettings s, AbyssExposure e, int factor = 2, bool useCache = true)
        {
            factor = Mathf.Max(1, factor);
            s.ExposureBounds(out var eMin, out var eDims);
            var f = new AbyssFogLight { cell = s.exposureCell * factor, min = eMin };
            f.dims = max(eDims / factor, 1);
            int total = f.dims.x * f.dims.y * f.dims.z;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string path = CachePath(s, factor);

            if (useCache && File.Exists(path))
            {
                try
                {
                    var bytes = File.ReadAllBytes(path);
                    if (bytes.Length == total * 2)
                    {
                        f.data = new NativeArray<byte>(bytes, Allocator.Persistent);
                        f.fromCache = true;
                        f.bakeMs = sw.Elapsed.TotalMilliseconds;
                        return f;
                    }
                }
                catch (Exception ex) { Debug.LogWarning("[Abyss] Fog light cache unreadable, re-baking: " + ex.Message); }
            }

            bool own = e == null || !e.occupancy.IsCreated;
            if (own) e = AbyssExposure.BakeOrLoad(s);
            f.data = new NativeArray<byte>(total * 2, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            var direct = Cone(DirectRays, s.shaftCone, s.shaftDirection);
            var sky = Hemisphere(SkyRays);
            var job = new FogLightJob
            {
                occ = e.occupancy, occDims = e.dims, dims = f.dims, factor = factor,
                direct = direct, sky = sky, directStrength = s.shaftStrength, data = f.data,
            };
            job.Schedule(total, 128).Complete();
            direct.Dispose();
            sky.Dispose();
            if (own) e.Dispose();
            f.bakeMs = sw.Elapsed.TotalMilliseconds;

            if (useCache)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, f.data.ToArray());
                }
                catch (Exception ex) { Debug.LogWarning("[Abyss] Could not write fog light cache: " + ex.Message); }
            }
            return f;
        }

        /// <summary>A Texture3D (RG8, bilinear, clamped) of the bake. The CPU copy is dropped after the upload.</summary>
        public Texture3D CreateTexture()
        {
            var tex = new Texture3D(dims.x, dims.y, dims.z, TextureFormat.RG16, false)
            {
                name = "AbyssFogLight", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };
            tex.SetPixelData(data, 0);
            tex.Apply(false, true);
            return tex;
        }

        public void Dispose()
        {
            if (data.IsCreated) data.Dispose();
        }

        static NativeArray<float3> Hemisphere(int n)
        {
            var dirs = new NativeArray<float3>(n, Allocator.TempJob);
            float golden = PI * (3f - sqrt(5f));
            for (int i = 0; i < n; i++)
            {
                float u = (i + 0.5f) / n;
                float r = sqrt(u), a = i * golden;
                dirs[i] = normalize(new float3(r * cos(a), max(sqrt(max(0f, 1f - u)), 0.05f), r * sin(a)));
            }
            return dirs;
        }

        /// <summary>The light axis (tilted dir.x degrees from straight up towards heading dir.y) plus rays spread over the cone.</summary>
        static NativeArray<float3> Cone(int n, float cone, Vector2 dir)
        {
            var dirs = new NativeArray<float3>(n, Allocator.TempJob);
            float tilt = dir.x * Mathf.Deg2Rad, head = dir.y * Mathf.Deg2Rad;
            float3 axis = normalize(new float3(sin(tilt) * sin(head), cos(tilt), sin(tilt) * cos(head)));
            float3 t = normalize(cross(axis, abs(axis.x) < 0.9f ? new float3(1, 0, 0) : new float3(0, 0, 1)));
            float3 b = cross(axis, t);
            float tanC = tan(Mathf.Clamp(cone, 0.5f, 45f) * Mathf.Deg2Rad);
            dirs[0] = axis;
            for (int i = 1; i < n; i++)
            {
                float a = (i - 1) * (2f * PI / (n - 1));
                dirs[i] = normalize(axis + (t * cos(a) + b * sin(a)) * tanC);
            }
            return dirs;
        }

        [BurstCompile(CompileSynchronously = true)]
        struct FogLightJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<byte> occ;
            public int3 occDims, dims;
            public int factor;
            [ReadOnly] public NativeArray<float3> direct, sky;
            public float directStrength;
            [NativeDisableParallelForRestriction, WriteOnly] public NativeArray<byte> data;

            byte Occ(int3 i) => occ[(i.y * occDims.z + i.z) * occDims.x + i.x];

            public void Execute(int index)
            {
                int x = index % dims.x;
                int y = (index / dims.x) % dims.y;
                int z = index / (dims.x * dims.y);
                // Centre of this cell in occupancy-cell units.
                float3 start = (new float3(x, y, z) + 0.5f) * factor;
                int3 c = clamp((int3)floor(start), 0, occDims - 1);
                byte r = 0, g = 0;
                if (Occ(c) == 0)
                {
                    int lit = 0, open = 0;
                    for (int i = 0; i < direct.Length; i++) if (Open(start, direct[i])) lit++;
                    for (int i = 0; i < sky.Length; i++) if (Open(start, sky[i])) open++;
                    r = (byte)clamp((int)round(lit / (float)direct.Length * directStrength * 255f), 0, 255);
                    g = (byte)clamp((int)round(open / (float)sky.Length * 255f), 0, 255);
                }
                data[index * 2] = r;
                data[index * 2 + 1] = g;
            }

            bool Open(float3 start, float3 d)
            {
                float len = max(110f, occDims.y * 1.3f);
                for (float t = 0.8f; t < len; t += 0.7f)
                {
                    int3 c = (int3)floor(start + d * t);
                    if (c.y >= occDims.y || c.x < 0 || c.z < 0 || c.x >= occDims.x || c.z >= occDims.z) return true;
                    if (c.y < 0 || Occ(c) != 0) return false;
                }
                return true;
            }
        }
    }
}
