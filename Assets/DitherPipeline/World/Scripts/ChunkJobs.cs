using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

namespace DitherPipeline.World
{
    /// <summary>Samples every field on the chunk grid (plus a 1-sample border for normals).</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct ChunkFieldJob : IJobParallelFor
    {
        [ReadOnly] public WorldFieldParams p;
        [ReadOnly] public NativeArray<StructureSite> sites;
        public float2 chunkMin;
        public float step;
        public int gridSize; // quads + 3
        [WriteOnly] public NativeArray<FieldSample> samples;

        public void Execute(int i)
        {
            int x = i % gridSize - 1, z = i / gridSize - 1;
            samples[i] = WorldFields.Sample(p, chunkMin + new float2(x, z) * step, sites);
        }
    }

    public struct ChunkMeshSettings
    {
        public int quads;
        public float step;
        public float skirtDepth;
        public int paletteRows, groundRow, forestFloorRow, pathRow, rockRow, bankRow;
        public float rockNormalY; // cos(rockSlope)
        public int wantGrass;
    }

    /// <summary>
    /// Builds the terrain mesh (unshared triangles: smooth normals, one palette row per triangle so
    /// ground / path / rock / bank borders stay crisp), skirts, the water surface and the grass field.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct ChunkMeshJob : IJob
    {
        [ReadOnly] public NativeArray<FieldSample> samples;
        public ChunkMeshSettings s;

        public NativeList<float3> vertices;
        public NativeList<float3> normals;
        public NativeList<Color32> colors;
        public NativeList<int> indices;
        public NativeList<float3> waterVertices;
        public NativeList<int> waterIndices;
        public NativeArray<float4> grassField; // (quads+1)^2: height, density

        int G => s.quads + 3;
        FieldSample At(int x, int z) => samples[(z + 1) * G + (x + 1)];

        float3 Pos(int x, int z) => new float3(x * s.step, At(x, z).height, z * s.step);

        float3 Normal(int x, int z)
        {
            float hl = At(x - 1, z).height, hr = At(x + 1, z).height;
            float hd = At(x, z - 1).height, hu = At(x, z + 1).height;
            return normalize(new float3(hl - hr, 2f * s.step, hd - hu));
        }

        Color32 RowColor(int row)
        {
            byte r = (byte)clamp((int)round(row / (float)s.paletteRows * 255f), 0, 255);
            return new Color32(r, 255, 255, 255); // g = cavity (unused), b = wear
        }

        int TriangleRow(int2 a, int2 b, int2 c)
        {
            var sa = At(a.x, a.y); var sb = At(b.x, b.y); var sc = At(c.x, c.y);
            float ny = (Normal(a.x, a.y).y + Normal(b.x, b.y).y + Normal(c.x, c.y).y) / 3f;
            float water = max(sa.waterDepth, max(sb.waterDepth, sc.waterDepth));
            float path = (sa.pathDist + sb.pathDist + sc.pathDist) / 3f;
            float forest = (sa.forest + sb.forest + sc.forest) / 3f;
            if (water > -0.35f) return s.bankRow;
            if (ny < s.rockNormalY) return s.rockRow;
            if (path < 0f) return s.pathRow;
            if (forest > 0.55f) return s.forestFloorRow;
            return s.groundRow;
        }

        void AddTriangle(int2 a, int2 b, int2 c)
        {
            var col = RowColor(TriangleRow(a, b, c));
            int start = vertices.Length;
            vertices.Add(Pos(a.x, a.y)); normals.Add(Normal(a.x, a.y)); colors.Add(col);
            vertices.Add(Pos(b.x, b.y)); normals.Add(Normal(b.x, b.y)); colors.Add(col);
            vertices.Add(Pos(c.x, c.y)); normals.Add(Normal(c.x, c.y)); colors.Add(col);
            indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
        }

        void AddSkirt(int2 a, int2 b)
        {
            float3 pa = Pos(a.x, a.y), pb = Pos(b.x, b.y);
            float3 na = Normal(a.x, a.y), nb = Normal(b.x, b.y);
            float3 da = pa - new float3(0f, s.skirtDepth, 0f), db = pb - new float3(0f, s.skirtDepth, 0f);
            var col = RowColor(s.rockRow);
            int start = vertices.Length;
            vertices.Add(pa); vertices.Add(pb); vertices.Add(da); vertices.Add(db);
            normals.Add(na); normals.Add(nb); normals.Add(na); normals.Add(nb);
            colors.Add(col); colors.Add(col); colors.Add(col); colors.Add(col);
            indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
            indices.Add(start + 1); indices.Add(start + 3); indices.Add(start + 2);
        }

        public void Execute()
        {
            int n = s.quads;
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    int2 a = new int2(x, z), b = new int2(x, z + 1), c = new int2(x + 1, z), d = new int2(x + 1, z + 1);
                    if (((x + z) & 1) == 0)
                    {
                        AddTriangle(a, b, c);
                        AddTriangle(c, b, d);
                    }
                    else
                    {
                        AddTriangle(a, b, d);
                        AddTriangle(a, d, c);
                    }

                    // Water: a quad at the water surface wherever any corner is under water.
                    var sa = At(x, z); var sb = At(x, z + 1); var sc = At(x + 1, z); var sd = At(x + 1, z + 1);
                    if (max(max(sa.waterDepth, sb.waterDepth), max(sc.waterDepth, sd.waterDepth)) > 0f)
                    {
                        int w = waterVertices.Length;
                        waterVertices.Add(new float3(x * s.step, sa.waterSurface, z * s.step));
                        waterVertices.Add(new float3(x * s.step, sb.waterSurface, (z + 1) * s.step));
                        waterVertices.Add(new float3((x + 1) * s.step, sc.waterSurface, z * s.step));
                        waterVertices.Add(new float3((x + 1) * s.step, sd.waterSurface, (z + 1) * s.step));
                        waterIndices.Add(w); waterIndices.Add(w + 1); waterIndices.Add(w + 2);
                        waterIndices.Add(w + 2); waterIndices.Add(w + 1); waterIndices.Add(w + 3);
                    }
                }

            // Skirts hang down from the edges and hide cracks between chunks of different LOD.
            for (int i = 0; i < n; i++)
            {
                AddSkirt(new int2(i, 0), new int2(i + 1, 0));
                AddSkirt(new int2(i + 1, n), new int2(i, n));
                AddSkirt(new int2(0, i + 1), new int2(0, i));
                AddSkirt(new int2(n, i), new int2(n, i + 1));
            }

            if (s.wantGrass != 0)
            {
                for (int z = 0; z <= n; z++)
                    for (int x = 0; x <= n; x++)
                    {
                        var f = At(x, z);
                        float density = f.grass;
                        density *= 1f - 0.65f * f.forest;                  // forest floor: sparse
                        density *= saturate(-f.waterDepth - 0.2f);         // none in or right at water
                        density *= saturate(f.pathDist + 0.3f);            // none on paths
                        density *= 1f - 0.75f * f.structure;               // flagstones and ruins stay clear
                        density *= Normal(x, z).y > s.rockNormalY ? 1f : 0f;
                        grassField[z * (n + 1) + x] = new float4(f.height, density, 0f, 0f);
                    }
            }
        }
    }

    /// <summary>Rolls every scatter cell of one chunk for every layer.</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct ChunkScatterJob : IJob
    {
        [ReadOnly] public WorldFieldParams p;
        [ReadOnly] public NativeArray<StructureSite> sites;
        [ReadOnly] public NativeArray<ScatterLayerParams> layers;
        public int2 chunkCoord;
        public float chunkSize;
        public NativeList<ScatterInstance> output;

        public void Execute()
        {
            for (int l = 0; l < layers.Length; l++)
            {
                var L = layers[l];
                int perChunk = max(1, (int)round(chunkSize / L.cellSize));
                int2 origin = chunkCoord * perChunk;
                for (int z = 0; z < perChunk; z++)
                    for (int x = 0; x < perChunk; x++)
                        if (ScatterEval.TryCell(p, L, origin + new int2(x, z), sites, out var inst))
                            output.Add(inst);
            }
        }
    }

    /// <summary>Bakes the physics mesh off the main thread so MeshCollider assignment is cheap.</summary>
    public struct BakeColliderJob : IJob
    {
        public EntityId meshId;
        public void Execute() => Physics.BakeMesh(meshId, false);
    }
}
