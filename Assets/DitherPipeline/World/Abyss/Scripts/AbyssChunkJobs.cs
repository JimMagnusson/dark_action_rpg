using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

namespace DitherPipeline.World
{
    // Sample grid of a chunk with N cells per edge: sample coordinates -2 .. N+2 (G = N + 5 per axis),
    // stored at index (s + 2). Cells -1 .. N are meshed (one cell of overlap with each neighbour hides
    // seams between levels of detail); the outer ring is only for gradients.

    /// <summary>Per-column data for one chunk (everything that does not depend on height).</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct AbyssColumnJob : IJobParallelFor
    {
        [ReadOnly] public AbyssParams p;
        public float2 min;
        public float voxel;
        public int g;
        public float yLo, yHi;   // the chunk's height range (tiers that cannot reach it are skipped)
        [WriteOnly] public NativeArray<AbyssColumn> columns;

        public void Execute(int i)
        {
            int x = i % g - 2, z = i / g - 2;
            columns[i] = AbyssField.Column(p, min + new float2(x, z) * voxel, true, yLo, yHi);
        }
    }

    /// <summary>Cheap conservative test: can the surface (or water) pass through this chunk at all?</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct AbyssRangeJob : IJob
    {
        [ReadOnly] public AbyssParams p;
        [ReadOnly] public NativeArray<AbyssColumn> columns;
        public float minY, maxY;
        public NativeArray<int> occupied;

        public void Execute()
        {
            float margin = p.wallNoiseAmp + p.undercut + 12f;
            int hit = 0;
            for (int i = 0; i < columns.Length && hit == 0; i++)
            {
                var c = columns[i];
                float lo = c.h, hi = c.h;
                if (c.r < max(c.pitR0, c.bellR0) + 45f) { lo = min(lo, c.floorY); hi = max(hi, p.rimY + 6f); }
                if (c.waterY > AbyssField.NoWater + 1f) { lo = min(lo, c.waterY); hi = max(hi, c.waterY); }
                if (c.waterY2 > AbyssField.NoWater + 1f) { lo = min(lo, c.waterY2); hi = max(hi, c.waterY2); }
                if (hi + margin >= minY && lo - margin <= maxY) hit = 1;
            }
            occupied[0] = hit;
        }
    }

    [BurstCompile(CompileSynchronously = true)]
    public struct AbyssDensityJob : IJobParallelFor
    {
        [ReadOnly] public AbyssParams p;
        [ReadOnly] public NativeArray<AbyssColumn> columns;
        [ReadOnly] public NativeArray<int> occupied;
        public float3 min;
        public float voxel;
        public int g;
        [WriteOnly] public NativeArray<float> density;

        public void Execute(int i)
        {
            if (occupied[0] == 0) return;
            int x = i % g, z = (i / g) % g, y = i / (g * g);
            var c = columns[z * g + x];
            float3 pos = min + new float3(x - 2, y - 2, z - 2) * voxel;
            density[i] = AbyssField.Density(p, c, pos);
        }
    }

    public struct AbyssMeshSettings
    {
        public int n;
        public float voxel;
        public float3 min;
        public int paletteRows, groundRow, forestFloorRow, stoneRow, greyRow, rustRow, snowRow;
        public float exposureMin;
    }

