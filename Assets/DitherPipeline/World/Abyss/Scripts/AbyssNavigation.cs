using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.AI;

namespace DitherPipeline.World
{
    /// <summary>
    /// Keeps a NavMesh baked asynchronously in a box around the player from the streamed chunk colliders
    /// and nearby scatter colliders, so monsters can chase across ledges and down the spiral path.
    /// </summary>
    [RequireComponent(typeof(AbyssStreamer))]
    public class AbyssNavMesh : MonoBehaviour
    {
        public float size = 120f;
        public float height = 160f;
        public float rebuildDistance = 25f;
        public float minInterval = 2f;
        public int agentTypeIndex = 0;
        public LayerMask layers = ~0;

        AbyssStreamer _world;
        NavMeshData _data;
        NavMeshDataInstance _instance;
        AsyncOperation _op;
        Vector3 _lastCenter = new Vector3(1e9f, 0, 0);
        bool _dirty = true;
        float _timer;
        readonly List<NavMeshBuildSource> _sources = new List<NavMeshBuildSource>();
        readonly List<NavMeshBuildMarkup> _markups = new List<NavMeshBuildMarkup>();

        public int Builds { get; private set; }
        public bool Busy => _op != null && !_op.isDone;

        void OnEnable()
        {
            _world = GetComponent<AbyssStreamer>();
            _world.ChunksChanged += MarkDirty;
            _data = new NavMeshData(NavMesh.GetSettingsByIndex(agentTypeIndex).agentTypeID);
            _instance = NavMesh.AddNavMeshData(_data);
        }

        void OnDisable()
        {
            if (_world != null) _world.ChunksChanged -= MarkDirty;
            _instance.Remove();
        }

        void MarkDirty() => _dirty = true;

        void Update()
        {
            if (_world == null || !_world.Initialized || _world.player == null) return;
            if (_op != null && !_op.isDone) return;
            if (_op != null) { _op = null; Builds++; }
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
            var bounds = new Bounds(centre, new Vector3(size, height, size));
            NavMeshBuilder.CollectSources(bounds, layers, NavMeshCollectGeometry.PhysicsColliders, 0, _markups, _sources);
            var player = _world.player;
            _sources.RemoveAll(s => s.component != null && s.component.transform.IsChildOf(player));
            _op = NavMeshBuilder.UpdateNavMeshDataAsync(_data, NavMesh.GetSettingsByIndex(agentTypeIndex), _sources, bounds);
        }
    }

    /// <summary>
    /// Walks the spiral path analytically from the rim to the floor and checks it is really walkable:
    /// ground where the path should be, headroom above it, and no step too steep. The path itself is the
    /// carve that guarantees a way down; this proves it for the current seed and settings.
    /// </summary>
    public static class AbyssRoute
    {
        public struct Report
        {
            public int samples, noGround, noHeadroom, tooSteep;
            public float length, endY, worstSlopeDeg;
            public bool reachedFloor;
            public List<Vector3> problems;
            public bool Ok => reachedFloor && noGround == 0 && noHeadroom == 0 && tooSteep == 0;
            public override string ToString() =>
                $"{(Ok ? "OK" : "PROBLEMS")}: {samples} samples over {length:0} m, end y {endY:0.0}, reached floor {reachedFloor}, " +
                $"no ground {noGround}, no headroom {noHeadroom}, too steep {tooSteep} (worst {worstSlopeDeg:0}°)";
        }

        public static Vector3 PointAt(in AbyssParams p, float turns, out float topY)
        {
            float a = p.spiralStartAngle + turns * Mathf.PI * 2f;
            float2 dir = new float2(Mathf.Cos(a), Mathf.Sin(a));
            var col = AbyssField.Column(p, dir * p.pitRadius);
            topY = AbyssField.SpiralTopY(p, turns);
            float r = AbyssField.PitRadius(p, col, topY) - p.spiralWidth * 0.5f;
            return new Vector3(dir.x * r, topY, dir.y * r);
        }

