using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;
using Quat = Unity.Mathematics.quaternion;

namespace DitherPipeline.World
{
    public enum AbyssRegion { Anywhere, OutsidePit, InsidePit }

    /// <summary>
    /// One scatter layer of the Abyss. Layers are placed biggest first: each rolls one candidate per 3D
    /// cell, snaps it onto the surface (any surface: ground, ledge, wall, overhang), checks the rules
    /// (surface angle, sky exposure, height, region, water, the spiral path) and keeps clear of the
    /// instances of earlier layers.
    /// </summary>
    [Serializable]
    public class AbyssLayer
    {
        public string name = "Layer";
        public bool enabled = true;

        [Header("Cells and density")]
        [Tooltip("3D cell edge (m). Use a power of two up to the chunk size (1, 2, 4, 8, 16, 32).")]
        public float cellSize = 4f;
        [Tooltip("Only chunks at this level of detail or finer carry this layer (0 = within ~50 m, 3 = within ~800 m).")]
        public int maxLevel = 1;
        [Range(0f, 1f)] public float maxDensity = 0.4f;
        public float densityFrequency = 0.01f;
        [Range(0f, 1f)] public float densityLow = 0.35f;
        [Range(0f, 1f)] public float densityHigh = 0.7f;
        [Tooltip("+1: only in forest patches. -1: only in the open.")]
        [Range(-1f, 1f)] public float forestWeight = 0f;

        [Header("Rules")]
        [Tooltip("Surface normal Y range: 1 = flat ground, 0 = vertical wall, -1 = ceiling.")]
        [Range(-1f, 1f)] public float minNormalY = 0.5f;
        [Range(-1f, 1f)] public float maxNormalY = 1f;
        [Tooltip("Sky exposure range (the baked occlusion map): 0 = enclosed, 1 = open sky.")]
        [Range(0f, 1f)] public float minExposure = 0f;
        [Range(0f, 1f)] public float maxExposure = 1f;
        public float minY = -10000f;
        public float maxY = 10000f;
        public AbyssRegion region = AbyssRegion.Anywhere;
        public bool avoidWater = true;
        public bool avoidPath = true;
        [Tooltip("Keep this far (m) from instances of earlier (bigger) layers, plus their own clearance.")]
        public float clearance = 1f;

        [Header("Instance")]
        public Vector2 scaleRange = new Vector2(0.8f, 1.25f);
        [Tooltip("0 = upright, 1 = follows the surface normal.")]
        [Range(0f, 1f)] public float alignToNormal = 0f;
        public float maxTilt = 5f;
        public float sink = 0.2f;
        [Tooltip("Hangs from the surface (roots, vines): upright, pushed slightly off the wall.")]
        public bool hang;
        [Tooltip("Lies on the ground (fallen logs): the mesh's up axis is laid along the surface.")]
        public bool lieDown;

        [Header("Look")]
        public ProceduralMeshKind meshKind = ProceduralMeshKind.Rock;
        [Range(1, 16)] public int variantCount = 6;
        public Mesh[] customMeshes;
        [Range(0f, 1f)] public float patchInfluence = 0.6f;
        public float patchFrequency = 0.01f;
        public Material[] materials;
        public bool castShadows = true;
        public float renderDistance = 200f;

        [Header("Level of detail")]
        [Tooltip("Camera distances (m) where the simplified (x) and the coarse (y) mesh take over. 0 = automatic: 20% and 45% of the render distance.")]
        public Vector2 lodDistances = Vector2.zero;
        [Tooltip("Dithered cross-fade band as a fraction of each switch distance (also used to fade out before the render distance). 0 = default 0.15.")]
        [Range(0f, 0.5f)] public float lodFade = 0.15f;
        [Tooltip("Vertex-cluster grid for the simplified (x) and coarse (y) meshes: cells along the mesh's longest side. 0 = default 7 / 3.")]
        public Vector2Int lodGrid = new Vector2Int(7, 3);

        [Header("Physics")]
        public ColliderShape collider = ColliderShape.None;
        public float colliderRadius = 0.3f;
        public float colliderHeight = 4f;
        public Vector3 colliderBox = new Vector3(0.6f, 1f, 0.2f);
        public float colliderDistance = 40f;

