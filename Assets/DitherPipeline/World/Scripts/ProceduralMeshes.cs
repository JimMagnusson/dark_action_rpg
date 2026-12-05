using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace DitherPipeline.World
{
    /// <summary>
    /// Builds the scatter variants in code (dead trees, pines, rocks, graves...), seeded so every run
    /// gives the same shapes. Submesh 0 is wood / stone, submesh 1 (pines only) is foliage.
    /// </summary>
    public static class ProceduralMeshes
    {
        class Builder
        {
            public readonly List<Vector3> v = new List<Vector3>();
            public readonly List<int>[] t = { new List<int>(), new List<int>() };
            public int submeshes = 1;

            public Mesh ToMesh(string name, bool flat)
            {
                var mesh = new Mesh { name = name };
                if (flat)
                {
                    // Unshare vertices so each face gets its own normal: crisp, faceted rocks.
                    var fv = new List<Vector3>();
                    var ft = new List<int>[] { new List<int>(), new List<int>() };
                    for (int s = 0; s < submeshes; s++)
                        foreach (int i in t[s]) { ft[s].Add(fv.Count); fv.Add(v[i]); }
                    mesh.indexFormat = fv.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    mesh.SetVertices(fv);
                    mesh.subMeshCount = submeshes;
                    for (int s = 0; s < submeshes; s++) mesh.SetTriangles(ft[s], s);
                }
                else
                {
                    mesh.indexFormat = v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    mesh.SetVertices(v);
                    mesh.subMeshCount = submeshes;
                    for (int s = 0; s < submeshes; s++) mesh.SetTriangles(t[s], s);
                }
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                mesh.UploadMeshData(false);
                return mesh;
            }
        }

        static float R(System.Random rng, float a, float b) => a + (float)rng.NextDouble() * (b - a);
        static Vector3 Jitter(System.Random rng) => new Vector3(R(rng, -1, 1), R(rng, -1, 1), R(rng, -1, 1));

        public static Mesh[] Build(ProceduralMeshKind kind, int count, int seed)
        {
            var result = new Mesh[count];
            for (int i = 0; i < count; i++)
            {
                var rng = new System.Random(seed * 7919 + (int)kind * 104729 + i * 31);
                result[i] = BuildOne(kind, rng, kind + "_" + i);
            }
            return result;
        }

        static Mesh BuildOne(ProceduralMeshKind kind, System.Random rng, string name)
        {
            var b = new Builder();
            switch (kind)
            {
                case ProceduralMeshKind.DeadTree:
                {
                    float height = R(rng, 4.5f, 7.5f);
                    var lean = new Vector3(R(rng, -0.2f, 0.2f), 1f, R(rng, -0.2f, 0.2f)).normalized;
                    Branch(b, rng, Vector3.down * 0.3f, lean, height * 0.55f, R(rng, 0.18f, 0.3f), 4);
                    return b.ToMesh(name, false);
                }
                case ProceduralMeshKind.Pine: Pine(b, rng); return b.ToMesh(name, false);
                case ProceduralMeshKind.Rock: Rock(b, rng, 0.55f, 0.35f); return b.ToMesh(name, true);
                case ProceduralMeshKind.Boulder: Rock(b, rng, 1.2f, 0.28f); return b.ToMesh(name, true);
                case ProceduralMeshKind.Gravestone: Grave(b, rng); return b.ToMesh(name, true);
                case ProceduralMeshKind.Stump: Stump(b, rng); return b.ToMesh(name, false);
                case ProceduralMeshKind.DeadBush:
                {
                    for (int k = 0, n = 3 + rng.Next(3); k < n; k++)
                    {
                        var dir = (Vector3.up * 1.2f + new Vector3(R(rng, -1, 1), 0, R(rng, -1, 1))).normalized;
                        Branch(b, rng, Vector3.zero, dir, R(rng, 0.35f, 0.6f), 0.025f, 2, sides: 4);
                    }
                    return b.ToMesh(name, false);
                }
                case ProceduralMeshKind.HangingRoots:
                {
                    // Strands hanging from the origin (the attach point on a cliff), wandering as they fall.
                    for (int k = 0, n = 3 + rng.Next(4); k < n; k++)
                    {
                        var p = new Vector3(R(rng, -0.6f, 0.6f), 0f, R(rng, -0.3f, 0.3f));
                        float r = R(rng, 0.03f, 0.07f);
                        int segs = 4 + rng.Next(5);
                        for (int s = 0; s < segs; s++)
                        {
                            var q = p + new Vector3(R(rng, -0.25f, 0.25f), -R(rng, 0.6f, 1.2f), R(rng, -0.25f, 0.25f));
                            float r1 = r * (1f - (s + 1f) / (segs + 1f) * 0.8f);
                            Tube(b, 0, p, q, r, r1, 4);
                            p = q; r = r1;
                        }
                    }
                    return b.ToMesh(name, false);
                }
                default: Rock(b, rng, 0.5f, 0.3f); return b.ToMesh(name, true);
            }
        }

        // ------------------------------------------------------------------ primitives
        static void Tube(Builder b, int sub, Vector3 a, Vector3 c, float r0, float r1, int sides)
        {
            Vector3 dir = (c - a).normalized;
            Vector3 side = Vector3.Cross(dir, Mathf.Abs(dir.y) < 0.95f ? Vector3.up : Vector3.right).normalized;
            Vector3 up2 = Vector3.Cross(side, dir);
            int start = b.v.Count;
            for (int i = 0; i <= sides; i++)
            {
                float ang = i * Mathf.PI * 2f / sides;
                Vector3 o = side * Mathf.Cos(ang) + up2 * Mathf.Sin(ang);
                b.v.Add(a + o * r0);
                b.v.Add(c + o * r1);
            }
            var t = b.t[sub];
            for (int i = 0; i < sides; i++)
            {
                int k = start + i * 2;
                t.Add(k); t.Add(k + 1); t.Add(k + 2);
                t.Add(k + 1); t.Add(k + 3); t.Add(k + 2);
            }
        }

        /// <summary>Recursive gnarled branch (the same shape language as the arena's dead trees).</summary>
        static void Branch(Builder b, System.Random rng, Vector3 start, Vector3 dir, float len, float r, int depth, int sides = 6)
        {
            Vector3 mid = start + dir * len * 0.5f + Jitter(rng) * len * 0.08f;
            Vector3 dir2 = (dir + Jitter(rng) * 0.3f).normalized;
            Vector3 end = mid + dir2 * len * 0.5f;
            Tube(b, 0, start, mid, r, r * 0.85f, sides);
            Tube(b, 0, mid, end, r * 0.85f, r * 0.65f, sides);
            if (depth <= 0)
            {
                Tube(b, 0, end, end + dir2 * len * 0.35f, r * 0.65f, 0.004f, Mathf.Max(3, sides - 2));
                return;
            }
            int n = depth >= 3 ? 3 : 2 + rng.Next(2);
            for (int i = 0; i < n; i++)
            {
                Vector3 nd = (dir2 * 0.55f + Jitter(rng) * 0.85f + Vector3.up * 0.2f).normalized;
                Branch(b, rng, end, nd, len * R(rng, 0.55f, 0.75f), r * 0.6f, depth - 1, sides);
            }
        }

        /// <summary>Dark conifer: trunk plus ragged, drooping tiers. Strong silhouette in fog.</summary>
        static void Pine(Builder b, System.Random rng)
        {
            b.submeshes = 2;
            float height = R(rng, 7f, 11f);
            float baseR = R(rng, 1.8f, 2.6f);
            Tube(b, 0, Vector3.down * 0.4f, Vector3.up * height * 0.95f, R(rng, 0.16f, 0.24f), 0.04f, 6);
            int tiers = 5 + rng.Next(3);
            float y = height * R(rng, 0.18f, 0.28f);
            float step = (height - y) / tiers;
            for (int i = 0; i < tiers; i++)
            {
                float k = 1f - i / (float)tiers;
                float radius = baseR * (0.35f + 0.65f * k) * R(rng, 0.85f, 1.1f);
                float tierH = step * R(rng, 1.6f, 2.0f);
                const int sides = 9;
                int apex = b.v.Count;
                b.v.Add(new Vector3(R(rng, -0.08f, 0.08f), y + tierH, R(rng, -0.08f, 0.08f)));
                int ring = b.v.Count;
                for (int s = 0; s < sides; s++)
                {
                    float a = (s + R(rng, -0.25f, 0.25f)) * Mathf.PI * 2f / sides;
                    float rr = radius * R(rng, 0.7f, 1.15f);        // ragged edge
                    float droop = R(rng, 0.1f, 0.45f) * radius * 0.4f;
                    b.v.Add(new Vector3(Mathf.Cos(a) * rr, y - droop, Mathf.Sin(a) * rr));
                }
                int inner = b.v.Count;
                b.v.Add(new Vector3(0f, y + tierH * 0.15f, 0f));   // underside centre
                var t = b.t[1];
                for (int s = 0; s < sides; s++)
                {
                    int s1 = ring + s, s2 = ring + (s + 1) % sides;
                    t.Add(apex); t.Add(s2); t.Add(s1);
                    t.Add(inner); t.Add(s1); t.Add(s2);
                }
                y += step;
            }
        }

        /// <summary>Noise-displaced, flattened icosphere with faceted shading.</summary>
        static void Rock(Builder b, System.Random rng, float size, float roughness)
        {
            float t = (1f + Mathf.Sqrt(5f)) / 2f;
            var verts = new List<Vector3>
            {
                new Vector3(-1, t, 0), new Vector3(1, t, 0), new Vector3(-1, -t, 0), new Vector3(1, -t, 0),
                new Vector3(0, -1, t), new Vector3(0, 1, t), new Vector3(0, -1, -t), new Vector3(0, 1, -t),
                new Vector3(t, 0, -1), new Vector3(t, 0, 1), new Vector3(-t, 0, -1), new Vector3(-t, 0, 1),
            };
            var faces = new List<int>
            {
                0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
                3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1,
            };
            // One subdivision.
            var cache = new Dictionary<long, int>();
            int Mid(int a, int c)
            {
                long key = a < c ? ((long)a << 32) | (uint)c : ((long)c << 32) | (uint)a;
                if (cache.TryGetValue(key, out int m)) return m;
                verts.Add((verts[a] + verts[c]) * 0.5f);
                cache[key] = verts.Count - 1;
                return verts.Count - 1;
            }
            var sub = new List<int>();
            for (int i = 0; i < faces.Count; i += 3)
            {
                int a = faces[i], c = faces[i + 1], d = faces[i + 2];
                int ab = Mid(a, c), bc = Mid(c, d), ca = Mid(d, a);
                sub.AddRange(new[] { a, ab, ca, c, bc, ab, d, ca, bc, ab, bc, ca });
            }
            var stretch = new Vector3(R(rng, 0.8f, 1.3f), R(rng, 0.45f, 0.8f), R(rng, 0.8f, 1.3f));
            var off = new Vector3(R(rng, 0, 100), R(rng, 0, 100), R(rng, 0, 100));
            for (int i = 0; i < verts.Count; i++)
            {
                var n = verts[i].normalized;
                float d = Mathf.PerlinNoise(n.x * 1.7f + off.x, n.z * 1.7f + off.y) * 0.7f
                        + Mathf.PerlinNoise(n.y * 3.1f + off.z, n.x * 3.1f + off.x) * 0.3f;
                float r = 1f + (d - 0.5f) * 2f * roughness;
                var p = Vector3.Scale(n * r, stretch) * size;
                if (p.y < -0.15f * size) p.y = -0.15f * size + (p.y + 0.15f * size) * 0.3f; // flattish bottom
                b.v.Add(p + Vector3.up * size * 0.25f);
            }
            b.t[0].AddRange(sub);
        }

        static void Box(Builder b, Vector3 c, Vector3 size, Quaternion rot)
        {
            int s = b.v.Count;
            for (int i = 0; i < 8; i++)
            {
                var p = new Vector3((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.5f : 0.5f, (i & 4) == 0 ? -0.5f : 0.5f);
                b.v.Add(c + rot * Vector3.Scale(p, size));
            }
            int[] q = { 0, 2, 3, 1, 4, 5, 7, 6, 0, 1, 5, 4, 2, 6, 7, 3, 0, 4, 6, 2, 1, 3, 7, 5 };
            for (int f = 0; f < 6; f++)
            {
                int a = s + q[f * 4], c1 = s + q[f * 4 + 1], d = s + q[f * 4 + 2], e = s + q[f * 4 + 3];
                b.t[0].Add(a); b.t[0].Add(c1); b.t[0].Add(d);
                b.t[0].Add(a); b.t[0].Add(d); b.t[0].Add(e);
            }
        }

        static void Grave(Builder b, System.Random rng)
        {
            float h = R(rng, 0.8f, 1.35f), w = R(rng, 0.5f, 0.7f);
            int style = rng.Next(3);
            if (style == 2)
            {
                // Cross.
                Box(b, new Vector3(0, h * 0.55f, 0), new Vector3(0.16f, h * 1.2f, 0.16f), Quaternion.identity);
                Box(b, new Vector3(0, h * 0.85f, 0), new Vector3(w * 1.1f, 0.15f, 0.15f), Quaternion.identity);
                return;
            }
            Box(b, new Vector3(0, h * 0.5f - 0.1f, 0), new Vector3(w, h, 0.17f), Quaternion.identity);
            if (style == 0)
            {
                // Rounded top from a fan of thin slabs.
                for (int i = 0; i < 5; i++)
                {
                    float a = (i - 2) * 18f;
                    Box(b, new Vector3(Mathf.Sin(a * Mathf.Deg2Rad) * w * 0.25f, h - 0.1f + Mathf.Cos(a * Mathf.Deg2Rad) * w * 0.12f, 0),
                        new Vector3(w * 0.42f, 0.14f, 0.17f), Quaternion.Euler(0, 0, -a));
                }
            }
            if (rng.NextDouble() < 0.5) // a chipped corner block lying at the foot
                Box(b, new Vector3(R(rng, -0.3f, 0.3f), 0.05f, 0.35f), new Vector3(0.18f, 0.12f, 0.15f), Quaternion.Euler(0, R(rng, 0, 90), 12));
        }

        static void Stump(Builder b, System.Random rng)
        {
            float h = R(rng, 0.4f, 0.9f), r = R(rng, 0.22f, 0.38f);
            Tube(b, 0, Vector3.down * 0.2f, Vector3.up * h, r * 1.15f, r, 8);
            // Jagged broken top.
            int sides = 7;
            int c = b.v.Count;
            b.v.Add(Vector3.up * (h + R(rng, 0.0f, 0.1f)));
            for (int i = 0; i < sides; i++)
            {
                float a = i * Mathf.PI * 2f / sides;
                b.v.Add(new Vector3(Mathf.Cos(a) * r, h + R(rng, -0.05f, 0.35f), Mathf.Sin(a) * r));
            }
            for (int i = 0; i < sides; i++) { b.t[0].Add(c); b.t[0].Add(c + 1 + (i + 1) % sides); b.t[0].Add(c + 1 + i); }
            // Roots.
            for (int i = 0, n = 3 + rng.Next(3); i < n; i++)
            {
                float a = R(rng, 0, Mathf.PI * 2f);
                var dir = new Vector3(Mathf.Cos(a), -0.35f, Mathf.Sin(a)).normalized;
                Tube(b, 0, Vector3.up * 0.1f, Vector3.up * 0.1f + dir * R(rng, 0.5f, 0.9f), r * 0.35f, 0.02f, 5);
            }
        }
    }
}
