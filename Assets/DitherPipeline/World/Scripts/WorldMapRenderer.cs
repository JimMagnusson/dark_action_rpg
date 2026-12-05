using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

namespace DitherPipeline.World
{
    public enum WorldMapMode { Composite = 0, Height = 1, Forest = 2, WaterAndPaths = 3, LayerDensity = 4 }

    /// <summary>
    /// Renders a top-down map straight from the field functions (Burst). Used by the editor's
    /// World Map window and the batch checks; could also back an in-game map.
    /// </summary>
    public static class WorldMapRenderer
    {
        [BurstCompile(CompileSynchronously = true)]
        struct MapJob : IJobParallelFor
        {
            [ReadOnly] public WorldFieldParams p;
            [ReadOnly] public NativeArray<StructureSite> sites;
            [ReadOnly] public NativeArray<ScatterLayerParams> layers;
            public float2 min;
            public float mpp;
            public int size;
            public int mode;
            public int densityLayer;
            public float heightMin, heightMax;
            [WriteOnly] public NativeArray<Color32> pixels;

            public void Execute(int i)
            {
                int px = i % size, pz = i / size;
                float2 pos = min + (new float2(px, pz) + 0.5f) * mpp;
                var s = WorldFields.Sample(p, pos, sites);
                float e = max(mpp, 1f);
                float hx = WorldFields.Height(p, pos + new float2(e, 0f), sites);
                float hz = WorldFields.Height(p, pos + new float2(0f, e), sites);
                float3 n = normalize(new float3(s.height - hx, e, s.height - hz));
                float shade = saturate(dot(n, normalize(new float3(-0.6f, 0.7f, 0.4f))));
                float hn = saturate((s.height - heightMin) / max(heightMax - heightMin, 0.01f));
                float3 c;

                if (mode == 1)
                {
                    c = float3(hn) * (0.55f + 0.45f * shade);
                }
                else if (mode == 2)
                {
                    c = lerp(float3(0.85f, 0.82f, 0.7f), float3(0.1f, 0.3f, 0.12f), s.forest * (1f - s.clearing));
                    if (s.clearing > 0.5f && s.forest > 0.3f) c = float3(0.75f, 0.85f, 0.4f);
                }
                else if (mode == 3)
                {
                    c = float3(0.9f);
                    if (s.pathDist < mpp * 0.5f) c = float3(0.55f, 0.35f, 0.2f);
                    if (s.waterDepth > 0f || s.riverDist < mpp * 0.5f) c = float3(0.15f, 0.35f, 0.75f);
                }
                else if (mode == 4 && layers.Length > 0)
                {
                    var L = layers[clamp(densityLayer, 0, layers.Length - 1)];
                    float d = ScatterEval.Density(p, L, pos) / max(L.maxDensity, 1e-4f);
                    c = lerp(float3(0.1f), float3(1f, 0.85f, 0.3f), d);
                }
                else
                {
                    // Composite: hillshaded terrain, forest, paths, water, structures, scatter dots when zoomed in.
                    float3 low = float3(0.33f, 0.36f, 0.27f), high = float3(0.66f, 0.64f, 0.55f);
                    c = lerp(low, high, hn);
                    c = lerp(c, float3(0.14f, 0.24f, 0.15f), s.forest * (1f - s.clearing) * 0.8f);
                    c *= 0.45f + 0.75f * shade;
                    if (s.pathDist < mpp * 0.5f) c = float3(0.5f, 0.38f, 0.25f) * (0.7f + 0.3f * shade);
                    if (s.structure > 0.5f) c = lerp(c, float3(0.6f, 0.55f, 0.5f), 0.6f);
                    if (s.waterDepth > 0f || (mpp > 2f && s.riverDist < mpp * 0.5f))
                        c = lerp(float3(0.2f, 0.32f, 0.45f), float3(0.08f, 0.14f, 0.25f), saturate(s.waterDepth / 2f));
                    for (int k = 0; k < sites.Length; k++)
                    {
                        float d = distance(pos, sites[k].center);
                        if (abs(d - sites[k].flatRadius) < max(mpp, 0.5f)) c = float3(0.8f, 0.15f, 0.1f);
                    }
                    if (mpp <= 1.5f)
                    {
                        for (int l = 0; l < layers.Length; l++)
                        {
                            var L = layers[l];
                            int2 cell = (int2)floor(pos / L.cellSize);
                            if (!ScatterEval.TryCell(p, L, cell, sites, out var inst)) continue;
                            float r = max(mpp * 0.8f, inst.scale * min(L.cellSize * 0.3f, 1.6f));
                            if (distance(pos, inst.position.xz) < r)
                                c = LayerColor(l) * (0.6f + 0.4f * shade);
                        }
                    }
                }
                c = saturate(c);
                pixels[i] = new Color32((byte)(c.x * 255f), (byte)(c.y * 255f), (byte)(c.z * 255f), 255);
            }

            static float3 LayerColor(int l)
            {
                switch (l % 7)
                {
                    case 0: return float3(0.05f, 0.2f, 0.08f);
                    case 1: return float3(0.35f, 0.25f, 0.15f);
                    case 2: return float3(0.55f, 0.55f, 0.55f);
                    case 3: return float3(0.4f, 0.4f, 0.45f);
                    case 4: return float3(0.45f, 0.3f, 0.15f);
                    case 5: return float3(0.5f, 0.45f, 0.2f);
                    default: return float3(0.9f, 0.9f, 0.85f);
                }
            }
        }

        public static Texture2D Render(WorldGenSettings settings, Vector2 centerWorld, float metresPerPixel, int size,
                                       WorldMapMode mode, int densityLayer = 0, Texture2D reuse = null)
        {
            var p = settings.BuildParams();
            var sitesProvider = new WorldSites(settings);
            float2 min = new float2(centerWorld.x, centerWorld.y) - size * metresPerPixel * 0.5f;
            float2 max = min + size * metresPerPixel;
            var sites = sitesProvider.GetSitesNear(min, max, Allocator.TempJob);
            var layers = new NativeArray<ScatterLayerParams>(settings.layers.Count, Allocator.TempJob);
            for (int i = 0; i < layers.Length; i++)
            {
                var lp = settings.BuildLayerParams(i);
                if (!settings.layers[i].enabled) lp.maxDensity = 0f;
                layers[i] = lp;
            }
            var pixels = new NativeArray<Color32>(size * size, Allocator.TempJob);
            float hMin = settings.baseHeight - settings.continentAmplitude - settings.riverDepth;
            float hMax = settings.baseHeight + settings.continentAmplitude + settings.hillAmplitude + settings.mountainAmplitude * 0.6f;
            new MapJob
            {
                p = p, sites = sites, layers = layers, min = min, mpp = metresPerPixel, size = size,
                mode = (int)mode, densityLayer = densityLayer, heightMin = hMin, heightMax = hMax, pixels = pixels,
            }.Schedule(size * size, 64).Complete();

            var tex = reuse != null && reuse.width == size ? reuse : new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Point;
            tex.SetPixelData(pixels, 0);
            tex.Apply(false);
            pixels.Dispose();
            layers.Dispose();
            sites.Dispose();
            return tex;
        }
    }
}
