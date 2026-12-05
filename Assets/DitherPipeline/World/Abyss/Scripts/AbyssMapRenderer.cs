using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

namespace DitherPipeline.World
{
    public enum AbyssMapMode { TopDown, CrossSection }

    /// <summary>
    /// Debug maps of the Abyss: a shaded top-down view of the whole world, and a vertical cross-section
    /// through the centre (rock, air tinted by the exposure bake, water, the spiral path).
    /// </summary>
    public static class AbyssMapRenderer
    {
        static readonly float4 Rock = new float4(0.32f, 0.30f, 0.28f, 1f);
        static readonly float4 Forest = new float4(0.20f, 0.30f, 0.17f, 1f);
        static readonly float4 Ground = new float4(0.42f, 0.38f, 0.28f, 1f);
        static readonly float4 Snow = new float4(0.85f, 0.85f, 0.82f, 1f);
        static readonly float4 Water = new float4(0.15f, 0.28f, 0.45f, 1f);
        static readonly float4 Sky = new float4(0.80f, 0.84f, 0.88f, 1f);
        static readonly float4 Enclosed = new float4(0.10f, 0.08f, 0.14f, 1f);

        /// <summary>Top-down: size x size pixels covering [-extent, extent]. Cross-section: width x height through the centre at angleDeg.</summary>
        public static Texture2D Render(AbyssSettings settings, AbyssMapMode mode, int width, int height, float extent,
                                       float angleDeg = 0f, float yMin = -360f, float yMax = 560f, AbyssExposure exposure = null)
        {
            var pixels = new NativeArray<float4>(width * height, Allocator.TempJob);
            var p = settings.BuildParams();
            var grid = exposure != null ? exposure.Grid : new ExposureGrid { data = new NativeArray<byte>(1, Allocator.TempJob) };
            if (mode == AbyssMapMode.TopDown)
                new TopJob { p = p, width = width, height = height, extent = extent, pixels = pixels }.Schedule(width * height, 64).Complete();
            else
            {
                float a = angleDeg * Mathf.Deg2Rad;
                new SectionJob
                {
                    p = p, width = width, height = height, extent = extent, dir = new float2(cos(a), sin(a)),
                    yMin = yMin, yMax = yMax, exposure = grid, pixels = pixels,
                }.Schedule(width * height, 64).Complete();
            }
            if (exposure == null) grid.data.Dispose();
            var tex = new Texture2D(width, height, TextureFormat.RGBAFloat, false, false) { filterMode = FilterMode.Point };
            tex.SetPixelData(pixels, 0);
            tex.Apply(false, false);
            pixels.Dispose();
            var rgba = new Texture2D(width, height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            rgba.SetPixels(tex.GetPixels());
            rgba.Apply();
            Object.DestroyImmediate(tex);
            return rgba;
        }

        static float TopY(in AbyssParams p, in AbyssColumn c, out bool inPit)
        {
            inPit = c.r < c.pitR0 - 2f;
            if (!inPit) return c.h;
            float y = c.floorY;
            if (c.pillarRadius > 0f && c.pillarDist < c.pillarRadius) y = max(y, c.pillarTop);
            return y;
        }

        [BurstCompile(CompileSynchronously = true)]
        struct TopJob : IJobParallelFor
        {
            [ReadOnly] public AbyssParams p;
            public int width, height;
            public float extent;
            [WriteOnly] public NativeArray<float4> pixels;

            public void Execute(int i)
            {
                int x = i % width, z = i / width;
                float mpp = extent * 2f / width;
                float2 xz = new float2(-extent, -extent) + (new float2(x, z) + 0.5f) * mpp;
                var c = AbyssField.Column(p, xz);
                float y = TopY(p, c, out bool inPit);
                var cx = AbyssField.Column(p, xz + new float2(mpp, 0f));
                var cz = AbyssField.Column(p, xz + new float2(0f, mpp));
                float yx = TopY(p, cx, out _), yz = TopY(p, cz, out _);
                float3 n = normalize(new float3(y - yx, mpp, y - yz));
                float shade = saturate(dot(n, normalize(new float3(-0.6f, 0.8f, -0.4f)))) * 0.8f + 0.2f;

                float4 col;
                float steep = 1f - n.y;
                if (y > p.rimY + 300f) col = Snow;
                else if (steep > 0.35f) col = Rock;
                else col = c.forest > 0.55f ? Forest : Ground;
                if (inPit) col *= lerp(0.25f, 0.6f, saturate((y - p.pitFloorY) / 250f));
                if (c.waterY > y + 0.1f) col = Water;
                col.xyz *= shade;

                // Spiral path: mark where the shelf meets the wall.
                if (!inPit && c.r < c.pitR0 + 3f || (inPit && c.r > c.pitR0 - p.spiralWidth - 6f))
                {
                    if (c.r < c.pitR0 + 2f && c.r > c.pitR0 - p.spiralWidth - 4f) col = lerp(col, new float4(0.9f, 0.6f, 0.2f, 1f), 0.5f);
                }
                col.w = 1f;
                pixels[i] = col;
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct SectionJob : IJobParallelFor
        {
            [ReadOnly] public AbyssParams p;
            public int width, height;
            public float extent, yMin, yMax;
            public float2 dir;
            public ExposureGrid exposure;
            [WriteOnly] public NativeArray<float4> pixels;

            public void Execute(int i)
            {
                int x = i % width, yi = i / width;
                float u = -extent + (x + 0.5f) / width * extent * 2f;
                float y = yMin + (yi + 0.5f) / height * (yMax - yMin);
                float2 xz = dir * u;
                var c = AbyssField.Column(p, xz);
                float d = AbyssField.Density(p, c, new float3(xz.x, y, xz.y));
                float4 col;
                if (d > 0f)
                {
                    col = Rock * lerp(0.6f, 1.1f, saturate((y - yMin) / (yMax - yMin)));
                    if (d < 1.5f) col = new float4(0.1f, 0.1f, 0.1f, 1f); // outline
                }
                else if (c.waterY > y && c.waterY < c.h + 0.5f) col = Water;
                else
                {
                    float e = exposure.valid != 0 ? exposure.Sample(new float3(xz.x, y, xz.y)) : 1f;
                    col = lerp(Enclosed, Sky, e);
                }
                if (abs(y - p.rimY) < 0.6f) col = lerp(col, new float4(0.9f, 0.3f, 0.2f, 1f), 0.4f);
                col.w = 1f;
                pixels[i] = col;
            }
        }
    }
}
