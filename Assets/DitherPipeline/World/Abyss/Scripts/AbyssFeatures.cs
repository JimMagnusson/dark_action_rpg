using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace DitherPipeline.World
{
    /// <summary>
    /// One-off features of the Abyss, built once from the seed:
    ///  - waterfalls wherever a river reaches the rim: a ribbon that falls in front of the wall (and the
    ///    spiral path, so the path passes behind the water), stepping out over ledges, to the floor;
    ///  - mist: layered dithered-alpha sheets filling the pit, thicker with depth, plus spray at each fall.
    /// Water and mist scroll their texture each frame.
    /// </summary>
    public class AbyssFeatures
    {
        public struct Waterfall { public float angle, width, topY, bottomY; public Vector3 lip; }

        public readonly List<Waterfall> waterfalls = new List<Waterfall>();
        public int MistLayerCount { get; private set; }
        public Transform Root { get; private set; }

        readonly List<Material> _waterMats = new List<Material>();
        readonly List<Material> _mistMats = new List<Material>();
        readonly List<Mesh> _meshes = new List<Mesh>();
        bool _preview;
        float _time;

        public static AbyssFeatures Build(AbyssSettings s, AbyssParams p, Transform parent, bool preview)
        {
            var f = new AbyssFeatures { _preview = preview };
            var root = new GameObject("Abyss Features").transform;
            root.SetParent(parent, false);
            f.Root = root;
            if (s.waterfalls && s.waterfallMaterial != null) f.BuildWaterfalls(s, p, root);
            if (s.pitMist && s.mistMaterial != null) f.BuildMist(s, p, root);
            return f;
        }

        // ------------------------------------------------------------------ waterfalls
        /// <summary>Angles (radians) where a river crosses the rim, with its width in metres.</summary>
        public static List<(float angle, float width)> FindOutlets(in AbyssParams p, int samples = 2048)
        {
            var result = new List<(float, float)>();
            bool[] wet = new bool[samples];
            float[] arc = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                float a = i * Mathf.PI * 2f / samples;
                float2 dir = new float2(Mathf.Cos(a), Mathf.Sin(a));
                var c0 = AbyssField.Column(p, dir * p.pitRadius);
                var c = AbyssField.Column(p, dir * (c0.pitR0 + 14f));
                wet[i] = c.river > 0.35f && c.waterY > AbyssField.NoWater + 1f;
                arc[i] = (c0.pitR0 + 14f) * Mathf.PI * 2f / samples;
            }
            // Start scanning at a dry sample so no run is split across index 0.
            int start = 0;
            while (start < samples && wet[start]) start++;
            if (start == samples) return result;
            int run = 0; float runArc = 0f; int runStart = 0;
            for (int k = 1; k <= samples; k++)
            {
                int i = (start + k) % samples;
                if (wet[i]) { if (run == 0) runStart = k; run++; runArc += arc[i]; continue; }
                if (run > 0)
                {
                    float mid = (start + runStart + (run - 1) * 0.5f) * Mathf.PI * 2f / samples;
                    result.Add((mid % (Mathf.PI * 2f), runArc));
                }
                run = 0; runArc = 0f;
            }
            return result;
        }

        void BuildWaterfalls(AbyssSettings s, AbyssParams p, Transform root)
        {
            var mat = new Material(s.waterfallMaterial) { name = "Waterfall (runtime)" };
            _waterMats.Add(mat);
            var spray = s.mistMaterial != null ? new Material(s.mistMaterial) { name = "Spray (runtime)" } : null;
            if (spray != null) { spray.SetFloat("_Cutoff", 0.3f); _mistMats.Add(spray); }

            foreach (var (angle, arcWidth) in FindOutlets(p))
            {
                float2 dir = new float2(Mathf.Cos(angle), Mathf.Sin(angle));
                var col = AbyssField.Column(p, dir * p.pitRadius);
                var up = AbyssField.Column(p, dir * (col.pitR0 + 14f));
                float topY = up.waterY + 0.2f;
                float width = Mathf.Clamp(arcWidth * 0.8f + 4f, 8f, 18f);
                float3 d3 = new float3(dir.x, 0f, dir.y);
                float3 across = new float3(-dir.y, 0f, dir.x);

                // The fall line: over the lip, out in front of the wall (and the path, if any), down to the floor or lake,
                // or until it has dropped waterfallMaxDrop and breaks up into spray.
                var pts = new List<float3> { d3 * (col.pitR0 + 10f) + new float3(0, topY, 0), d3 * (col.pitR0 + 1f) + new float3(0, topY - 0.3f, 0) };
                float fallR = col.pitR0 - 3f;
                float y = topY - 2f;
                float bottom = p.pitFloorY;
                bool landed = false;
                float clear = (p.spiral != 0 ? p.spiralWidth : 0f) + 4f;
                for (int guard = 0; guard < 2000; guard++, y -= 3f)
                {
                    if (topY - y > s.waterfallMaxDrop) { bottom = y + 3f; break; }
                    float wallR = AbyssField.PitRadius(p, col, y);
                    fallR = Mathf.Min(fallR, wallR - clear);
                    var c = AbyssField.Column(p, dir * fallR);
                    float floor = Mathf.Max(c.floorY, p.lakeY);
                    if (y <= floor)
                    {
                        bottom = floor;
                        landed = true;
                        pts.Add(d3 * fallR + new float3(0, floor - 1f, 0));
                        break;
                    }
                    pts.Add(d3 * fallR + new float3(0, y, 0));
                }

                var mesh = Ribbon(pts, across, width, -d3);
                mesh.name = "Waterfall";
                _meshes.Add(mesh);
                AddRenderer(root, "Waterfall", mesh, mat);

                if (spray != null)
                {
                    if (landed)
                    {
                        var foot = pts[pts.Count - 1];
                        var disc = Disc(foot + new float3(0, 2.5f, 0), width * 2.2f, 24, 0.08f);
                        _meshes.Add(disc);
                        AddRenderer(root, "Spray", disc, spray);
                    }
                    // A second, wider sheet of spray in front of the fall.
                    var sprayPts = new List<float3>();
                    for (int i = 2; i < pts.Count; i += 2) sprayPts.Add(pts[i] - d3 * 2.5f);
                    if (sprayPts.Count >= 2)
                    {
                        var sheet = Ribbon(sprayPts, across, width * 1.7f, -d3);
                        _meshes.Add(sheet);
                        AddRenderer(root, "Spray Sheet", sheet, spray);
                    }
                }

                waterfalls.Add(new Waterfall
                {
                    angle = angle, width = width, topY = topY, bottomY = bottom,
                    lip = (Vector3)(d3 * col.pitR0 + new float3(0, topY, 0)),
                });
            }
        }

        static Mesh Ribbon(List<float3> pts, float3 across, float width, float3 facing)
        {
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var uv = new List<Vector2>();
            var t = new List<int>();
            float len = 0f;
            for (int i = 0; i < pts.Count; i++)
            {
                if (i > 0) len += math.distance(pts[i], pts[i - 1]);
                float grow = 1f + 0.5f * (i / (float)Mathf.Max(1, pts.Count - 1));
                float3 h = across * (width * 0.5f * grow);
                v.Add(pts[i] - h); v.Add(pts[i] + h);
                n.Add(facing); n.Add(facing);
                uv.Add(new Vector2(0f, len / 10f)); uv.Add(new Vector2(width / 10f, len / 10f));
                if (i > 0)
                {
                    int k = i * 2;
                    t.Add(k - 2); t.Add(k); t.Add(k - 1);
                    t.Add(k - 1); t.Add(k); t.Add(k + 1);
                }
            }
            var mesh = new Mesh { indexFormat = v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(v); mesh.SetNormals(n); mesh.SetUVs(0, uv); mesh.SetTriangles(t, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        static Mesh Disc(float3 centre, float radius, int segments, float uvScale)
        {
            var v = new List<Vector3> { centre };
            var uv = new List<Vector2> { new Vector2(centre.x, centre.z) * uvScale };
            var t = new List<int>();
            for (int i = 0; i <= segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments;
                var q = centre + new float3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius;
                v.Add(q);
                uv.Add(new Vector2(q.x, q.z) * uvScale);
                if (i > 0) { t.Add(0); t.Add(i + 1); t.Add(i); }
            }
            var mesh = new Mesh { name = "Disc" };
            mesh.SetVertices(v); mesh.SetUVs(0, uv); mesh.SetTriangles(t, 0);
            var normals = new Vector3[v.Count];
            for (int i = 0; i < normals.Length; i++) normals[i] = Vector3.up;
            mesh.normals = normals;
            mesh.RecalculateBounds();
            return mesh;
        }

        // ------------------------------------------------------------------ mist
        void BuildMist(AbyssSettings s, AbyssParams p, Transform root)
        {
            int layers = Mathf.Max(1, s.mistLayers);
            float bottom = p.pitFloorY + 30f, top = p.rimY - s.mistTopDepth;
            const int segments = 128;
            var cols = new AbyssColumn[segments];
            for (int i = 0; i < segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments;
                cols[i] = AbyssField.Column(p, new float2(Mathf.Cos(a), Mathf.Sin(a)) * p.pitRadius);
            }
            for (int k = 0; k < layers; k++)
            {
                float t = layers == 1 ? 0f : k / (float)(layers - 1);
                float y = Mathf.Lerp(bottom, top, t);
                // Thicker (lower cutoff) towards the bottom.
                var mat = new Material(s.mistMaterial) { name = "Mist (runtime)" };
                mat.SetFloat("_Cutoff", Mathf.Lerp(0.38f, 0.62f, t));
                mat.SetTextureOffset("_BaseMap", new Vector2(k * 0.37f, k * 0.61f));
                _mistMats.Add(mat);

                var v = new List<Vector3> { new Vector3(0f, y, 0f) };
                var uv = new List<Vector2> { Vector2.zero };
                var tri = new List<int>();
                for (int i = 0; i <= segments; i++)
                {
                    int ii = i % segments;
                    float a = ii * Mathf.PI * 2f / segments;
                    float r = AbyssField.PitRadius(p, cols[ii], y) - 6f;
                    var q = new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r);
                    v.Add(q);
                    uv.Add(new Vector2(q.x, q.z) / 90f);
                    if (i > 0) { tri.Add(0); tri.Add(i + 1); tri.Add(i); }
                }
                var mesh = new Mesh { name = "Mist " + k };
                mesh.SetVertices(v); mesh.SetUVs(0, uv); mesh.SetTriangles(tri, 0);
                var nrm = new Vector3[v.Count];
                for (int i = 0; i < nrm.Length; i++) nrm[i] = Vector3.up;
                mesh.normals = nrm;
                mesh.RecalculateBounds();
                _meshes.Add(mesh);
                AddRenderer(root, "Mist " + k, mesh, mat);
            }
            MistLayerCount = layers;
        }

        static void AddRenderer(Transform root, string name, Mesh mesh, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        // ------------------------------------------------------------------ runtime
        public void Update(float dt)
        {
            _time += dt;
            foreach (var m in _waterMats) m.SetTextureOffset("_BaseMap", new Vector2(0f, _time * 0.9f));
            for (int i = 0; i < _mistMats.Count; i++)
            {
                var o = _mistMats[i].GetTextureOffset("_BaseMap");
                _mistMats[i].SetTextureOffset("_BaseMap", o + new Vector2(0.004f, 0.0023f) * dt * (1f + i * 0.15f));
            }
        }

        public void Dispose()
        {
            if (_preview) return; // preview objects keep their meshes and materials until the preview is cleared
            foreach (var m in _meshes) if (m != null) Object.Destroy(m);
            foreach (var m in _waterMats) if (m != null) Object.Destroy(m);
            foreach (var m in _mistMats) if (m != null) Object.Destroy(m);
            if (Root != null) Object.Destroy(Root.gameObject);
        }
    }
}