        /// <summary>LOD switch distances with the automatic defaults filled in: d1 &lt; d2 &lt; render distance, fade fraction.</summary>
        public void ResolveLod(out float d1, out float d2, out float render, out float fade)
        {
            render = Mathf.Max(renderDistance, 1f);
            fade = lodFade > 0f ? lodFade : 0.15f;
            d1 = lodDistances.x > 0f ? lodDistances.x : Mathf.Max(20f, render * 0.2f);
            d2 = lodDistances.y > 0f ? lodDistances.y : Mathf.Max(d1 * 1.8f, render * 0.45f);
            d1 = Mathf.Min(d1, render * 0.9f);
            d2 = Mathf.Clamp(d2, d1 * 1.2f, render * 0.95f);
        }

        /// <summary>The same layer in the shape the shared scatter renderer and collider pool expect.</summary>
        public ScatterLayer ToScatterLayer() => new ScatterLayer
        {
            name = name, enabled = enabled, meshKind = meshKind, variantCount = variantCount, customMeshes = customMeshes,
            materials = materials, castShadows = castShadows, renderDistance = renderDistance,
            collider = collider, colliderRadius = colliderRadius, colliderHeight = colliderHeight, colliderBox = colliderBox,
            colliderDistance = colliderDistance, patchInfluence = patchInfluence, patchFrequency = patchFrequency,
        };

        public AbyssLayerParams ToParams(int index, uint seed) => new AbyssLayerParams
        {
            layerIndex = index, salt = 0x3A11u + (uint)index * 977u, cellSize = cellSize, maxLevel = enabled ? maxLevel : -1,
            maxDensity = maxDensity, densityFrequency = densityFrequency, densityLow = densityLow, densityHigh = densityHigh,
            densityOffset = WorldHash.SeedOffset(seed, 900u + (uint)index), forestWeight = forestWeight,
            minNormalY = minNormalY, maxNormalY = maxNormalY, minExposure = minExposure, maxExposure = maxExposure,
            minY = minY, maxY = maxY, region = (int)region, avoidWater = avoidWater ? 1 : 0, avoidPath = avoidPath ? 1 : 0,
            clearance = clearance, scaleMin = scaleRange.x, scaleMax = scaleRange.y, alignToNormal = alignToNormal,
            maxTilt = maxTilt * Mathf.Deg2Rad, sink = sink, hang = hang ? 1 : 0, lieDown = lieDown ? 1 : 0, variantCount = Mathf.Max(1, variantCount),
            patchInfluence = patchInfluence, patchFrequency = patchFrequency, patchOffset = WorldHash.SeedOffset(seed, 950u + (uint)index),
        };
    }

    public struct AbyssLayerParams
    {
        public int layerIndex;
        public uint salt;
        public float cellSize;
        public int maxLevel;
        public float maxDensity, densityFrequency, densityLow, densityHigh;
        public float2 densityOffset;
        public float forestWeight;
        public float minNormalY, maxNormalY, minExposure, maxExposure, minY, maxY;
        public int region, avoidWater, avoidPath;
        public float clearance, scaleMin, scaleMax, alignToNormal, maxTilt, sink;
        public int hang, lieDown, variantCount;
        public float patchInfluence, patchFrequency;
        public float2 patchOffset;
    }

    /// <summary>Same layout as the grass shader's Blade (32 bytes).</summary>
    public struct AbyssBlade
    {
        public float3 position;
        public float yaw, height, width, lean, tint;
    }

    /// <summary>Density grid helpers shared by the chunk jobs (same layout as AbyssMeshJob).</summary>
    public struct DensityGrid
    {
        [ReadOnly] public NativeArray<float> density;
        public int n;
        public float voxel;
        public float3 min;
        int G => n + 5;

        public float D(int x, int y, int z) => density[((y + 2) * G + (z + 2)) * G + (x + 2)];