    /// <summary>
    /// Surface Nets: one vertex per cell the surface crosses (the average of its edge crossings), one quad
    /// per crossed grid edge. Smooth, not blocky. Triangles are unshared so each keeps its own palette row;
    /// normals come from the density gradient. Vertex colour: R = palette row, G = cavity (local occlusion
    /// times sky exposure), B = wear. Also emits flat water quads.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct AbyssMeshJob : IJob
    {
        [ReadOnly] public AbyssParams p;
        [ReadOnly] public NativeArray<float> density;
        [ReadOnly] public NativeArray<AbyssColumn> columns;
        [ReadOnly] public NativeArray<int> occupied;
        public ExposureGrid exposure;
        public AbyssMeshSettings s;

        public NativeList<float3> vertices;
        public NativeList<float3> normals;
        public NativeList<Color32> colors;
        public NativeList<int> indices;
        public NativeList<float3> waterVertices;
        public NativeList<int> waterIndices;

        int G => s.n + 5;
        int C => s.n + 2;

        float D(int x, int y, int z) => density[((y + 2) * G + (z + 2)) * G + (x + 2)];

        float3 Grad(int x, int y, int z) => new float3(
            D(x + 1, y, z) - D(x - 1, y, z),
            D(x, y + 1, z) - D(x, y - 1, z),
            D(x, y, z + 1) - D(x, y, z - 1));

        /// <summary>Trilinear density at a grid-space position (clamped to the sample grid).</summary>
        float DAt(float3 g)
        {
            g = clamp(g, -2f, s.n + 2f - 0.001f);
            int3 i = (int3)floor(g);
            float3 f = g - i;
            float x00 = lerp(D(i.x, i.y, i.z), D(i.x + 1, i.y, i.z), f.x);
            float x10 = lerp(D(i.x, i.y + 1, i.z), D(i.x + 1, i.y + 1, i.z), f.x);
            float x01 = lerp(D(i.x, i.y, i.z + 1), D(i.x + 1, i.y, i.z + 1), f.x);
            float x11 = lerp(D(i.x, i.y + 1, i.z + 1), D(i.x + 1, i.y + 1, i.z + 1), f.x);
            return lerp(lerp(x00, x10, f.y), lerp(x01, x11, f.y), f.z);
        }

        int CellIndex(int x, int y, int z) => ((y + 1) * C + (z + 1)) * C + (x + 1);

        AbyssColumn ColumnAt(float3 local)
        {
            int2 i = clamp((int2)round(local.xz / s.voxel) + 2, 0, G - 1);
            return columns[i.y * G + i.x];
        }

        public void Execute()
        {
            if (occupied[0] == 0) return;
            int n = s.n;
            int cells = C * C * C;
            var cellVertex = new NativeArray<int>(cells, Allocator.Temp);
            var cellPos = new NativeList<float3>(4096, Allocator.Temp);
            var cellNormal = new NativeList<float3>(4096, Allocator.Temp);
            var cellCavity = new NativeList<float>(4096, Allocator.Temp);

            // ---- 1. One vertex per surface cell.
            for (int cy = -1; cy <= n; cy++)
                for (int cz = -1; cz <= n; cz++)
                    for (int cx = -1; cx <= n; cx++)
                    {
                        int ci = CellIndex(cx, cy, cz);
                        cellVertex[ci] = -1;
                        int mask = 0;
                        for (int k = 0; k < 8; k++)
                            if (D(cx + (k & 1), cy + ((k >> 1) & 1), cz + ((k >> 2) & 1)) > 0f) mask |= 1 << k;
                        if (mask == 0 || mask == 255) continue;

                        float3 sum = 0f;
                        int count = 0;
                        // 12 cube edges: pairs of corners differing in one bit.
                        for (int a = 0; a < 8; a++)
                            for (int bit = 1; bit < 8; bit <<= 1)
                            {
                                if ((a & bit) != 0) continue;
                                int b = a | bit;
                                bool sa = (mask & (1 << a)) != 0, sb = (mask & (1 << b)) != 0;
                                if (sa == sb) continue;
                                float3 pa = new float3(a & 1, (a >> 1) & 1, (a >> 2) & 1);
                                float3 pb = new float3(b & 1, (b >> 1) & 1, (b >> 2) & 1);
                                float da = D(cx + (int)pa.x, cy + (int)pa.y, cz + (int)pa.z);
                                float db = D(cx + (int)pb.x, cy + (int)pb.y, cz + (int)pb.z);
                                float t = saturate(da / (da - db));
                                sum += lerp(pa, pb, t);
                                count++;
                            }
                        float3 f = sum / max(count, 1);

                        // Normal: trilinear blend of corner gradients (density rises into rock, so negate).
                        float3 g000 = Grad(cx, cy, cz), g100 = Grad(cx + 1, cy, cz), g010 = Grad(cx, cy + 1, cz), g110 = Grad(cx + 1, cy + 1, cz);
                        float3 g001 = Grad(cx, cy, cz + 1), g101 = Grad(cx + 1, cy, cz + 1), g011 = Grad(cx, cy + 1, cz + 1), g111 = Grad(cx + 1, cy + 1, cz + 1);
                        float3 gx00 = lerp(g000, g100, f.x), gx10 = lerp(g010, g110, f.x), gx01 = lerp(g001, g101, f.x), gx11 = lerp(g011, g111, f.x);
                        float3 grad = lerp(lerp(gx00, gx10, f.y), lerp(gx01, gx11, f.y), f.z);
                        float3 nrm = -normalizesafe(grad, new float3(0f, 1f, 0f));

                        float3 gp = new float3(cx, cy, cz) + f;
                        float3 local = gp * s.voxel;

                        // Local occlusion: how much rock is just in front of the surface.
                        float occ = 0f;
                        for (int k = 1; k <= 3; k++)
                        {
                            float dist = k * 1.5f;               // in voxels
                            float dd = DAt(gp + nrm * dist);     // ~ -dist*voxel if open
                            occ += saturate((dd / s.voxel + dist) / dist) / k;
                        }
                        float ao = 1f - saturate(occ * 0.55f);
                        float sky = exposure.Sample(s.min + local + nrm * (exposure.cell * 0.6f));
                        float cavity = ao * lerp(s.exposureMin, 1f, sky);

                        cellVertex[ci] = cellPos.Length;
                        cellPos.Add(local);
                        cellNormal.Add(nrm);
                        cellCavity.Add(cavity);
                    }

            // ---- 2. One quad per sign-changing edge whose four surrounding cells are all in range.
            for (int axis = 0; axis < 3; axis++)
            {
                int3 e = axis == 0 ? new int3(1, 0, 0) : axis == 1 ? new int3(0, 1, 0) : new int3(0, 0, 1);
                int3 u = axis == 0 ? new int3(0, 1, 0) : axis == 1 ? new int3(0, 0, 1) : new int3(1, 0, 0);
                int3 v = axis == 0 ? new int3(0, 0, 1) : axis == 1 ? new int3(1, 0, 0) : new int3(0, 1, 0);
                for (int y = -1; y <= n + 1; y++)
                    for (int z = -1; z <= n + 1; z++)
                        for (int x = -1; x <= n + 1; x++)
                        {
                            int3 q = new int3(x, y, z);
                            // Along the edge axis the edge must start inside the cell range; across it, q-u-v and q must be cells.
                            int along = dot(q, e);
                            if (along > n) continue;
                            int cu = dot(q, u), cv = dot(q, v);
                            if (cu < 0 || cv < 0 || cu > n || cv > n) continue;
                            float d0 = D(x, y, z);
                            int3 q1 = q + e;
                            float d1 = D(q1.x, q1.y, q1.z);
                            bool s0 = d0 > 0f, s1 = d1 > 0f;
                            if (s0 == s1) continue;
                            int3 c0 = q - u - v, c1 = q - v, c2 = q, c3 = q - u;
                            int i0 = cellVertex[CellIndex(c0.x, c0.y, c0.z)];
                            int i1 = cellVertex[CellIndex(c1.x, c1.y, c1.z)];
                            int i2 = cellVertex[CellIndex(c2.x, c2.y, c2.z)];
                            int i3 = cellVertex[CellIndex(c3.x, c3.y, c3.z)];
                            if (i0 < 0 || i1 < 0 || i2 < 0 || i3 < 0) continue;
                            // Air side is where the face should look: towards the negative-density end.
                            float3 outward = s0 ? (float3)e : -(float3)e;
                            AddQuad(i0, i1, i2, i3, outward, cellPos, cellNormal, cellCavity);
                        }
            }

            // ---- 3. Water: flat quads at each column's water level where there is air above the water.
            float chunkTop = s.min.y + n * s.voxel;
            // Two water levels per column: rivers on the surface / the floor lake, and tier rivers / ponds.
            for (int slot = 0; slot < 2; slot++)
                for (int z = -1; z <= n; z++)
                    for (int x = -1; x <= n; x++)
                    {
                        var ca = columns[(z + 2) * G + (x + 2)];
                        var cb = columns[(z + 3) * G + (x + 2)];
                        var cc = columns[(z + 2) * G + (x + 3)];
                        var cd = columns[(z + 3) * G + (x + 3)];
                        float a = slot == 0 ? ca.waterY : ca.waterY2, b = slot == 0 ? cb.waterY : cb.waterY2;
                        float c = slot == 0 ? cc.waterY : cc.waterY2, d = slot == 0 ? cd.waterY : cd.waterY2;
                        float lo = min(min(a, b), min(c, d));
                        if (lo < AbyssField.NoWater + 1f) continue;
                        float wy = (a + b + c + d) * 0.25f;
                        if (wy < s.min.y || wy >= chunkTop) continue;
                        float gy = (wy - s.min.y) / s.voxel;
                        bool air = DAt(new float3(x, gy, z)) < 0f || DAt(new float3(x + 1, gy, z)) < 0f ||
                                   DAt(new float3(x, gy, z + 1)) < 0f || DAt(new float3(x + 1, gy, z + 1)) < 0f;
                        if (!air) continue;
                        int w = waterVertices.Length;
                        waterVertices.Add(new float3(x * s.voxel, a - s.min.y, z * s.voxel));
                        waterVertices.Add(new float3(x * s.voxel, b - s.min.y, (z + 1) * s.voxel));
                        waterVertices.Add(new float3((x + 1) * s.voxel, c - s.min.y, z * s.voxel));
                        waterVertices.Add(new float3((x + 1) * s.voxel, d - s.min.y, (z + 1) * s.voxel));
                        waterIndices.Add(w); waterIndices.Add(w + 1); waterIndices.Add(w + 2);
                        waterIndices.Add(w + 2); waterIndices.Add(w + 1); waterIndices.Add(w + 3);
                    }

            cellVertex.Dispose();
            cellPos.Dispose();
            cellNormal.Dispose();
            cellCavity.Dispose();
        }

        void AddQuad(int i0, int i1, int i2, int i3, float3 outward,
                     NativeList<float3> pos, NativeList<float3> nrm, NativeList<float> cav)
        {
            // Split along the shorter diagonal.
            float d02 = lengthsq(pos[i0] - pos[i2]), d13 = lengthsq(pos[i1] - pos[i3]);
            if (d02 <= d13)
            {
                AddTriangle(i0, i1, i2, outward, pos, nrm, cav);
                AddTriangle(i0, i2, i3, outward, pos, nrm, cav);
            }
            else
            {
                AddTriangle(i0, i1, i3, outward, pos, nrm, cav);
                AddTriangle(i1, i2, i3, outward, pos, nrm, cav);
            }
        }

        void AddTriangle(int a, int b, int c, float3 outward,
                         NativeList<float3> pos, NativeList<float3> nrm, NativeList<float> cav)
        {
            float3 pa = pos[a], pb = pos[b], pc = pos[c];
            float3 fn = cross(pb - pa, pc - pa);
            if (lengthsq(fn) < 1e-10f) return;
            // Unity: clockwise = front, and cross(b-a, c-a) is the front-face normal. Make it face the air.
            if (dot(fn, outward) < 0f) { int t = b; b = c; c = t; float3 tp = pb; pb = pc; pc = tp; }

            float3 na = nrm[a], nb = nrm[b], nc = nrm[c];
            float3 centre = (pa + pb + pc) / 3f;
            int row = TriangleRow(centre, normalizesafe(na + nb + nc));

            int start = vertices.Length;
            vertices.Add(pa); vertices.Add(pb); vertices.Add(pc);
            normals.Add(na); normals.Add(nb); normals.Add(nc);
            colors.Add(Col(row, cav[a])); colors.Add(Col(row, cav[b])); colors.Add(Col(row, cav[c]));
            indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
        }

        Color32 Col(int row, float cavity)
        {
            byte r = (byte)clamp((int)round(row / (float)s.paletteRows * 255f), 0, 255);
            return new Color32(r, (byte)clamp((int)round(cavity * 255f), 0, 255), 255, 255);
        }

        int TriangleRow(float3 local, float3 n)
        {
            float3 w = s.min + local;
            var c = ColumnAt(local);
            if (c.river > 0.4f && w.y < c.waterY + 0.8f && w.y > c.waterY - 25f) return s.stoneRow;
            if (c.tierRiver > 0.4f && w.y < c.waterY2 + 0.8f && w.y > c.waterY2 - 6f) return s.stoneRow;
            if (n.y > 0.72f)
            {
                if (w.y > p.rimY + 300f) return s.snowRow;
                bool forest = c.forest > (w.y > p.rimY - 20f ? 0.55f : 0.45f);
                return forest ? s.forestFloorRow : s.groundRow;
            }
            if (n.y > 0.45f) return c.forest > 0.62f && w.y > p.rimY - 20f ? s.forestFloorRow : s.groundRow;
            // Cliff faces: horizontal strata bands.
            float band = floor((w.y + 6f * noise.snoise(w.xz * 0.008f)) / 9f);
            uint h = WorldHash.Hash((int)band, 0, p.seed, 0x51A7u);
            float roll = WorldHash.ToFloat01(h);
            return roll < 0.5f ? s.stoneRow : roll < 0.85f ? s.greyRow : s.rustRow;
        }
    }
}
