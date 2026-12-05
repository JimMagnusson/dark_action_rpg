using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace DitherPipeline.World
{
    /// <summary>
    /// Keeps a NavMesh baked in a moving box around the player, asynchronously, from the physics colliders
    /// of the streamed chunks, structures and nearby scatter. Rebuilds when the player has moved far enough
    /// or chunks changed, and after a floating-origin shift.
    /// </summary>
    [RequireComponent(typeof(WorldStreamer))]
    public class WorldNavMesh : MonoBehaviour
    {
        [Tooltip("Width of the baked area around the player (metres).")]
        public float size = 120f;
        [Tooltip("Rebuild after the player moved this far from the last bake centre.")]
        public float rebuildDistance = 30f;
        [Tooltip("Never rebuild more often than this (seconds).")]
        public float minInterval = 2f;
        public int agentTypeIndex = 0;
        public LayerMask layers = ~0;

        WorldStreamer _world;
        NavMeshData _data;
        NavMeshDataInstance _instance;
        AsyncOperation _op;
        Vector3 _lastCenter;
        bool _dirty = true;
        float _timer;
        readonly List<NavMeshBuildSource> _sources = new List<NavMeshBuildSource>();
        readonly List<NavMeshBuildMarkup> _markups = new List<NavMeshBuildMarkup>();

        void OnEnable()
        {
            _world = GetComponent<WorldStreamer>();
            _world.ChunksChanged += MarkDirty;
            FloatingOrigin.Shifted += OnShift;
            _data = new NavMeshData(NavMesh.GetSettingsByIndex(agentTypeIndex).agentTypeID);
            _instance = NavMesh.AddNavMeshData(_data);
        }

        void OnDisable()
        {
            if (_world != null) _world.ChunksChanged -= MarkDirty;
            FloatingOrigin.Shifted -= OnShift;
            _instance.Remove();
        }

        void MarkDirty() => _dirty = true;

        void OnShift(Vector3 delta)
        {
            _lastCenter -= delta;
            _dirty = true;
        }

        void Update()
        {
            if (_world == null || !_world.Initialized || _world.player == null) return;
            if (_op != null && !_op.isDone) return;
            _timer += Time.deltaTime;
            var centre = _world.player.position;
            bool moved = (centre - _lastCenter).sqrMagnitude > rebuildDistance * rebuildDistance;
            if ((_dirty || moved) && _timer >= minInterval) Rebuild(centre);
        }

        void Rebuild(Vector3 centre)
        {
            _timer = 0f;
            _dirty = false;
            _lastCenter = centre;
            var bounds = new Bounds(centre, new Vector3(size, 600f, size));
            NavMeshBuilder.CollectSources(bounds, layers, NavMeshCollectGeometry.PhysicsColliders, 0, _markups, _sources);
            // The player's own CharacterController must not carve a hole into the NavMesh.
            var player = _world.player;
            _sources.RemoveAll(s => s.component != null && s.component.transform.IsChildOf(player));
            var buildSettings = NavMesh.GetSettingsByIndex(agentTypeIndex);
            _op = NavMeshBuilder.UpdateNavMeshDataAsync(_data, buildSettings, _sources, bounds);
        }
    }
}
