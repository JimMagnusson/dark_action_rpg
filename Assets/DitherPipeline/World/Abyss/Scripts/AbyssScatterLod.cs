using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace DitherPipeline.World
{
    /// <summary>
    /// Builds simplified copies of a mesh by vertex clustering: vertices are snapped into a grid of cubes
    /// (cells along the longest side), each cell's vertices merge into one, and triangles that collapse are
    /// dropped. Works on any mesh. Vertices only merge within the same submesh and the same vertex colour,
    /// because the colour picks the palette row (an averaged colour would land on the wrong row).
    /// The result is flat shaded, which suits low-poly scenery seen from far away.
    /// </summary>
    public static class AbyssMeshLod
    {
        public static Mesh Cluster(Mesh src, int cells, string suffix)
        {
            if (src == null) return null;
            cells = Mathf.Max(1, cells);
            var verts = src.vertices;
            var colors = src.colors32;
            var uvs = src.uv;
            bool hasColor = colors != null && colors.Length == verts.Length;
            bool hasUv = uvs != null && uvs.Length == verts.Length;
            var b = src.bounds;
            float cell = Mathf.Max(Mathf.Max(b.size.x, b.size.y), Mathf.Max(b.size.z, 1e-4f)) / cells;

            var key = new Dictionary<(int, int, int, int, uint), int>();
            var sum = new List<Vector3>();
            var count = new List<int>();
            var clusterColor = new List<Color32>();
            var clusterUv = new List<Vector2>();

            var outVerts = new List<Vector3>();
            var outNormals = new List<Vector3>();
            var outColors = new List<Color32>();
            var outUvs = new List<Vector2>();
            var subIndices = new List<int>[src.subMeshCount];
            var seen = new HashSet<(int, int, int)>();

            // Pass 1: cluster ids per (submesh, vertex).
            var ids = new int[src.subMeshCount][];
            for (int sm = 0; sm < src.subMeshCount; sm++)
            {
                var tris = src.GetTriangles(sm);
                ids[sm] = new int[tris.Length];
                for (int i = 0; i < tris.Length; i++)
                {
                    int v = tris[i];
                    Vector3 p = verts[v] - b.min;
                    Color32 c = hasColor ? colors[v] : new Color32(255, 255, 255, 255);
                    uint packed = ((uint)c.r << 24) | ((uint)c.g << 16) | ((uint)c.b << 8) | c.a;
                    var k = (Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.y / cell), Mathf.FloorToInt(p.z / cell), sm, packed);
                    if (!key.TryGetValue(k, out int id))
                    {
                        id = sum.Count;
                        key[k] = id;
                        sum.Add(Vector3.zero);
                        count.Add(0);
                        clusterColor.Add(c);
                        clusterUv.Add(hasUv ? uvs[v] : Vector2.zero);
                    }
                    ids[sm][i] = id;
                }
            }
            // Average each cluster once per distinct source vertex.
            var counted = new HashSet<(int, int)>();
            for (int sm = 0; sm < src.subMeshCount; sm++)
            {
                var tris = src.GetTriangles(sm);
                for (int i = 0; i < tris.Length; i++)
                    if (counted.Add((ids[sm][i], tris[i]))) { sum[ids[sm][i]] += verts[tris[i]]; count[ids[sm][i]]++; }
            }

            // Pass 2: unshared, flat-shaded triangles that survive the merge.
            for (int sm = 0; sm < src.subMeshCount; sm++)
            {
                var list = subIndices[sm] = new List<int>();
                var tri = ids[sm];
                seen.Clear();
                for (int i = 0; i + 2 < tri.Length; i += 3)
                {
                    int a = tri[i], c1 = tri[i + 1], c2 = tri[i + 2];
                    if (a == c1 || c1 == c2 || a == c2) continue;
                    int lo = Mathf.Min(a, Mathf.Min(c1, c2)), hi = Mathf.Max(a, Mathf.Max(c1, c2)), mid = a + c1 + c2 - lo - hi;
                    if (!seen.Add((lo, mid, hi))) continue;
                    Vector3 pa = sum[a] / count[a], pb = sum[c1] / count[c1], pc = sum[c2] / count[c2];
                    Vector3 n = Vector3.Cross(pb - pa, pc - pa);
                    if (n.sqrMagnitude < 1e-12f) continue;
                    n.Normalize();
                    foreach (var (id, p) in new[] { (a, pa), (c1, pb), (c2, pc) })
                    {
                        list.Add(outVerts.Count);
                        outVerts.Add(p);
                        outNormals.Add(n);
                        outColors.Add(clusterColor[id]);
                        outUvs.Add(clusterUv[id]);
                    }
                }
            }

            var mesh = new Mesh { name = src.name + suffix };
            if (outVerts.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(outVerts);
            mesh.SetNormals(outNormals);
            if (hasColor) mesh.SetColors(outColors);
            if (hasUv) mesh.SetUVs(0, outUvs);
            mesh.subMeshCount = src.subMeshCount;
            for (int sm = 0; sm < src.subMeshCount; sm++) mesh.SetTriangles(subIndices[sm], sm, false);
            mesh.RecalculateBounds();
            mesh.UploadMeshData(false);
            return mesh;
        }

        public static long Triangles(Mesh m)
        {
            if (m == null) return 0;
            long n = 0;
            for (int i = 0; i < m.subMeshCount; i++) n += m.GetIndexCount(i) / 3;
            return n;
        }
    }

    /// <summary>
    /// Draws the Abyss scatter with three levels of detail per layer: the full mesh, a simplified mesh
    /// and a coarse mesh (AbyssMeshLod). Instances are sorted into LODs by their distance to the camera.
    /// Neighbouring LODs share a cross-fade band that the shader resolves per pixel with the dither noise
    /// (DitherRampLit _LodFade), and the last LOD dithers out before the render distance, so nothing pops.
    /// One RenderMeshInstanced call per (layer, LOD, variant, submesh); rebuilt when the camera moves a few metres.
    /// </summary>
    public class AbyssScatterRenderer
    {
        public const int LodCount = 3;
        /// <summary>Instances within this many metres outside a band still go into that LOD's batch,
        /// so the camera can move between rebuilds without leaving gaps (the shader hides the extras).</summary>
        public const float BandMargin = 12f;
        /// <summary>The farthest LOD uses only this many mesh variants: nobody tells them apart at that range,
        /// and every variant is its own draw call in every pass.</summary>
        public const int FarVariants = 2;
        /// <summary>Layers whose meshes average fewer triangles per variant skip LODs.</summary>
        public const int LodMinTriangles = 500;

        static float AverageTriangles(Mesh[] meshes)
        {
            long n = 0; int c = 0;
            foreach (var m in meshes) if (m != null) { n += AbyssMeshLod.Triangles(m); c++; }
            return c > 0 ? (float)n / c : 0f;
        }

        static readonly int LodFadeId = Shader.PropertyToID("_LodFade");
        static readonly int LodCamId = Shader.PropertyToID("_DitherLodCamPos");

        class Batch
        {
            public Mesh mesh;
            public int submesh;
            public Material material;
            public int layer, lod;
            public Matrix4x4[] matrices = new Matrix4x4[64];
            public int count;
        }

        readonly List<AbyssLayer> _layers;
        readonly Mesh[][] _meshes;                 // [layer][variant], full detail (also used by previews and colliders)
        readonly Mesh[][][] _lodMeshes;            // [layer][lod][variant]
        readonly List<Batch>[][][] _batches;       // [layer][lod][variant] -> per submesh
        readonly MaterialPropertyBlock[][] _props; // [layer][lod]
        readonly Vector2[][] _band;                // [layer][lod] inclusion band (m)
        readonly ShadowCastingMode[][] _shadows;   // [layer][lod]
        readonly bool[] _ownBase;
        readonly float[] _reach;                   // [layer] farthest distance any LOD batch takes instances from
        readonly List<Batch> _order = new List<Batch>(); // every batch, grouped by material so passes switch less
        readonly bool[] _layerLods;                // [layer] LODs in use (heavy meshes only)
        public bool LayerUsesLods(int layer) => _layerLods[layer];
        Bounds _bounds;
        float _maxDistance;

        public Mesh[][] Meshes => _meshes;
        /// <summary>Instances put into each LOD's batches by the last rebuild, [layer, lod].</summary>
        public int[,] Instances { get; }
        /// <summary>Triangles of the scatter submitted per frame (before the shader's fade culling).</summary>
        public long SubmittedTriangles { get; private set; }
        public int DrawCalls { get; private set; }
        public Vector4 Bands(int layer, int lod) => _props[layer][lod].GetVector(LodFadeId);
        public long LodTriangles(int layer, int lod) { long n = 0; foreach (var m in _lodMeshes[layer][lod]) n += AbyssMeshLod.Triangles(m); return n; }

        public AbyssScatterRenderer(WorldGenSettings gen, List<AbyssLayer> layers, bool lods = true)
        {
            _layers = layers;
            _layerLods = new bool[layers.Count];
            int count = layers.Count;
            _meshes = new Mesh[count][];
            _lodMeshes = new Mesh[count][][];
            _batches = new List<Batch>[count][][];
            _props = new MaterialPropertyBlock[count][];
            _band = new Vector2[count][];
            _shadows = new ShadowCastingMode[count][];
            _ownBase = new bool[count];
            _reach = new float[count];
            Instances = new int[count, LodCount];
            float shadowDistance = ShadowDistance();
            for (int l = 0; l < count; l++)
            {
                var L = layers[l];
                var lp = gen.BuildLayerParams(l);
                bool custom = L.meshKind == ProceduralMeshKind.Custom && L.customMeshes != null && L.customMeshes.Length > 0;
                _ownBase[l] = !custom;
                _meshes[l] = custom ? L.customMeshes : ProceduralMeshes.Build(L.meshKind, lp.variantCount, gen.seed + l * 101);
                _maxDistance = Mathf.Max(_maxDistance, L.renderDistance);

                // A light mesh costs less at full detail than as three batches (each a draw call in every pass).
                bool lod = lods && AverageTriangles(_meshes[l]) >= LodMinTriangles;
                _layerLods[l] = lod;
                var grid = L.lodGrid;
                if (grid.x < 2) grid.x = 7;
                if (grid.y < 1) grid.y = 3;
                _lodMeshes[l] = new Mesh[LodCount][];
                _lodMeshes[l][0] = _meshes[l];
                _lodMeshes[l][1] = new Mesh[_meshes[l].Length];
                _lodMeshes[l][2] = new Mesh[_meshes[l].Length];
                for (int v = 0; v < _meshes[l].Length; v++)
                {
                    // A LOD that collapses (thin roots on a coarse grid) reuses the one before it instead of vanishing.
                    if (!lod) { _lodMeshes[l][1][v] = _lodMeshes[l][2][v] = _meshes[l][v]; continue; }
                    _lodMeshes[l][1][v] = KeepOrFallBack(AbyssMeshLod.Cluster(_meshes[l][v], grid.x, " LOD1"), _meshes[l][v]);
                    _lodMeshes[l][2][v] = v < FarVariants
                        ? KeepOrFallBack(AbyssMeshLod.Cluster(_meshes[l][v], grid.y, " LOD2"), _lodMeshes[l][1][v])
                        : _lodMeshes[l][2][v % FarVariants];
                }

                L.ResolveLod(out float d1, out float d2, out float r, out float f);
                float w1 = d1 * f, w2 = d2 * f, wr = r * f;
                var fades = new[]
                {
                    new Vector4(0f, 0f, d1 - w1, d1),
                    new Vector4(d1 - w1, d1, d2 - w2, d2),
                    new Vector4(d2 - w2, d2, r - wr, r),
                };
                if (!lod)
                {
                    // Full detail only, hard cut-off at the render distance (no fade): the pre-LOD behaviour.
                    fades = new[] { new Vector4(0f, 0f, 0f, 0f), new Vector4(1f, 0f, 0f, 0f), new Vector4(1f, 0f, 0f, 0f) };
                }
                _props[l] = new MaterialPropertyBlock[LodCount];
                _band[l] = new Vector2[LodCount];
                _shadows[l] = new ShadowCastingMode[LodCount];
                _batches[l] = new List<Batch>[LodCount][];
                for (int k = 0; k < LodCount; k++)
                {
                    _props[l][k] = new MaterialPropertyBlock();
                    _props[l][k].SetVector(LodFadeId, fades[k]);
                    _band[l][k] = !lod ? (k == 0 ? new Vector2(0f, r) : new Vector2(1e9f, -1e9f)) : new Vector2(fades[k].x, fades[k].w);
                    _reach[l] = Mathf.Max(_reach[l], _band[l][k].y + BandMargin);
                    // Only LODs that start inside the shadow distance cast: the rest would go into every cascade for nothing.
                    _shadows[l][k] = L.castShadows && _band[l][k].x - BandMargin < shadowDistance ? ShadowCastingMode.On : ShadowCastingMode.Off;
                    var meshes = _lodMeshes[l][k];
                    _batches[l][k] = new List<Batch>[meshes.Length];
                    for (int v = 0; v < meshes.Length; v++)
                    {
                        var mesh = meshes[v];
                        _batches[l][k][v] = new List<Batch>();
                        if (mesh == null || (k == 2 && lod && v >= FarVariants)) continue; // far variants fold into v % FarVariants
                        for (int sm = 0; sm < mesh.subMeshCount; sm++)
                        {
                            if (mesh.GetIndexCount(sm) == 0) continue;
                            Material mat = L.materials != null && L.materials.Length > 0 ? L.materials[Mathf.Min(sm, L.materials.Length - 1)] : null;
                            if (mat == null) continue;
                            if (!mat.enableInstancing) mat.enableInstancing = true;
                            var batch = new Batch { mesh = mesh, submesh = sm, material = mat, layer = l, lod = k };
                            _batches[l][k][v].Add(batch);
                            _order.Add(batch);
                        }
                    }
                }
            }
            // Same material back to back (then same LOD, so the same fade values): fewer pass switches per frame.
            _order.Sort((a, b) =>
            {
                int c = a.material.GetInstanceID().CompareTo(b.material.GetInstanceID());
                if (c != 0) return c;
                c = a.layer.CompareTo(b.layer);
                return c != 0 ? c : a.lod.CompareTo(b.lod);
            });
        }

        static float ShadowDistance()
        {
            var urp = GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
            return urp != null ? urp.shadowDistance : QualitySettings.shadowDistance;
        }

        /// <summary>Sorts every instance within reach into the LOD batches its camera distance falls in.</summary>
        public void Rebuild(IEnumerable<WorldChunk> chunks, Vector3 camera)
        {
            for (int l = 0; l < _batches.Length; l++)
                for (int k = 0; k < LodCount; k++)
                {
                    Instances[l, k] = 0;
                    foreach (var variant in _batches[l][k])
                        foreach (var b in variant) b.count = 0;
                }
            _bounds = new Bounds(camera, Vector3.one * (_maxDistance + BandMargin) * 2f);

            foreach (var chunk in chunks)
            {
                if (chunk.instances == null) continue;
                foreach (var inst in chunk.instances)
                {
                    int l = inst.layer;
                    if (l >= _batches.Length || !_layers[l].enabled) continue;
                    Vector3 pos = inst.position;
                    float d = Vector3.Distance(pos, camera);
                    var bands = _band[l];
                    if (d > _reach[l]) continue;
                    Matrix4x4 m = default;
                    bool made = false;
                    for (int k = 0; k < LodCount; k++)
                    {
                        if (d < bands[k].x - BandMargin || d > bands[k].y + BandMargin) continue;
                        var variants = _batches[l][k];
                        if (inst.variant >= variants.Length) continue;
                        int v = k == 2 && _layerLods[l] ? inst.variant % FarVariants : inst.variant;
                        if (!made) { m = Matrix4x4.TRS(pos, inst.rotation, Vector3.one * inst.scale); made = true; }
                        Instances[l, k]++;
                        foreach (var b in variants[v])
                        {
                            if (b.count == b.matrices.Length) System.Array.Resize(ref b.matrices, b.count * 2);
                            b.matrices[b.count++] = m;
                        }
                    }
                }
            }
        }

        public void Draw(Vector3 camera)
        {
            Shader.SetGlobalVector(LodCamId, camera);
            long tris = 0;
            int calls = 0;
            foreach (var b in _order)
            {
                if (b.count == 0) continue;
                var rp = new RenderParams(b.material)
                {
                    worldBounds = _bounds,
                    shadowCastingMode = _shadows[b.layer][b.lod],
                    receiveShadows = true,
                    matProps = _props[b.layer][b.lod],
                };
                Graphics.RenderMeshInstanced(rp, b.mesh, b.submesh, b.matrices, b.count);
                tris += (long)(b.mesh.GetIndexCount(b.submesh) / 3) * b.count;
                calls++;
            }
            SubmittedTriangles = tris;
            DrawCalls = calls;
        }

        /// <summary>Destroys the meshes this renderer made. keepFullDetail: leave LOD 0 (edit-mode previews still use it).</summary>
        public void Dispose(bool immediate, bool keepFullDetail = false)
        {
            var done = new HashSet<Mesh>();
            for (int l = 0; l < _lodMeshes.Length; l++)
            {
                var keep = new HashSet<Mesh>();
                if (!_ownBase[l] || keepFullDetail) foreach (var m in _meshes[l]) if (m != null) keep.Add(m);
                for (int k = 0; k < LodCount; k++)
                    foreach (var m in _lodMeshes[l][k])
                        if (m != null && !keep.Contains(m) && done.Add(m)) { if (immediate) Object.DestroyImmediate(m); else Object.Destroy(m); }
            }
        }

        static Mesh KeepOrFallBack(Mesh lod, Mesh previous)
        {
            if (lod != null && AbyssMeshLod.Triangles(lod) >= 4) return lod;
            if (lod != null) { if (Application.isPlaying) Object.Destroy(lod); else Object.DestroyImmediate(lod); }
            return previous;
        }
    }
}
