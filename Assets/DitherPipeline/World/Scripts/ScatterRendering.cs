using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace DitherPipeline.World
{
    /// <summary>
    /// Draws every scatter instance with Graphics.RenderMeshInstanced: one batch per (layer, variant, submesh),
    /// rebuilt only when chunks change or the player has moved a few metres (distance culling per layer).
    /// </summary>
    public class ScatterRenderer
    {
        class Batch
        {
            public Mesh mesh;
            public int submesh;
            public Material material;
            public Matrix4x4[] matrices = new Matrix4x4[64];
            public int count;
        }

        readonly WorldGenSettings _settings;
        readonly Mesh[][] _meshes;           // [layer][variant]
        readonly List<Batch>[][] _batches;   // [layer][variant] -> per submesh
        readonly float[] _renderDistSq;
        readonly ShadowCastingMode[] _shadows;
        Bounds _bounds;

        public Mesh[][] Meshes => _meshes;

        public ScatterRenderer(WorldGenSettings settings)
        {
            _settings = settings;
            int layerCount = settings.layers.Count;
            _meshes = new Mesh[layerCount][];
            _batches = new List<Batch>[layerCount][];
            _renderDistSq = new float[layerCount];
            _shadows = new ShadowCastingMode[layerCount];
            for (int l = 0; l < layerCount; l++)
            {
                var L = settings.layers[l];
                var lp = settings.BuildLayerParams(l);
                _meshes[l] = L.meshKind == ProceduralMeshKind.Custom && L.customMeshes != null && L.customMeshes.Length > 0
                    ? L.customMeshes
                    : ProceduralMeshes.Build(L.meshKind, lp.variantCount, settings.seed + l * 101);
                _renderDistSq[l] = L.renderDistance * L.renderDistance;
                _shadows[l] = L.castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
                _batches[l] = new List<Batch>[_meshes[l].Length];
                for (int v = 0; v < _meshes[l].Length; v++)
                {
                    var mesh = _meshes[l][v];
                    _batches[l][v] = new List<Batch>();
                    if (mesh == null) continue;
                    for (int sm = 0; sm < mesh.subMeshCount; sm++)
                    {
                        Material mat = L.materials != null && L.materials.Length > 0
                            ? L.materials[Mathf.Min(sm, L.materials.Length - 1)] : null;
                        if (mat == null) continue;
                        if (!mat.enableInstancing) mat.enableInstancing = true;
                        _batches[l][v].Add(new Batch { mesh = mesh, submesh = sm, material = mat });
                    }
                }
            }
        }

        /// <summary>Collects matrices (local space = world - origin) of instances within each layer's render distance.</summary>
        public void Rebuild(IEnumerable<WorldChunk> chunks, Vector3 origin, Vector3 centerLocal)
        {
            foreach (var layer in _batches)
                foreach (var variant in layer)
                    foreach (var b in variant) b.count = 0;

            float maxDist = 0f;
            foreach (var l in _settings.layers) maxDist = Mathf.Max(maxDist, l.renderDistance);
            _bounds = new Bounds(centerLocal, new Vector3(maxDist * 2f, 2000f, maxDist * 2f));

            foreach (var chunk in chunks)
            {
                if (chunk.instances == null) continue;
                foreach (var inst in chunk.instances)
                {
                    int l = inst.layer;
                    if (l >= _batches.Length || !_settings.layers[l].enabled) continue;
                    var variants = _batches[l];
                    if (inst.variant >= variants.Length) continue;
                    Vector3 pos = (Vector3)inst.position - origin;
                    float dx = pos.x - centerLocal.x, dz = pos.z - centerLocal.z;
                    if (dx * dx + dz * dz > _renderDistSq[l]) continue;
                    var m = Matrix4x4.TRS(pos, inst.rotation, Vector3.one * inst.scale);
                    foreach (var b in variants[inst.variant])
                    {
                        if (b.count == b.matrices.Length) System.Array.Resize(ref b.matrices, b.count * 2);
                        b.matrices[b.count++] = m;
                    }
                }
            }
        }

        public void Draw()
        {
            for (int l = 0; l < _batches.Length; l++)
                foreach (var variant in _batches[l])
                    foreach (var b in variant)
                    {
                        if (b.count == 0) continue;
                        var rp = new RenderParams(b.material)
                        {
                            worldBounds = _bounds,
                            shadowCastingMode = _shadows[l],
                            receiveShadows = true,
                        };
                        Graphics.RenderMeshInstanced(rp, b.mesh, b.submesh, b.matrices, b.count);
                    }
        }

        public void Dispose(bool immediate)
        {
            for (int l = 0; l < _meshes.Length; l++)
            {
                var L = _settings.layers[l];
                if (L.meshKind == ProceduralMeshKind.Custom) continue;
                foreach (var m in _meshes[l])
                    if (m != null) { if (immediate) Object.DestroyImmediate(m); else Object.Destroy(m); }
            }
        }
    }

    /// <summary>Tag on pooled scatter colliders, so gameplay can find out what was hit (and remove it).</summary>
    public class ScatterCollider : MonoBehaviour
    {
        public ulong id;
        public int layer;
        public CapsuleCollider capsule;
        public BoxCollider box;
        public SphereCollider sphere;
    }

    /// <summary>
    /// Real colliders only for scatter near the player. A small pool of GameObjects is moved onto
    /// the nearest instances; everything further away is just drawn.
    /// </summary>
    public class ScatterColliderPool
    {
        readonly WorldGenSettings _settings;
        readonly Transform _parent;
        readonly Dictionary<ulong, ScatterCollider> _active = new Dictionary<ulong, ScatterCollider>();
        readonly Stack<ScatterCollider> _free = new Stack<ScatterCollider>();
        readonly HashSet<ulong> _wanted = new HashSet<ulong>();
        readonly List<ulong> _release = new List<ulong>();

        public ScatterColliderPool(WorldGenSettings settings, Transform parent)
        {
            _settings = settings;
            _parent = parent;
        }

        public IEnumerable<ScatterCollider> Active => _active.Values;

        public void Update(IEnumerable<WorldChunk> chunks, float3 playerWorld)
        {
            _wanted.Clear();
            foreach (var chunk in chunks)
            {
                if (chunk.instances == null) continue;
                foreach (var inst in chunk.instances)
                {
                    if (inst.layer >= _settings.layers.Count) continue;
                    var L = _settings.layers[inst.layer];
                    if (!L.enabled || L.collider == ColliderShape.None) continue;
                    float dx = inst.position.x - playerWorld.x, dz = inst.position.z - playerWorld.z;
                    if (dx * dx + dz * dz > L.colliderDistance * L.colliderDistance) continue;
                    _wanted.Add(inst.id);
                    if (_active.ContainsKey(inst.id)) continue;
                    var c = _free.Count > 0 ? _free.Pop() : Create();
                    Place(c, inst, L);
                    _active[inst.id] = c;
                }
            }
            _release.Clear();
            foreach (var kv in _active) if (!_wanted.Contains(kv.Key)) _release.Add(kv.Key);
            foreach (var id in _release) Release(id);
        }

        public void Release(ulong id)
        {
            if (!_active.TryGetValue(id, out var c)) return;
            _active.Remove(id);
            c.gameObject.SetActive(false);
            _free.Push(c);
        }

        public void ReleaseAll()
        {
            _release.Clear();
            _release.AddRange(_active.Keys);
            foreach (var id in _release) Release(id);
        }

        ScatterCollider Create()
        {
            var go = new GameObject("Scatter Collider");
            go.transform.SetParent(_parent, false);
            var c = go.AddComponent<ScatterCollider>();
            c.capsule = go.AddComponent<CapsuleCollider>();
            c.box = go.AddComponent<BoxCollider>();
            c.sphere = go.AddComponent<SphereCollider>();
            return c;
        }

        void Place(ScatterCollider c, ScatterInstance inst, ScatterLayer L)
        {
            c.id = inst.id;
            c.layer = inst.layer;
            c.gameObject.name = L.name + " Collider";
            var t = c.transform;
            t.localPosition = inst.position;   // parent sits at -origin, so local = world
            t.localRotation = inst.rotation;
            t.localScale = Vector3.one * inst.scale;
            c.capsule.enabled = L.collider == ColliderShape.Capsule;
            c.box.enabled = L.collider == ColliderShape.Box;
            c.sphere.enabled = L.collider == ColliderShape.Sphere;
            c.capsule.radius = L.colliderRadius;
            c.capsule.height = Mathf.Max(L.colliderHeight, L.colliderRadius * 2f);
            c.capsule.center = new Vector3(0f, c.capsule.height * 0.5f, 0f);
            c.box.size = L.colliderBox;
            c.box.center = new Vector3(0f, L.colliderBox.y * 0.5f, 0f);
            c.sphere.radius = L.colliderRadius;
            c.sphere.center = new Vector3(0f, L.colliderRadius * 0.6f, 0f);
            c.gameObject.SetActive(true);
        }
    }
}