        /// <summary>Trilinear density at a world position (clamped to the grid).</summary>
        public float At(float3 world)
        {
            float3 g = clamp((world - min) / voxel, -2f, n + 2f - 0.001f);
            int3 i = (int3)floor(g);
            float3 f = g - i;
            float x00 = lerp(D(i.x, i.y, i.z), D(i.x + 1, i.y, i.z), f.x);
            float x10 = lerp(D(i.x, i.y + 1, i.z), D(i.x + 1, i.y + 1, i.z), f.x);
            float x01 = lerp(D(i.x, i.y, i.z + 1), D(i.x + 1, i.y, i.z + 1), f.x);
            float x11 = lerp(D(i.x, i.y + 1, i.z + 1), D(i.x + 1, i.y + 1, i.z + 1), f.x);
            return lerp(lerp(x00, x10, f.y), lerp(x01, x11, f.y), f.z);
        }

        /// <summary>Gradient (per metre) by central differences of the trilinear field.</summary>
        public float3 Gradient(float3 world)
        {
            float h = voxel * 0.5f;
            return new float3(
                At(world + new float3(h, 0, 0)) - At(world - new float3(h, 0, 0)),
                At(world + new float3(0, h, 0)) - At(world - new float3(0, h, 0)),
                At(world + new float3(0, 0, h)) - At(world - new float3(0, 0, h))) / (2f * h);
        }
    }

