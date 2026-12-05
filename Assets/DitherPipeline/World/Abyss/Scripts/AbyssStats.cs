using System.Collections.Generic;
using System.Text;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace DitherPipeline.World
{
    /// <summary>
    /// Draw-distance and performance numbers for the Abyss: frame times, Unity's render counters, terrain
    /// chunks and triangles per octree level, scatter instances per layer and LOD, and grass. F3 toggles
    /// the on-screen panel; AbyssPlayCheck logs the same snapshot at each stop.
    /// </summary>
    [RequireComponent(typeof(AbyssStreamer))]
    public class AbyssStats : MonoBehaviour
    {
        public bool show = true;
        [Tooltip("Seconds between refreshes of the slower counts (chunks, triangles).")]
        public float refresh = 0.5f;

        AbyssStreamer _world;
        ProfilerRecorder _batches, _drawCalls, _setPass, _tris, _verts, _mainThread;
        readonly Queue<float> _frames = new Queue<float>();
        float _frameSum, _timer;
        string _text = "";
        GUIStyle _style;
        readonly FrameTiming[] _timing = new FrameTiming[1];

        public struct Snapshot
        {
            public float avgMs, worstMs, p95Ms, mainThreadMs, gpuMs;
            public long batches, drawCalls, setPass, triangles, vertices;
            public int[] chunksPerLevel;
            public long[] terrainTrisPerLevel;
            public long scatterTris;
            public int scatterCalls;
            public int[,] scatterInstances;
            public int grassBlades;
        }

        void OnEnable()
        {
            _world = GetComponent<AbyssStreamer>();
            _batches = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
            _drawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            _setPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            _tris = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            _verts = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Vertices Count");
            _mainThread = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 15);
        }

        void OnDisable()
        {
            _batches.Dispose(); _drawCalls.Dispose(); _setPass.Dispose(); _tris.Dispose(); _verts.Dispose(); _mainThread.Dispose();
        }

        void Update()
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null && Keyboard.current.f3Key.wasPressedThisFrame) show = !show;
#else
            if (Input.GetKeyDown(KeyCode.F3)) show = !show;
#endif
            float dt = Time.unscaledDeltaTime * 1000f;
            _frames.Enqueue(dt);
            _frameSum += dt;
            while (_frames.Count > 1 && _frameSum > 1000f) _frameSum -= _frames.Dequeue();
            FrameTimingManager.CaptureFrameTimings();

            _timer -= Time.unscaledDeltaTime;
            if (show && _timer <= 0f && _world != null && _world.Initialized)
            {
                _timer = refresh;
                _text = Format(Take());
            }
        }

        /// <summary>Current numbers (frame times over the last second).</summary>
        public Snapshot Take()
        {
            var s = new Snapshot();
            if (_frames.Count > 0)
            {
                var sorted = new List<float>(_frames);
                sorted.Sort();
                s.avgMs = _frameSum / _frames.Count;
                s.worstMs = sorted[sorted.Count - 1];
                s.p95Ms = sorted[Mathf.Min(sorted.Count - 1, Mathf.FloorToInt(sorted.Count * 0.95f))];
            }
            s.mainThreadMs = _mainThread.Valid ? _mainThread.LastValue * 1e-6f : 0f;
            if (FrameTimingManager.GetLatestTimings(1, _timing) > 0) s.gpuMs = (float)_timing[0].gpuFrameTime;
            s.batches = _batches.Valid ? _batches.LastValue : -1;
            s.drawCalls = _drawCalls.Valid ? _drawCalls.LastValue : -1;
            s.setPass = _setPass.Valid ? _setPass.LastValue : -1;
            s.triangles = _tris.Valid ? _tris.LastValue : -1;
            s.vertices = _verts.Valid ? _verts.LastValue : -1;

            int levels = _world.settings.rootLevel + 1;
            s.chunksPerLevel = new int[levels];
            s.terrainTrisPerLevel = new long[levels];
            foreach (var c in _world.Chunks)
            {
                if (c.mesh == null || c.go == null || !c.go.activeSelf) continue;
                int l = Mathf.Clamp(c.key.level, 0, levels - 1);
                s.chunksPerLevel[l]++;
                s.terrainTrisPerLevel[l] += AbyssMeshLod.Triangles(c.mesh);
            }
            var r = _world.ScatterRenderer;
            if (r != null)
            {
                s.scatterTris = r.SubmittedTriangles;
                s.scatterCalls = r.DrawCalls;
                s.scatterInstances = (int[,])r.Instances.Clone();
            }
            s.grassBlades = _world.GrassBladesDrawn;
            return s;
        }

        public string Format(in Snapshot s)
        {
            var sb = new StringBuilder();
            sb.Append($"frame {s.avgMs:0.0} ms avg, {s.p95Ms:0.0} p95, {s.worstMs:0.0} worst | main {s.mainThreadMs:0.0} ms | gpu {(s.gpuMs > 0 ? s.gpuMs.ToString("0.0") + " ms" : "n/a")}\n");
            sb.Append($"render: {s.batches} batches, {s.drawCalls} draw calls, {s.setPass} setpass, {s.triangles / 1000} k tris, {s.vertices / 1000} k verts\n");
            sb.Append("terrain:");
            long total = 0;
            for (int l = 0; l < s.chunksPerLevel.Length; l++)
            {
                sb.Append($" L{l} {s.chunksPerLevel[l]}/{s.terrainTrisPerLevel[l] / 1000}k");
                total += s.terrainTrisPerLevel[l];
            }
            sb.Append($" = {total / 1000} k tris\n");
            sb.Append($"scatter: {s.scatterCalls} calls, {s.scatterTris / 1000} k tris submitted; grass {s.grassBlades / 1000} k blades\n");
            if (s.scatterInstances != null)
                for (int l = 0; l < s.scatterInstances.GetLength(0); l++)
                {
                    var L = _world.settings.layers[l];
                    L.ResolveLod(out float d1, out float d2, out float rd, out _);
                    var r = _world.ScatterRenderer;
                    string meshTris = r != null ? $"{r.LodTriangles(l, 0)}/{r.LodTriangles(l, 1)}/{r.LodTriangles(l, 2)}" : "?";
                    sb.Append($"  {L.name,-14} {s.scatterInstances[l, 0],6} {s.scatterInstances[l, 1],6} {s.scatterInstances[l, 2],6}   (LOD at {d1:0} / {d2:0} / {rd:0} m, mesh tris all variants {meshTris})\n");
                }
            return sb.ToString();
        }

        void OnGUI()
        {
            if (!show || string.IsNullOrEmpty(_text)) return;
            _style ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 13, font = Font.CreateDynamicFontFromOSFont("Consolas", 13), richText = false };
            var size = _style.CalcSize(new GUIContent(_text));
            GUI.Box(new Rect(8, 8, size.x + 12, size.y + 8), _text, _style);
        }
    }
}