        public static Report Validate(in AbyssParams p, float step = 2f, float maxSlopeDeg = 40f)
        {
            var rep = new Report { problems = new List<Vector3>(), reachedFloor = false };
            float circumference = 2f * Mathf.PI * p.pitRadius;
            float dTurns = step / circumference;
            Vector3 prev = default;
            bool hasPrev = false;
            float maxTan = Mathf.Tan(maxSlopeDeg * Mathf.Deg2Rad);
            for (float t = 0.01f; t < 20f; t += dTurns)
            {
                var guess = PointAt(p, t, out float top);
                var col = AbyssField.Column(p, new float2(guess.x, guess.z));
                if (top < col.floorY + 3f) { rep.reachedFloor = true; break; }
                rep.samples++;
                // Ground: first solid below a point just above the expected top.
                float y = float.NaN;
                for (float yy = top + 2.5f; yy > top - 4f; yy -= 0.25f)
                    if (AbyssField.Density(p, col, new float3(guess.x, yy, guess.z)) > 0f) { y = yy; break; }
                if (float.IsNaN(y)) { rep.noGround++; Note(ref rep, guess); continue; }
                var pt = new Vector3(guess.x, y, guess.z);
                for (float h = 0.6f; h <= 2.4f; h += 0.6f)
                    if (AbyssField.Density(p, col, new float3(pt.x, y + h, pt.z)) > 0f) { rep.noHeadroom++; Note(ref rep, pt); break; }
                if (hasPrev)
                {
                    float horiz = Vector2.Distance(new Vector2(pt.x, pt.z), new Vector2(prev.x, prev.z));
                    float slope = Mathf.Abs(pt.y - prev.y) / Mathf.Max(horiz, 0.01f);
                    rep.worstSlopeDeg = Mathf.Max(rep.worstSlopeDeg, Mathf.Atan(slope) * Mathf.Rad2Deg);
                    if (slope > maxTan) { rep.tooSteep++; Note(ref rep, pt); }
                    rep.length += Vector3.Distance(pt, prev);
                }
                prev = pt; hasPrev = true;
                rep.endY = y;
            }
            return rep;
        }

        static void Note(ref Report r, Vector3 p) { if (r.problems.Count < 12) r.problems.Add(p); }

        /// <summary>
        /// A ledge top to stand on, roughly depthBelowRim under the rim: tries angles around the pit (from
        /// startAngle), steps in from the wall to where a ledge would jut out, and needs ground within
        /// 1.5 ledge spacings below with 2.4 m of headroom. outward points from the pit's axis to the wall.
        /// </summary>
        public static bool FindLedge(in AbyssParams p, float depthBelowRim, float startAngle, out Vector3 position, out Vector3 outward)
        {
            float startY = p.rimY - depthBelowRim;
            float minY = startY - p.ledgeSpacing * 1.5f;
            for (int k = 0; k < 128; k++)
            {
                float a = startAngle + k * (Mathf.PI * 2f / 128f);
                float2 dir = new float2(Mathf.Cos(a), Mathf.Sin(a));
                var col = AbyssField.Column(p, dir * p.pitRadius);
                for (float inset = 5f; inset <= 11f; inset += 3f)
                {
                    float2 xz = dir * (AbyssField.WallRadius(p, col, startY) - inset);
                    float y = AbyssField.SurfaceY(p, xz, startY, minY);
                    if (y >= startY - 0.01f || y <= minY + 0.01f) continue;
                    var c = AbyssField.Column(p, xz);
                    bool clear = true;
                    for (float h = 0.6f; h <= 2.4f && clear; h += 0.6f)
                        if (AbyssField.Density(p, c, new float3(xz.x, y + h, xz.y)) > 0f) clear = false;
                    if (!clear) continue;
                    position = new Vector3(xz.x, y, xz.y);
                    outward = new Vector3(dir.x, 0f, dir.y);
                    return true;
                }
            }
            position = default;
            outward = Vector3.forward;
            return false;
        }
    }
}
