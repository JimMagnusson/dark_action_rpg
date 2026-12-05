using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DitherPipeline.World
{
    public readonly struct AbyssNodeKey : IEquatable<AbyssNodeKey>
    {
        public readonly int level;
        public readonly int3 coord;
        public AbyssNodeKey(int level, int3 coord) { this.level = level; this.coord = coord; }
        public bool Equals(AbyssNodeKey o) => level == o.level && coord.Equals(o.coord);
        public override bool Equals(object obj) => obj is AbyssNodeKey o && Equals(o);
        public override int GetHashCode() => (int)math.hash(new int4(coord, level));
        public AbyssNodeKey Parent => new AbyssNodeKey(level + 1, new int3(
            (int)math.floor(coord.x / 2f), (int)math.floor(coord.y / 2f), (int)math.floor(coord.z / 2f)));
        public override string ToString() => $"L{level} {coord.x},{coord.y},{coord.z}";
    }

    public class AbyssChunk
    {
        public AbyssNodeKey key;
        public float size;
        public float3 min;
        public bool built, empty, pending;
        public GameObject go;
        public Mesh mesh, waterMesh;
        public GameObject waterGo;
        public MeshCollider meshCollider;
        public JobHandle bakeHandle;
        public bool baking;
        /// <summary>Scatter instances, wrapped for the shared ScatterRenderer / collider pool.</summary>
        public WorldChunk scatter;
        public GraphicsBuffer grass;
        public int grassCount;
        public int InstanceCount => scatter?.instances?.Count ?? 0;
        public bool HasCollider => meshCollider != null && meshCollider.enabled && meshCollider.sharedMesh != null;
    }

    /// <summary>
    /// Streams the Abyss as an octree of cubic chunks around the player: every leaf has the same number
    /// of cells, so detail halves with each doubling of distance and the whole bounded world is always
    /// visible. Leaves are meshed with Surface Nets by Burst jobs straight from the density field; nothing
    /// is stored. A replaced chunk stays visible until everything that replaces it is ready (no holes).
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class AbyssStreamer : MonoBehaviour
    {
        public AbyssSettings settings;
        public Transform player;
        public bool placePlayerAtSpawn = true;

        public const string PreviewRootName = "Abyss Preview";

        public AbyssParams Params => _p;
        public AbyssExposure Exposure => _exposure;
        public bool Initialized => _initialized;
        public IEnumerable<AbyssChunk> Chunks => _chunks.Values;
        public int PendingCount => _builds.Count;
        public event Action ChunksChanged;

        class Build
        {
            public AbyssChunk chunk;
            public bool cancelled;
            public NativeArray<AbyssColumn> columns;
            public NativeArray<int> occupied;
            public NativeArray<float> density;
            public NativeList<float3> vertices, normals, waterVertices;
            public NativeList<Color32> colors;
            public NativeList<int> indices, waterIndices;
            public NativeList<ScatterInstance> instances;
            public NativeList<AbyssBlade> blades;
            public JobHandle handle;

            public void Dispose()
            {
                if (instances.IsCreated) instances.Dispose();
                if (blades.IsCreated) blades.Dispose();
                if (columns.IsCreated) columns.Dispose();
                if (occupied.IsCreated) occupied.Dispose();
                if (density.IsCreated) density.Dispose();
                if (vertices.IsCreated) vertices.Dispose();
                if (normals.IsCreated) normals.Dispose();
                if (colors.IsCreated) colors.Dispose();
                if (indices.IsCreated) indices.Dispose();
                if (waterVertices.IsCreated) waterVertices.Dispose();
                if (waterIndices.IsCreated) waterIndices.Dispose();
            }
        }

        readonly Dictionary<AbyssNodeKey, AbyssChunk> _chunks = new Dictionary<AbyssNodeKey, AbyssChunk>();
        readonly HashSet<AbyssNodeKey> _desired = new HashSet<AbyssNodeKey>();
        readonly List<AbyssNodeKey> _desiredOrder = new List<AbyssNodeKey>();
        readonly Dictionary<AbyssNodeKey, int> _pendingBelow = new Dictionary<AbyssNodeKey, int>();
        readonly List<Build> _builds = new List<Build>();
        readonly List<AbyssChunk> _scratch = new List<AbyssChunk>();
        AbyssParams _p;
        AbyssExposure _exposure;
        Transform _root;
        bool _initialized, _preview, _dirty, _changed, _retireDirty, _scatterDirty;
        Vector3 _lastCentre = new Vector3(1e9f, 0, 0);
        Vector3 _lastScatterCentre;
        Vector3 _prevCentre, _velocity;
        bool _hasPrevCentre;
        float _colliderTimer;

        // Scatter: the LOD instanced renderer and the shared collider pool, fed with an in-memory WorldGenSettings.
        WorldGenSettings _gen;
        AbyssScatterRenderer _renderer;
        ScatterColliderPool _colliders;
        NativeArray<AbyssLayerParams> _layerParams;
        AbyssFeatures _features;
        MaterialPropertyBlock _grassProps;
        static readonly int BladesId = Shader.PropertyToID("_Blades");
        readonly List<WorldChunk> _scatterChunks = new List<WorldChunk>();

        public ScatterColliderPool Colliders => _colliders;
        public AbyssFeatures Features => _features;
        public int ScatterInstanceCount { get { int n = 0; foreach (var c in _chunks.Values) n += c.InstanceCount; return n; } }
        public int GrassBladeCount { get { int n = 0; foreach (var c in _chunks.Values) n += c.grass != null ? c.grassCount : 0; return n; } }
        public AbyssScatterRenderer ScatterRenderer => _renderer;
        /// <summary>Grass blades drawn last frame (chunks within the grass distance).</summary>
        public int GrassBladesDrawn { get; private set; }
        const float ScatterRebuildDistance = AbyssScatterRenderer.BandMargin * 0.5f;

        // ------------------------------------------------------------------ lifecycle
        void Start()
        {
            if (settings == null) { Debug.LogError("[Abyss] AbyssStreamer needs an AbyssSettings asset.", this); enabled = false; return; }
            ClearEditorPreview();
            Init(false);
            Vector3 centre = player != null ? player.position : Vector3.zero;
            if (placePlayerAtSpawn && player != null)
            {
                GetSpawn(out var pos, out var rot);
                Teleport(player, pos, rot);
                centre = pos;
            }
            BuildImmediate(centre, settings.colliderMaxLevel);
        }

        void Init(bool preview)
        {
            _preview = preview;
            _p = settings.BuildParams();
            GetSpawn(out var spawnPos, out _);
            _spawnClear = new float4(spawnPos, settings.spawnClearRadius);
            if (_exposure == null)
            {
                _exposure = AbyssExposure.BakeOrLoad(settings);
                Debug.Log($"[Abyss] Exposure {(_exposure.fromCache ? "loaded" : "baked")} in {_exposure.bakeMs:0} ms ({_exposure.dims.x}x{_exposure.dims.y}x{_exposure.dims.z}).");
            }
            var rootGo = new GameObject(preview ? PreviewRootName : "Abyss Chunks");
            if (preview) rootGo.hideFlags = HideFlags.DontSave;
            SceneManager.MoveGameObjectToScene(rootGo, gameObject.scene);
            _root = rootGo.transform;

            _gen = ScriptableObject.CreateInstance<WorldGenSettings>();
            _gen.hideFlags = HideFlags.HideAndDontSave;
            _gen.seed = settings.seed;
            _gen.layers = new List<ScatterLayer>();
            if (_layerParams.IsCreated) _layerParams.Dispose();
            _layerParams = new NativeArray<AbyssLayerParams>(settings.layers.Count, Allocator.Persistent);
            for (int i = 0; i < settings.layers.Count; i++)
            {
                _gen.layers.Add(settings.layers[i].ToScatterLayer());
                _layerParams[i] = settings.layers[i].ToParams(i, (uint)settings.seed);
            }
            _renderer = new AbyssScatterRenderer(_gen, settings.layers, settings.scatterLods);
            if (!preview) _colliders = new ScatterColliderPool(_gen, _root);
            _features = AbyssFeatures.Build(settings, _p, _root, preview);

            _initialized = true;
            _dirty = true;
        }

        void OnDestroy() => Shutdown();

        void Shutdown()
        {
            if (!_initialized && _exposure == null) return;
            foreach (var b in _builds) { b.handle.Complete(); b.Dispose(); }
            _builds.Clear();
            foreach (var c in _chunks.Values) { c.bakeHandle.Complete(); DestroyChunkObjects(c); }
            _chunks.Clear();
            _exposure?.Dispose();
            _exposure = null;
            DisposeScatterSystems();
            if (_root != null && !_preview) DestroyObj(_root.gameObject);
            _initialized = false;
        }

        void DisposeScatterSystems()
        {
            if (_layerParams.IsCreated) _layerParams.Dispose();
            _renderer?.Dispose(!Application.isPlaying);
            _renderer = null;
            _features?.Dispose();
            _features = null;
            if (_gen != null) DestroyObj(_gen);
            _gen = null;
        }

        // ------------------------------------------------------------------ public API
        /// <summary>Spawn: on the rim where the spiral path starts, looking across the pit.</summary>
        float4 _spawnClear;
        DitherFog _fog;
        AbyssVolumetricFog _vfog;

        /// <summary>Applies AbyssSettings.fogEnabled to the camera's DitherFog (live toggle while playing).</summary>
        void SyncFog()
        {
            if (_fog == null) { var cam = Camera.main; if (cam == null) return; _fog = cam.GetComponent<DitherFog>(); if (_fog == null) return; }
            if (_fog.enabled != settings.fogEnabled) _fog.enabled = settings.fogEnabled;
            if (_vfog == null) _vfog = _fog.GetComponent<AbyssVolumetricFog>();
            if (_vfog == null) return;
            // The settings checkbox wins when it changes; V flips the fog in between (the checkbox is not touched).
            if (!_volFogSynced || settings.volumetricFog != _lastVolumetricFog) { _volFogSynced = true; _lastVolumetricFog = settings.volumetricFog; _vfog.enabled = settings.volumetricFog; ShowFogState(); }
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            bool toggle = kb != null && kb.vKey.wasPressedThisFrame;
#else
            bool toggle = Input.GetKeyDown(KeyCode.V);
#endif
            if (toggle) { _vfog.enabled = !_vfog.enabled; ShowFogState(); }
        }

        bool _volFogSynced, _lastVolumetricFog;

        void ShowFogState()
        {
            if (_vfog != null && _vfog.TryGetComponent<LowResCamera>(out var lr)) lr.SetInfo("Fog (V)", _vfog.enabled ? "on" : "off");
        }

        public void GetSpawn(out Vector3 position, out Quaternion rotation)
        {
            if (!_initialized) _p = settings.BuildParams();
            float a = _p.spiralStartAngle - 0.02f;
            float2 dir = new float2(Mathf.Cos(a), Mathf.Sin(a));
            var col = AbyssField.Column(_p, dir * _p.pitRadius);
            float2 xz = dir * (col.pitR0 + 22f);
            float y = AbyssField.SurfaceY(_p, xz);
            position = new Vector3(xz.x, y + 0.1f, xz.y);
            // Look along the path's direction of travel (counter-clockwise), turned towards the pit.
            float2 tangent = new float2(-dir.y, dir.x);
            float2 look = math.normalize(tangent * 0.8f - dir);
            rotation = Quaternion.LookRotation(new Vector3(look.x, 0f, look.y), Vector3.up);
        }

        public float SurfaceY(Vector3 pos) => AbyssField.SurfaceY(_p, new float2(pos.x, pos.z), pos.y + 2f);

        public float Density(Vector3 pos) => AbyssField.Density(_p, pos);

        float ChunkSize(int level) => settings.baseChunkSize * (1 << level);

        // ------------------------------------------------------------------ update
        void Update()
        {
            if (!_initialized || _preview) return;
            SyncFog();
            Vector3 centre = player != null ? player.position : Vector3.zero;
            // Stream ahead of the player along their velocity (a fall at 50+ m/s outruns a centred octree).
            if (_hasPrevCentre && Time.deltaTime > 0f)
            {
                Vector3 v = (centre - _prevCentre) / Time.deltaTime;
                _velocity = v.sqrMagnitude < 200f * 200f ? Vector3.Lerp(_velocity, v, 0.2f) : Vector3.zero; // teleports reset it
            }
            _prevCentre = centre;
            _hasPrevCentre = true;
            Vector3 lead = centre + Vector3.ClampMagnitude(_velocity * settings.streamLeadSeconds, settings.streamLeadMax);
            if ((lead - _lastCentre).sqrMagnitude > 4f) { _dirty = true; _lastCentre = lead; }
            if (_dirty) { ComputeDesired(lead); _dirty = false; }
            ScheduleMissing();
            CompleteBuilds(settings.maxAppliesPerFrame);
            CompleteBakes();
            if (_retireDirty) { _retireDirty = false; RetireReplaced(); }
            if (_changed) { _changed = false; _scatterDirty = true; ChunksChanged?.Invoke(); }

            // Scatter LODs are measured from the camera; rebuilt well before it can leave the band margin.
            var cam = Camera.main;
            Vector3 eye = cam != null ? cam.transform.position : centre;
            if (_scatterDirty || (eye - _lastScatterCentre).sqrMagnitude > ScatterRebuildDistance * ScatterRebuildDistance)
            {
                _renderer.Rebuild(ScatterChunks(), eye);
                _lastScatterCentre = eye;
                _scatterDirty = false;
            }
            _renderer.Draw(eye);
            _colliderTimer -= Time.deltaTime;
            if (_colliderTimer <= 0f && _colliders != null)
            {
                _colliderTimer = 0.25f;
                _colliders.Update(ScatterChunks(), (float3)centre);
            }
            DrawGrass(centre);
            _features?.Update(Time.deltaTime);
        }

        List<WorldChunk> ScatterChunks()
        {
            _scatterChunks.Clear();
            foreach (var c in _chunks.Values) if (c.scatter != null) _scatterChunks.Add(c.scatter);
            return _scatterChunks;
        }

        void DrawGrass(Vector3 centre)
        {
            int drawn = 0;
            if (settings.grassMaterial == null) return;
            _grassProps ??= new MaterialPropertyBlock();
            foreach (var c in _chunks.Values)
            {
                if (c.grass == null || c.grassCount == 0) continue;
                var b = new Bounds((Vector3)(c.min + c.size * 0.5f), Vector3.one * (c.size + 4f));
                if (b.SqrDistance(centre) > 90f * 90f) continue;
                _grassProps.SetBuffer(BladesId, c.grass);
                var rp = new RenderParams(settings.grassMaterial)
                {
                    worldBounds = b, matProps = _grassProps, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true,
                };
                Graphics.RenderPrimitives(rp, MeshTopology.Triangles, 15, c.grassCount);
                drawn += c.grassCount;
            }
            GrassBladesDrawn = drawn;
        }

        void ComputeDesired(Vector3 centre)
        {
            _retireDirty = true;
            _desired.Clear();
            _desiredOrder.Clear();
            int R = settings.rootLevel;
            float rootSize = ChunkSize(R);
            int half = Mathf.CeilToInt(settings.WorldHalfExtent / rootSize);
            // Root layers from below the pit floor up to the highest terrain.
            int yLo = Mathf.FloorToInt((settings.pitFloorY - settings.floorNoise - 64f) / rootSize);
            int yHi = Mathf.FloorToInt((settings.maxHeight + 32f) / rootSize);
            for (int z = -half; z < half; z++)
                for (int y = yLo; y <= yHi; y++)
                    for (int x = -half; x < half; x++)
                        Collect(R, new int3(x, y, z), centre);
            // Nearest and finest first.
            _desiredOrder.Sort((a, b) => Priority(a, centre).CompareTo(Priority(b, centre)));
        }

        float Priority(AbyssNodeKey k, Vector3 centre) => DistanceTo(k, centre) / ChunkSize(k.level) + k.level * 0.25f;

        float DistanceTo(AbyssNodeKey k, Vector3 p)
        {
            float s = ChunkSize(k.level);
            float3 min = (float3)k.coord * s, max = min + s;
            float3 q = math.clamp((float3)p, min, max);
            return math.distance(q, (float3)p);
        }

        void Collect(int level, int3 coord, Vector3 centre)
        {
            var key = new AbyssNodeKey(level, coord);
            if (level > 0 && DistanceTo(key, centre) < settings.lodFactor * ChunkSize(level))
            {
                for (int i = 0; i < 8; i++)
                    Collect(level - 1, coord * 2 + new int3(i & 1, (i >> 1) & 1, (i >> 2) & 1), centre);
                return;
            }
            _desired.Add(key);
            _desiredOrder.Add(key);
        }

        void ScheduleMissing()
        {
            foreach (var key in _desiredOrder)
            {
                if (_builds.Count >= settings.maxConcurrentJobs) break;
                if (_chunks.TryGetValue(key, out var chunk) && (chunk.built || chunk.pending)) continue;
                if (chunk == null) _chunks[key] = chunk = NewChunk(key);
                Schedule(chunk);
            }
        }

        AbyssChunk NewChunk(AbyssNodeKey key)
        {
            float s = ChunkSize(key.level);
            return new AbyssChunk { key = key, size = s, min = (float3)key.coord * s };
        }

        /// <summary>Removes chunks that are no longer wanted once everything covering their space is ready.</summary>
        void RetireReplaced()
        {
            _pendingBelow.Clear();
            var pendingSet = new HashSet<AbyssNodeKey>();
            foreach (var key in _desiredOrder)
            {
                if (_chunks.TryGetValue(key, out var c) && c.built) continue;
                pendingSet.Add(key);
                var k = key;
                for (int l = key.level; l < settings.rootLevel; l++)
                {
                    k = k.Parent;
                    _pendingBelow.TryGetValue(k, out int count);
                    _pendingBelow[k] = count + 1;
                }
            }
            _scratch.Clear();
            foreach (var c in _chunks.Values)
            {
                if (_desired.Contains(c.key)) continue;
                if (c.pending) { _scratch.Add(c); continue; } // will be cancelled
                if (_pendingBelow.ContainsKey(c.key)) continue;  // finer replacements not ready
                bool ancestorPending = false;
                var k = c.key;
                for (int l = c.key.level; l < settings.rootLevel && !ancestorPending; l++)
                {
                    k = k.Parent;
                    if (pendingSet.Contains(k)) ancestorPending = true;
                }
                if (ancestorPending) continue;
                _scratch.Add(c);
            }
            foreach (var c in _scratch) Unload(c);
        }

        // ------------------------------------------------------------------ jobs
        Build Schedule(AbyssChunk chunk)
        {
            int n = settings.cellsPerChunk;
            int g = n + 5;
            float voxel = chunk.size / n;
            bool wantGrass = chunk.key.level == 0 && settings.grassEnabled && settings.grassMaterial != null && !_preview;
            var b = new Build
            {
                chunk = chunk,
                columns = new NativeArray<AbyssColumn>(g * g, Allocator.Persistent, NativeArrayOptions.UninitializedMemory),
                occupied = new NativeArray<int>(1, Allocator.Persistent),
                density = new NativeArray<float>(g * g * g, Allocator.Persistent, NativeArrayOptions.UninitializedMemory),
                vertices = new NativeList<float3>(8192, Allocator.Persistent),
                normals = new NativeList<float3>(8192, Allocator.Persistent),
                colors = new NativeList<Color32>(8192, Allocator.Persistent),
                indices = new NativeList<int>(8192, Allocator.Persistent),
                waterVertices = new NativeList<float3>(64, Allocator.Persistent),
                waterIndices = new NativeList<int>(96, Allocator.Persistent),
                instances = new NativeList<ScatterInstance>(64, Allocator.Persistent),
                blades = new NativeList<AbyssBlade>(wantGrass ? 4096 : 1, Allocator.Persistent),
            };
            var colJob = new AbyssColumnJob { p = _p, min = chunk.min.xz, voxel = voxel, g = g, yLo = chunk.min.y - 4f * voxel, yHi = chunk.min.y + chunk.size + 4f * voxel, columns = b.columns };
            var h = colJob.Schedule(g * g, 32);
            var rangeJob = new AbyssRangeJob
            {
                p = _p, columns = b.columns, occupied = b.occupied,
                minY = chunk.min.y - 2f * voxel, maxY = chunk.min.y + chunk.size + 2f * voxel,
            };
            h = rangeJob.Schedule(h);
            var densityJob = new AbyssDensityJob { p = _p, columns = b.columns, occupied = b.occupied, min = chunk.min, voxel = voxel, g = g, density = b.density };
            h = densityJob.Schedule(g * g * g, 512, h);
            var meshJob = new AbyssMeshJob
            {
                p = _p, density = b.density, columns = b.columns, occupied = b.occupied, exposure = _exposure.Grid,
                s = new AbyssMeshSettings
                {
                    n = n, voxel = voxel, min = chunk.min, paletteRows = settings.paletteRows,
                    groundRow = settings.groundRow, forestFloorRow = settings.forestFloorRow, stoneRow = settings.stoneRow,
                    greyRow = settings.greyRow, rustRow = settings.rustRow, snowRow = settings.snowRow,
                    exposureMin = settings.exposureMin,
                },
                vertices = b.vertices, normals = b.normals, colors = b.colors, indices = b.indices,
                waterVertices = b.waterVertices, waterIndices = b.waterIndices,
            };
            var meshHandle = meshJob.Schedule(h);
            var scatterJob = new AbyssScatterJob
            {
                p = _p, layers = _layerParams, occupied = b.occupied, exposure = _exposure.Grid, level = chunk.key.level, spawnClear = _spawnClear,
                grid = new DensityGrid { density = b.density, n = n, voxel = voxel, min = chunk.min },
                output = b.instances,
            };
            var scatterHandle = scatterJob.Schedule(h);
            if (wantGrass)
            {
                var grassJob = new AbyssGrassJob
                {
                    vertices = b.vertices, normals = b.normals, colors = b.colors, chunkMin = chunk.min, seed = (uint)settings.seed,
                    paletteRows = settings.paletteRows, groundRow = settings.groundRow, forestFloorRow = settings.forestFloorRow,
                    maxBlades = settings.grassMaxPerChunk, perSquareMetre = settings.grassPerSquareMetre,
                    minExposure = settings.grassMinExposure, heightRange = settings.grassHeight, widthRange = settings.grassWidth,
                    noiseOffset = WorldHash.SeedOffset((uint)settings.seed, 77u), blades = b.blades,
                };
                meshHandle = grassJob.Schedule(meshHandle);
            }
            b.handle = JobHandle.CombineDependencies(meshHandle, scatterHandle);
            chunk.pending = true;
            _builds.Add(b);
            JobHandle.ScheduleBatchedJobs();
            return b;
        }

        void CompleteBuilds(int maxApplies)
        {
            int applied = 0;
            for (int i = 0; i < _builds.Count && applied < maxApplies; i++)
            {
                var b = _builds[i];
                if (!b.handle.IsCompleted) continue;
                b.handle.Complete();
                _builds.RemoveAt(i--);
                b.chunk.pending = false;
                if (!b.cancelled && _chunks.ContainsKey(b.chunk.key))
                {
                    Apply(b);
                    if (b.vertices.Length > 0) applied++;
                }
                b.Dispose();
            }
        }

        /// <summary>Synchronously builds every desired chunk at or below maxLevel (spawn, preview).</summary>
        public void BuildImmediate(Vector3 centre, int maxLevel)
        {
            ComputeDesired(centre);
            _lastCentre = centre;
            var list = new List<Build>();
            void Flush()
            {
                foreach (var b in list)
                {
                    b.handle.Complete();
                    _builds.Remove(b);
                    b.chunk.pending = false;
                    Apply(b);
                    b.Dispose();
                }
                list.Clear();
            }
            foreach (var key in _desiredOrder)
            {
                if (key.level > maxLevel) continue;
                if (!_chunks.TryGetValue(key, out var chunk)) _chunks[key] = chunk = NewChunk(key);
                if (chunk.built || chunk.pending) continue;
                list.Add(Schedule(chunk));
                if (list.Count >= 64) Flush(); // bounded memory: ~300 KB of native data per build
            }
            Flush();
            foreach (var c in _chunks.Values)
                if (c.baking) { c.bakeHandle.Complete(); FinishBake(c); }
        }

        void Apply(Build b)
        {
            var chunk = b.chunk;
            chunk.built = true;
            _changed = true;
            _retireDirty = true;
            if (b.vertices.Length == 0 && b.waterVertices.Length == 0)
            {
                chunk.empty = true;
                return;
            }
            EnsureObject(chunk);
            if (b.vertices.Length > 0)
            {
                var mesh = new Mesh { name = "Abyss " + chunk.key };
                mesh.indexFormat = b.vertices.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                mesh.SetVertices(b.vertices.AsArray());
                mesh.SetNormals(b.normals.AsArray());
                mesh.SetColors(b.colors.AsArray());
                mesh.SetIndices(b.indices.AsArray(), MeshTopology.Triangles, 0);
                mesh.RecalculateBounds();
                chunk.mesh = mesh;
                chunk.go.GetComponent<MeshFilter>().sharedMesh = mesh;
                if (chunk.key.level <= settings.colliderMaxLevel && !_preview)
                {
                    chunk.bakeHandle = new BakeColliderJob { meshId = mesh.GetEntityId() }.Schedule();
                    chunk.baking = true;
                }
                // Chunks without a collider never read their mesh back: drop the CPU copy (about half the mesh memory).
                else if (!_preview && Application.isPlaying) mesh.UploadMeshData(true);
            }
            if (b.waterVertices.Length > 0 && settings.waterMaterial != null)
            {
                chunk.waterGo = new GameObject("Water");
                chunk.waterGo.transform.SetParent(chunk.go.transform, false);
                chunk.waterGo.AddComponent<MeshFilter>();
                var wr = chunk.waterGo.AddComponent<MeshRenderer>();
                wr.sharedMaterial = settings.waterMaterial;
                wr.shadowCastingMode = ShadowCastingMode.Off;
                chunk.waterMesh = new Mesh { name = "Water" };
                chunk.waterMesh.indexFormat = b.waterVertices.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                chunk.waterMesh.SetVertices(b.waterVertices.AsArray());
                chunk.waterMesh.SetIndices(b.waterIndices.AsArray(), MeshTopology.Triangles, 0);
                chunk.waterMesh.RecalculateNormals();
                chunk.waterGo.GetComponent<MeshFilter>().sharedMesh = chunk.waterMesh;
            }
            if (b.instances.Length > 0)
            {
                var list = new List<ScatterInstance>(b.instances.Length);
                for (int i = 0; i < b.instances.Length; i++) list.Add(b.instances[i]);
                chunk.scatter = new WorldChunk { size = chunk.size, instances = list, hasScatter = true };
                if (_preview) SpawnPreviewScatter(chunk);
            }
            if (b.blades.IsCreated && b.blades.Length > 0)
            {
                chunk.grass = new GraphicsBuffer(GraphicsBuffer.Target.Structured, b.blades.Length, 32);
                chunk.grass.SetData(b.blades.AsArray());
                chunk.grassCount = b.blades.Length;
            }
            if (_preview) foreach (var t in chunk.go.GetComponentsInChildren<Transform>(true)) t.gameObject.hideFlags = HideFlags.DontSave;
        }

        void CompleteBakes()
        {
            foreach (var c in _chunks.Values)
                if (c.baking && c.bakeHandle.IsCompleted) { c.bakeHandle.Complete(); FinishBake(c); }
        }

        void FinishBake(AbyssChunk c)
        {
            c.baking = false;
            if (c.go == null || c.mesh == null) return;
            if (c.meshCollider == null) c.meshCollider = c.go.AddComponent<MeshCollider>();
            c.meshCollider.sharedMesh = c.mesh;
            c.meshCollider.enabled = true;
            _changed = true;
        }

        void EnsureObject(AbyssChunk chunk)
        {
            if (chunk.go != null) return;
            chunk.go = new GameObject("Chunk " + chunk.key);
            chunk.go.transform.SetParent(_root, false);
            chunk.go.transform.localPosition = (Vector3)chunk.min;
            chunk.go.AddComponent<MeshFilter>();
            var r = chunk.go.AddComponent<MeshRenderer>();
            r.sharedMaterial = settings.terrainMaterial;
            r.shadowCastingMode = chunk.key.level <= 2 ? ShadowCastingMode.On : ShadowCastingMode.Off;
        }

        void Unload(AbyssChunk chunk)
        {
            foreach (var b in _builds) if (b.chunk == chunk) b.cancelled = true;
            chunk.bakeHandle.Complete();
            DestroyChunkObjects(chunk);
            _chunks.Remove(chunk.key);
            _changed = true;
        }

        void DestroyChunkObjects(AbyssChunk chunk)
        {
            chunk.grass?.Release();
            chunk.grass = null;
            chunk.grassCount = 0;
            chunk.scatter = null;
            if (chunk.mesh != null) DestroyObj(chunk.mesh);
            if (chunk.waterMesh != null) DestroyObj(chunk.waterMesh);
            if (chunk.go != null) DestroyObj(chunk.go);
            chunk.mesh = null; chunk.waterMesh = null; chunk.go = null; chunk.meshCollider = null;
        }

        static void DestroyObj(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        static void Teleport(Transform t, Vector3 pos, Quaternion rot)
        {
            var cc = t.GetComponent<CharacterController>();
            bool was = cc != null && cc.enabled;
            if (cc != null) cc.enabled = false;
            t.SetPositionAndRotation(pos, rot);
            if (cc != null) cc.enabled = was;
            Physics.SyncTransforms();
        }

        /// <summary>Teleports the player and builds the ground there before returning (tests, debug).</summary>
        public void TeleportPlayer(Vector3 pos, Quaternion rot)
        {
            if (player == null) return;
            Teleport(player, pos, rot);
            BuildImmediate(pos, settings.colliderMaxLevel);
            _dirty = true;
        }

        // ------------------------------------------------------------------ edit-mode preview
        /// <summary>Builds every chunk the octree wants around a point (all levels) into an unsaved preview object.</summary>
        public GameObject BuildEditorPreview(Vector3? centre = null)
        {
            ClearEditorPreview();
            if (settings == null) { Debug.LogError("[Abyss] No settings.", this); return null; }
            Init(true);
            Vector3 c;
            if (centre.HasValue) c = centre.Value;
            else if (player != null) c = player.position;
            else { GetSpawn(out c, out _); }
            BuildImmediate(c, settings.rootLevel);
            var root = _root.gameObject;
            // Grass buffers are GPU memory the preview cannot draw anyway (grass is drawn by the play-mode renderer).
            foreach (var ch in _chunks.Values) { ch.grass?.Release(); ch.grass = null; ch.grassCount = 0; }
            _chunks.Clear();
            _exposure?.Dispose();
            _exposure = null;
            // The preview objects keep the scatter meshes and feature meshes: only release native data.
            if (_layerParams.IsCreated) _layerParams.Dispose();
            _renderer?.Dispose(true, keepFullDetail: true);
            _renderer = null;
            _features = null;
            if (_gen != null) DestroyObj(_gen);
            _gen = null;
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) t.gameObject.hideFlags = HideFlags.DontSave;
            _initialized = false;
            return root;
        }

        void SpawnPreviewScatter(AbyssChunk chunk)
        {
            var parent = new GameObject("Scatter").transform;
            parent.SetParent(chunk.go != null ? chunk.go.transform : _root, false);
            parent.position = Vector3.zero;
            foreach (var inst in chunk.scatter.instances)
            {
                var L = _gen.layers[inst.layer];
                var mesh = _renderer.Meshes[inst.layer][inst.variant];
                if (mesh == null || L.materials == null || L.materials.Length == 0) continue;
                var go = new GameObject(L.name);
                go.transform.SetParent(parent, false);
                go.transform.SetPositionAndRotation(inst.position, inst.rotation);
                go.transform.localScale = Vector3.one * inst.scale;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = go.AddComponent<MeshRenderer>();
                var mats = new Material[mesh.subMeshCount];
                for (int i = 0; i < mats.Length; i++) mats[i] = L.materials[Mathf.Min(i, L.materials.Length - 1)];
                r.sharedMaterials = mats;
                r.shadowCastingMode = L.castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            }
        }

        public static void ClearEditorPreview()
        {
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                    if (root.name == PreviewRootName)
                    {
                        // The preview's meshes are built for it alone: free them too, or every preview leaks its terrain.
                        var meshes = new HashSet<Mesh>();
                        foreach (var f in root.GetComponentsInChildren<MeshFilter>(true)) if (f.sharedMesh != null) meshes.Add(f.sharedMesh);
                        foreach (var c in root.GetComponentsInChildren<MeshCollider>(true)) if (c.sharedMesh != null) meshes.Add(c.sharedMesh);
                        var mats = new HashSet<Material>();
                        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                            foreach (var m in r.sharedMaterials) if (m != null && m.name.EndsWith("(runtime)")) mats.Add(m);
                        DestroyObj(root);
#if UNITY_EDITOR
                        foreach (var m in meshes) if (m != null && !UnityEditor.AssetDatabase.Contains(m)) DestroyObj(m);
                        foreach (var m in mats) if (m != null && !UnityEditor.AssetDatabase.Contains(m)) DestroyObj(m);
#endif
                    }
            }
        }
    }
}