    /// <summary>
    /// Rolls every scatter cell of one chunk, layer by layer, biggest first. Uses the chunk's own density
    /// grid, so instances sit on exactly the surface this chunk draws.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct AbyssScatterJob : IJob
    {
        [ReadOnly] public AbyssParams p;
        [ReadOnly] public NativeArray<AbyssLayerParams> layers;
        [ReadOnly] public NativeArray<int> occupied;
        public DensityGrid grid;
        public ExposureGrid exposure;
        public int level;
        /// <summary>Spawn point kept clear (xyz) and the clear radius (w) for layers that avoid the path.</summary>
        public float4 spawnClear;
        public NativeList<ScatterInstance> output;

        public void Execute()
        {
            if (occupied[0] == 0) return;
            float chunkSize = grid.n * grid.voxel;
            var radii = new NativeList<float>(256, Allocator.Temp);
            for (int l = 0; l < layers.Length; l++)
            {
                var L = layers[l];
                if (level > L.maxLevel || L.maxDensity <= 0f) continue;
                float cs = L.cellSize;
                int per = max(1, (int)round(chunkSize / cs));
                cs = chunkSize / per;
                int3 baseCell = (int3)round(grid.min / cs);
                int layerStart = output.Length;
                for (int cy = 0; cy < per; cy++)
                    for (int cz = 0; cz < per; cz++)
                        for (int cx = 0; cx < per; cx++)
                        {
                            int3 cell = baseCell + new int3(cx, cy, cz);
                            float3 cellMin = (float3)cell * cs;
                            // Cheap reject: the surface cannot pass through this cell.
                            float dc = grid.At(cellMin + cs * 0.5f);
                            if (abs(dc) > cs * 1.2f + grid.voxel) continue;
                            if (TryCell(L, cell, cellMin, cs, layerStart, radii, out var inst))
                            {
                                output.Add(inst);
                                radii.Add(L.clearance * inst.scale * 0.5f + L.clearance * 0.5f);
                            }
                        }
            }
            radii.Dispose();
        }

        bool TryCell(in AbyssLayerParams L, int3 cell, float3 cellMin, float cs, int layerStart, NativeList<float> radii, out ScatterInstance inst)
        {
            inst = default;
            uint h = WorldHash.Mix(WorldHash.Hash(cell.x, cell.z, p.seed, L.salt) ^ ((uint)cell.y * 0x9E3779B1u));
            uint st = h;
            float roll = WorldHash.NextFloat(ref st);
            if (roll >= L.maxDensity) return false;

            // Snap a random point of the cell onto the surface (Newton steps along the gradient).
            float3 q = cellMin + new float3(WorldHash.NextFloat(ref st), WorldHash.NextFloat(ref st), WorldHash.NextFloat(ref st)) * cs;
            float3 g = 0f;
            for (int i = 0; i < 5; i++)
            {
                float d = grid.At(q);
                g = grid.Gradient(q);
                float gg = dot(g, g);
                if (gg < 1e-6f) return false;
                q -= g * (d / gg);
            }
            if (abs(grid.At(q)) > 0.25f * grid.voxel + 0.15f) return false;
            // Each surface point belongs to exactly one cell: no duplicates between neighbouring cells.
            if (any(q < cellMin) || any(q >= cellMin + cs)) return false;

            float3 n = -normalize(g);
            if (n.y < L.minNormalY || n.y > L.maxNormalY) return false;
            if (q.y < L.minY || q.y > L.maxY) return false;

            var col = AbyssField.Column(p, q.xz, true, q.y - 10f, q.y + 10f);
            if (L.region == (int)AbyssRegion.OutsidePit && (col.r < col.pitR0 || q.y < p.rimY - 20f)) return false;
            if (L.region == (int)AbyssRegion.InsidePit && col.r > col.pitR0 + 5f && q.y > p.rimY - 20f) return false;
            if (L.avoidWater != 0 && q.y < col.waterY + 0.6f && q.y > col.waterY - 25f) return false; // rivers over the bell are not water far below them
            if (L.avoidWater != 0 && q.y < col.waterY2 + 0.6f && q.y > col.waterY2 - 8f) return false;

            float sky = exposure.Sample(q + n * (exposure.cell * 0.6f));
            if (sky < L.minExposure || sky > L.maxExposure) return false;

            // Density noise (patches) and forest preference.
            float dn = WorldNoise.Noise01(q.xz * L.densityFrequency + L.densityOffset + q.y * 0.002f);
            float density = smoothstep(L.densityLow, L.densityHigh, dn);
            // Down in the pit forests follow the light: pools under the openings grow thick, with clearings from the forest noise.
            float forest = col.forest;
            if (q.y < p.rimY - 60f) forest = smoothstep(0.3f, 0.6f, sky) * (0.35f + 0.75f * smoothstep(0.25f, 0.5f, col.forest));
            if (L.forestWeight > 0f) density *= lerp(1f, smoothstep(0.4f, 0.65f, forest), L.forestWeight);
            else if (L.forestWeight < 0f) density *= lerp(1f, 1f - smoothstep(0.4f, 0.65f, forest), -L.forestWeight);
            if (roll >= L.maxDensity * density) return false;

            if (L.avoidPath != 0 && spawnClear.w > 0f && distancesq(q.xz, spawnClear.xz) < spawnClear.w * spawnClear.w) return false;
            if (L.avoidPath != 0 && col.r < col.pitR0 + 12f)
            {
                float pitR = AbyssField.PitRadius(p, col, q.y);
                if (AbyssField.SpiralShelf(p, col, q.y - 0.5f, pitR, out _) > -2.5f) return false;
            }

            float scale = lerp(L.scaleMin, L.scaleMax, WorldHash.NextFloat(ref st));
            float myR = L.clearance * scale * 0.5f + L.clearance * 0.5f;
            // Keep clear of everything placed before (bigger layers first, then this layer's own).
            for (int i = 0; i < output.Length; i++)
            {
                if (i >= layerStart) break;
                float r = radii[i] + myR;
                if (distancesq(output[i].position, q) < r * r) return false;
            }

            float yaw = WorldHash.NextFloat(ref st) * 6.2831853f;
            float3 up;
            float3 pos;
            if (L.hang != 0)
            {
                up = new float3(0f, 1f, 0f);
                pos = q + n * 0.25f;
                // Face away from the wall.
                yaw = atan2(n.x, n.z);
            }
            else if (L.lieDown != 0)
            {
                // Along the ground in a random heading, following the slope.
                float3 along = new float3(cos(yaw), 0f, sin(yaw));
                up = normalize(along - n * dot(along, n));
                pos = q + n * (0.35f * scale - L.sink * scale);
                yaw = WorldHash.NextFloat(ref st) * 6.2831853f;   // roll about the trunk
            }
            else
            {
                up = normalize(lerp(new float3(0f, 1f, 0f), n, L.alignToNormal));
                float tilt = WorldHash.NextFloat(ref st) * L.maxTilt;
                float tiltDir = WorldHash.NextFloat(ref st) * 6.2831853f;
                up = normalize(up + new float3(cos(tiltDir), 0f, sin(tiltDir)) * tan(tilt));
                pos = q - up * (L.sink * scale);
            }
            Quat rot = mul(FromTo(new float3(0f, 1f, 0f), up), Quat.RotateY(yaw));

            // Variant from a patch noise, so species form groups.
            float patch = WorldNoise.Noise01(q.xz * L.patchFrequency + L.patchOffset);
            float rnd = WorldHash.NextFloat(ref st);
            int variant = clamp((int)(lerp(rnd, patch, L.patchInfluence) * L.variantCount), 0, L.variantCount - 1);

            inst = new ScatterInstance
            {
                position = pos, rotation = rot, scale = scale, layer = L.layerIndex, variant = variant,
                id = ((ulong)(uint)L.layerIndex << 56) ^ ((ulong)h << 20) ^ (ulong)(uint)(cell.x * 73856093 ^ cell.y * 19349663 ^ cell.z * 83492791),
            };
            return true;
        }

        static Quat FromTo(float3 a, float3 b)
        {
            float3 axis = cross(a, b);
            float d = dot(a, b);
            if (d > 0.9999f) return Quat.identity;
            if (d < -0.9999f) return Quat.AxisAngle(new float3(1f, 0f, 0f), PI);
            return Quat.AxisAngle(normalize(axis), acos(clamp(d, -1f, 1f)));
        }
    }

    /// <summary>
    /// Grass on the finest chunks: blades scattered over up-facing ground triangles of the chunk mesh,
    /// thinned where the cavity / sky exposure is low. Deterministic per triangle; drawn by the grass shader.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct AbyssGrassJob : IJob
    {
        [ReadOnly] public NativeList<float3> vertices;
        [ReadOnly] public NativeList<float3> normals;
        [ReadOnly] public NativeList<Color32> colors;
        public float3 chunkMin;
        public uint seed;
        public int paletteRows, groundRow, forestFloorRow, maxBlades;
        public float perSquareMetre, minExposure;
        public float2 heightRange, widthRange;
        public float2 noiseOffset;
        public NativeList<AbyssBlade> blades;

        public void Execute()
        {
            for (int t = 0; t + 2 < vertices.Length; t += 3)
            {
                if (blades.Length >= maxBlades) return;
                var c = colors[t];
                int row = (int)round(c.r / 255f * paletteRows);
                if (row != groundRow && row != forestFloorRow) continue;
                float3 a = vertices[t], b = vertices[t + 1], cc = vertices[t + 2];
                float3 nrm = normals[t] + normals[t + 1] + normals[t + 2];
                if (normalize(nrm).y < 0.78f) continue;
                float cavity = (colors[t].g + colors[t + 1].g + colors[t + 2].g) / (3f * 255f);
                float area = length(cross(b - a, cc - a)) * 0.5f;
                float3 centre = chunkMin + (a + b + cc) / 3f;
                float patch = WorldNoise.Noise01(centre.xz * 0.05f + noiseOffset);
                float density = perSquareMetre * smoothstep(minExposure, minExposure + 0.3f, cavity) * smoothstep(0.15f, 0.55f, patch);
                if (row == forestFloorRow) density *= 0.45f;
                float expected = area * density;
                if (expected <= 0f) continue;
                uint st = WorldHash.Hash((int)floor(centre.x * 4f), (int)floor(centre.z * 4f), seed, 0x6A55u ^ (uint)(int)floor(centre.y * 4f));
                int count = (int)expected + (WorldHash.NextFloat(ref st) < frac(expected) ? 1 : 0);
                for (int i = 0; i < count && blades.Length < maxBlades; i++)
                {
                    float u = WorldHash.NextFloat(ref st), v = WorldHash.NextFloat(ref st);
                    if (u + v > 1f) { u = 1f - u; v = 1f - v; }
                    float3 pos = chunkMin + a + (b - a) * u + (cc - a) * v;
                    blades.Add(new AbyssBlade
                    {
                        position = pos - new float3(0f, 0.04f, 0f),
                        yaw = WorldHash.NextFloat(ref st) * 6.2831853f,
                        height = lerp(heightRange.x, heightRange.y, WorldHash.NextFloat(ref st)) * lerp(0.6f, 1f, patch),
                        width = lerp(widthRange.x, widthRange.y, WorldHash.NextFloat(ref st)),
                        lean = (WorldHash.NextFloat(ref st) - 0.3f) * 0.6f,
                        tint = WorldHash.NextFloat(ref st),
                    });
                }
            }
        }
    }
}
